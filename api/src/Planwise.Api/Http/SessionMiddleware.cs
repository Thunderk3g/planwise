using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Http;

/// <summary>
/// Sign-in sessions, CSRF and Origin checks (architecture.md 4.2). Runs before the request
/// body is read (B3). For every /api/v1 route that is not public it loads the session,
/// enforces the 30-minute idle and 8-hour absolute limits, checks CSRF on unsafe methods,
/// applies the per-person write limit, and puts the signed-in <see cref="Actor"/> in
/// <c>HttpContext.Items["actor"]</c>.
///
/// Only unsafe methods count as activity (including POST /auth/activity, which the browser
/// sends while someone is typing or scrolling). GET requests never extend a session.
/// </summary>
public sealed partial class SessionMiddleware(RequestDelegate next, Settings settings, RateLimiter limiter, ILogger<SessionMiddleware> log)
{
    /// <summary>POST .../meetings/{id}/parts/{seq}: counted by its own limit (see <see cref="RateLimiter"/>).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^/api/v1/projects/[^/]+/meetings/[^/]+/parts/[^/]+$")]
    private static partial System.Text.RegularExpressions.Regex RecordingPartPath();

    public const string CookieName = "__Host-planwise_session";
    /// <summary>CADDY_TLS=off (plain HTTP): browsers refuse __Host- and Secure cookies without HTTPS.</summary>
    public const string HttpCookieName = "planwise_session";
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan AbsoluteTimeout = TimeSpan.FromHours(8);
    private static readonly HashSet<string> SafeMethods = ["GET", "HEAD", "OPTIONS"];
    private const string ApiPrefix = "/api/v1/";

    /// <summary>
    /// Routes that work without a session (architecture.md 4.1). The route-walk test checks
    /// that these are exactly the routes declared without a policy action.
    /// </summary>
    public static readonly HashSet<string> PublicPaths =
    [
        "/api/v1/health",
        "/api/v1/auth/login",
        "/api/v1/auth/invites/inspect",
        "/api/v1/auth/invites/accept",
        "/api/v1/auth/password-reset/request",
        "/api/v1/auth/password-reset/complete",
    ];

    /// <summary>The OpenAPI document: public, and mapped only when PLANWISE_ENV=development.</summary>
    public const string OpenApiPath = "/api/v1/openapi.json";

    public static string Iso(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public static string SessionCookie(string token, int maxAge, bool plainHttp = false) => plainHttp
        ? $"{HttpCookieName}={token}; Path=/; Max-Age={maxAge}; HttpOnly; SameSite=Lax"
        : $"{CookieName}={token}; Path=/; Max-Age={maxAge}; HttpOnly; Secure; SameSite=Lax";

    public static string ClearSessionCookie(bool plainHttp = false) => SessionCookie("", 0, plainHttp);

    public async Task InvokeAsync(HttpContext http, PlanwiseDb db)
    {
        var path = http.Request.Path.Value ?? "";
        if (!path.StartsWith(ApiPrefix, StringComparison.Ordinal))
        {
            await next(http);
            return;
        }
        var unsafeMethod = !SafeMethods.Contains(http.Request.Method);
        http.Items["actor"] = null;

        if (unsafeMethod && !OriginOk(http.Request))
        {
            log.LogInformation("origin rejected {Path}", path);
            await Errors.WriteAsync(http, "csrf_invalid");
            return;
        }
        if (PublicPaths.Contains(path) || (settings.IsDevelopment && path == OpenApiPath))
        {
            await next(http);
            return;
        }

        // Only the cookie of the mode this server runs in is read.
        var token = http.Request.Cookies[settings.PlainHttp ? HttpCookieName : CookieName];
        if (string.IsNullOrEmpty(token))
        {
            await Errors.WriteAsync(http, "unauthenticated");
            return;
        }
        var csrf = http.Request.Headers["X-CSRF-Token"].ToString();
        var (actor, error) = await AuthenticateAsync(db, token, unsafeMethod, csrf.Length > 0 ? csrf : null);
        if (actor is null)
        {
            if (error is "session_expired_idle" or "session_expired_absolute")
                http.Response.Headers.Append("Set-Cookie", ClearSessionCookie(settings.PlainHttp));
            await Errors.WriteAsync(http, error!);
            return;
        }
        if (unsafeMethod)
        {
            var isPart = http.Request.Method == "POST" && RecordingPartPath().IsMatch(path);
            var wait = isPart ? await limiter.CheckRecordingPartAsync(actor.UserId) : await limiter.CheckWriteAsync(actor.UserId);
            if (wait > 0)
            {
                await Errors.WriteAsync(http, "rate_limited", headers: new Dictionary<string, string> { ["Retry-After"] = wait.ToString() });
                return;
            }
        }
        http.Items["actor"] = actor;
        http.Response.OnStarting(() =>
        {
            http.Response.Headers["X-Session-Idle-Deadline"] = Iso(actor.IdleDeadline);
            http.Response.Headers["X-Session-Absolute-Deadline"] = Iso(actor.AbsoluteDeadline);
            return Task.CompletedTask;
        });
        await next(http);
    }

    private bool OriginOk(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true; // not a browser; authenticated writes still need the CSRF token
        var host = request.Host.Value?.ToLowerInvariant() ?? "";
        var separator = origin.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0) return false;
        var scheme = origin[..separator].ToLowerInvariant();
        var netloc = origin[(separator + 3)..].Split('/', '?', '#')[0].ToLowerInvariant();
        var schemes = settings.PlainHttp || settings.IsDevelopment || settings.IsTest ? new[] { "https", "http" } : ["https"];
        return schemes.Contains(scheme) && host.Length > 0 && netloc == host;
    }

    private async Task<(Actor? Actor, string? Error)> AuthenticateAsync(PlanwiseDb db, string token, bool unsafeMethod, string? csrf)
    {
        var now = DateTime.UtcNow;
        var hash = Security.HashToken(token);
        var row = await (from s in db.Sessions.AsNoTracking()
                         join u in db.Users.AsNoTracking() on s.UserId equals u.Id
                         where s.TokenHash == hash
                         select new { s, u }).FirstOrDefaultAsync();
        if (row is null) return (null, "unauthenticated");
        var (session, user) = (row.s, row.u);
        if (session.RevokedAt is not null || !user.IsActive) return (null, "unauthenticated");
        string? reason = null;
        if (now >= session.ExpiresAt) reason = "session_expired_absolute";
        else if (now >= session.LastActivityAt + IdleTimeout) reason = "session_expired_idle";
        if (reason is not null)
        {
            var short_ = reason["session_expired_".Length..];
            await db.Sessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokeReason, short_));
            log.LogInformation("session ended {UserId} {Reason}", user.Id, reason);
            return (null, reason);
        }
        var lastActivity = session.LastActivityAt;
        if (unsafeMethod)
        {
            if (!Security.CsrfMatches(settings.SecretKey, session.Id, csrf))
            {
                log.LogInformation("csrf rejected {UserId}", user.Id);
                return (null, "csrf_invalid");
            }
            lastActivity = now;
            await db.Sessions.Where(s => s.Id == session.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityAt, now));
            var day = settings.Today(now);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO user_activity_days (user_id, day) VALUES ({user.Id}, {day}) ON CONFLICT DO NOTHING");
        }
        var idle = lastActivity + IdleTimeout;
        return (new Actor(
            user.Id, session.Id, user.Email, user.DisplayName, user.IsAdmin, user.AccountType,
            idle < session.ExpiresAt ? idle : session.ExpiresAt, session.ExpiresAt, user.AiAccess), null);
    }
}
