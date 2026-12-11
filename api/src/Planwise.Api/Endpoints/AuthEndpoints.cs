using System.ComponentModel.DataAnnotations;
using System.Net;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Jobs;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1/auth: sign in and out, the current session, invites and password resets.</summary>
public static class AuthEndpoints
{
    public sealed class LoginIn
    {
        [MaxLength(254)] public required string Email { get; set; }
        [MaxLength(200)] public required string Password { get; set; }
    }

    public class TokenIn
    {
        [MinLength(10), MaxLength(200)] public required string Token { get; set; }
    }

    public sealed class AcceptIn : TokenIn
    {
        [MaxLength(80)] public required string DisplayName { get; set; }
        [MaxLength(200)] public required string Password { get; set; }
    }

    public sealed class ResetRequestIn
    {
        [MaxLength(254)] public required string Email { get; set; }
    }

    public sealed class ResetCompleteIn : TokenIn
    {
        [MaxLength(200)] public required string Password { get; set; }
    }

    public sealed class ChangePasswordIn
    {
        [MaxLength(200)] public required string CurrentPassword { get; set; }
        [MaxLength(200)] public required string NewPassword { get; set; }
    }

    private static (IPAddress? Ip, string? Agent) Client(HttpContext http)
    {
        var agent = http.Request.Headers.UserAgent.ToString();
        return (Text.ValidIp(http.Connection.RemoteIpAddress?.ToString()), agent.Length > 0 ? agent : null);
    }

    private static ILogger Log(HttpContext http) =>
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.auth");

    private static async Task<IResult> SignedIn(HttpContext http, PlanwiseDb db, Settings settings, Auth.SignIn signIn)
    {
        http.Response.Headers.Append("Set-Cookie",
            SessionMiddleware.SessionCookie(signIn.Token, (int)SessionMiddleware.AbsoluteTimeout.TotalSeconds, settings.PlainHttp));
        return Respond.Ok(await Auth.MeAsync(db, settings, Auth.ActorFor(signIn)));
    }

    private static void SendLater(HttpContext http, Settings settings, string to, string subject, string body) =>
        AfterCommit.Add(http, sp => MailTransport.SendOneAsync(
            settings, sp.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.mail"), to, subject, body));

    public static void Map(RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (HttpContext http, PlanwiseDb db, Settings settings, RateLimiter limiter) =>
        {
            var body = await RequestBody.ReadAsync<LoginIn>(http);
            var (ip, agent) = Client(http);
            var signIn = await Auth.LoginAsync(db, limiter, settings, Log(http), body.Email, body.Password, ip, agent);
            return await SignedIn(http, db, settings, signIn);
        });

        auth.MapPost("/logout", async (Ctx ctx) =>
        {
            await Auth.LogoutAsync(ctx.Db, ctx.Actor, Log(ctx.Http));
            ctx.Http.Response.Headers.Append("Set-Cookie", SessionMiddleware.ClearSessionCookie(ctx.Settings.PlainHttp));
            return Respond.NoContent();
        }).Action("auth.logout");

        auth.MapGet("/me", async (Ctx ctx) => Respond.Ok(await Auth.MeAsync(ctx.Db, ctx.Settings, ctx.Actor)))
            .Action("auth.me");

        // Current deadlines. A GET, so it never extends the session.
        auth.MapGet("/session", (Ctx ctx) => Respond.Ok(Auth.SessionDeadlines(ctx.Actor))).Action("auth.session");

        // Sent by the browser while someone is active; the middleware records the activity.
        auth.MapPost("/activity", (Ctx ctx) => Respond.Ok(Auth.SessionDeadlines(ctx.Actor))).Action("auth.activity");

        auth.MapPost("/password", async (Ctx ctx) =>
        {
            var body = await ctx.Body<ChangePasswordIn>();
            await Auth.ChangePasswordAsync(ctx.Db, ctx.Services.GetRequiredService<RateLimiter>(), ctx.Actor, body.CurrentPassword, body.NewPassword);
            return Respond.NoContent();
        }).Action("auth.change_password");

        auth.MapPost("/invites/inspect", async (HttpContext http, PlanwiseDb db) =>
        {
            var body = await RequestBody.ReadAsync<TokenIn>(http);
            return Respond.Ok(await Auth.InspectInviteAsync(db, body.Token));
        });

        auth.MapPost("/invites/accept", async (HttpContext http, PlanwiseDb db, Settings settings) =>
        {
            var body = await RequestBody.ReadAsync<AcceptIn>(http);
            var (ip, agent) = Client(http);
            var signIn = await Auth.AcceptInviteAsync(db, body.Token, body.DisplayName, body.Password, ip, agent);
            return await SignedIn(http, db, settings, signIn);
        });

        auth.MapPost("/password-reset/request", async (HttpContext http, PlanwiseDb db, Settings settings, RateLimiter limiter) =>
        {
            var body = await RequestBody.ReadAsync<ResetRequestIn>(http);
            var result = await Auth.RequestResetAsync(db, settings, limiter, body.Email);
            if (result is var (user, link))
            {
                SendLater(http, settings, user.Email, "Reset your Planwise password",
                    $"Hello {user.DisplayName},\n\nSomeone (hopefully you) asked to reset your Planwise " +
                    $"password. Open this link within 24 hours to choose a new one:\n\n{link}\n\n" +
                    "If you didn't ask for this, you can ignore this email.");
            }
            return Respond.Accepted(new
            {
                message = "If that email belongs to a Planwise account and email is set up, a reset link " +
                          "is on its way. Otherwise, ask a Planwise admin for a reset link.",
            });
        });

        auth.MapPost("/password-reset/complete", async (HttpContext http, PlanwiseDb db, Settings settings) =>
        {
            var body = await RequestBody.ReadAsync<ResetCompleteIn>(http);
            var (ip, agent) = Client(http);
            var signIn = await Auth.CompleteResetAsync(db, body.Token, body.Password, ip, agent);
            SendLater(http, settings, signIn.User.Email, "Your Planwise password was changed",
                $"Hello {signIn.User.DisplayName},\n\nYour Planwise password was just changed and you " +
                "were signed out everywhere else. If this wasn't you, tell your Planwise admin now.");
            return await SignedIn(http, db, settings, signIn);
        });
    }
}
