using System.Net;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Http;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Sign-in, sessions, CSRF, rate limits, invites and password resets (tests/test_auth.py).</summary>
public class AuthTests(TestEnv env) : ApiTest(env)
{
    private async Task AgeSession(User user, TimeSpan idle, TimeSpan? absolute = null)
    {
        await using var db = Env.Db();
        var now = DateTime.UtcNow;
        await db.Sessions.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityAt, now - idle));
        if (absolute is { } a)
            await db.Sessions.Where(s => s.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, now + a));
    }

    private static string Token(string link) => link.Split("#token=")[1];

    [Fact]
    public async Task LoginSetsASecureHostCookieAndReturnsCsrf()
    {
        await MakeUser("asha@example.com", "Asha");
        var api = Client();
        var response = await api.Login("ASHA@example.com");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").First();
        Assert.StartsWith(SessionMiddleware.CookieName + "=", cookie);
        foreach (var flag in new[] { "HttpOnly", "Secure", "SameSite=Lax", "Path=/" }) Assert.Contains(flag, cookie);
        var body = await response.Json();
        Assert.Equal("Asha", (string?)body["user"]!["display_name"]);
        Assert.Equal("staff", (string?)body["user"]!["account_type"]);
        Assert.Equal(64, ((string)body["csrf_token"]!).Length);
        var me = await api.Get("/auth/me");
        Assert.True(me.Headers.Contains("X-Session-Idle-Deadline"));
        await using var db = Env.Db();
        Assert.Equal(32, (await db.Sessions.FirstAsync()).TokenHash.Length);
    }

    [Fact]
    public async Task WrongPasswordAndUnknownAccountGetTheSameAnswer()
    {
        await MakeUser("asha@example.com");
        var wrong = await Client().Login("asha@example.com", "not the password");
        var unknown = await Client().Login("nobody@example.com", "not the password");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal((string?)(await wrong.Json())["error"]!["message"], (string?)(await unknown.Json())["error"]!["message"]);
        Assert.Equal("invalid_credentials", await wrong.ErrorCode());
    }

    [Fact]
    public async Task UnsafeRequestsNeedTheCsrfToken()
    {
        var api = await SignedIn(await MakeUser("asha@example.com"));
        api.Csrf = null;
        var response = await api.Post("/auth/activity");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("csrf_invalid", await response.ErrorCode());
        api.Csrf = new string('0', 64);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Post("/auth/activity")).StatusCode);
    }

    [Fact]
    public async Task PlainHttpModeUsesACookieBrowsersKeepWithoutHttps()
    {
        // CADDY_TLS=off: browsers drop __Host- and Secure cookies on http://, so neither is used.
        await MakeUser("asha@example.com", "Asha");
        var api = Client(AppWith(new Dictionary<string, string?> { ["CADDY_TLS"] = "off", ["PLANWISE_ENV"] = "production" }));
        var response = await api.Login("asha@example.com");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers.GetValues("Set-Cookie").First();
        Assert.StartsWith(SessionMiddleware.HttpCookieName + "=", cookie);
        Assert.DoesNotContain("Secure", cookie);
        Assert.Contains("HttpOnly", cookie);
        await api.Get("/auth/me").Expect(HttpStatusCode.OK);
        await api.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "http://testserver" }).Expect(HttpStatusCode.OK);
        await api.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "http://evil.example" }).Expect(HttpStatusCode.Forbidden);
        var logout = await api.Post("/auth/logout").Expect(HttpStatusCode.NoContent);
        Assert.StartsWith(SessionMiddleware.HttpCookieName + "=;", logout.Headers.GetValues("Set-Cookie").First());
    }

    [Fact]
    public async Task HttpsModeIgnoresThePlainHttpCookieAndPlainHttpOrigins()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        var token = api.Cookies[SessionMiddleware.CookieName]!.Value;
        Assert.NotEmpty(token);
        var other = Client();
        var response = await other.Get("/auth/me", new Dictionary<string, string> { ["Cookie"] = $"{SessionMiddleware.HttpCookieName}={token}" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // Outside development and tests, an http:// origin is only accepted in plain-HTTP mode.
        var production = Client(AppWith(new Dictionary<string, string?> { ["PLANWISE_ENV"] = "production" }));
        await production.Login(user.Email);
        await production.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "http://testserver" }).Expect(HttpStatusCode.Forbidden);
        await production.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "https://testserver" }).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task MeSaysWhoMayUseMeetingsAndAi()
    {
        var plain = await MakeUser("asha@example.com");
        var named = await MakeUser("bikash@example.com");
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await using (var db = Env.Db())
            await db.Users.Where(u => u.Id == named.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AiAccess, true));
        var ai = (await (await SignedIn(plain)).Get("/auth/me").Ok())["ai"]!;
        Assert.Equal("{\"access\":false,\"ai_ready\":false,\"meetings_ready\":false}", ai.ToJsonString());
        Assert.True((bool)(await (await SignedIn(named)).Get("/auth/me").Ok())["ai"]!["access"]!);
        var forAdmin = (await (await SignedIn(admin)).Get("/auth/me").Ok())["ai"]!;
        Assert.True((bool)forAdmin["access"]!);
        // No outside service is set up on a new server.
        Assert.False((bool)forAdmin["ai_ready"]!);
        Assert.False((bool)forAdmin["meetings_ready"]!);
    }

    [Fact]
    public async Task BuilderCreditOnEveryResponseAndEmail()
    {
        // The Wisp-tech credit is part of Planwise (see NOTICE).
        var health = await Client().Get("/health");
        Assert.Equal("Wisp-tech", health.Headers.GetValues("X-Built-By").Single());
        var refused = await Client().Get("/auth/me");
        Assert.Equal("Wisp-tech", refused.Headers.GetValues("X-Built-By").Single());
        var settings = TestEnv.MakeSettings(new Dictionary<string, string?> { ["SMTP_HOST"] = "smtp.example.com", ["SMTP_FROM"] = "planwise@example.com" });
        var message = Planwise.Core.Mail.BuildMessage(settings, "a@example.com", "Hello", "Body");
        Assert.Contains("Sent by Planwise, built by Wisp-tech.", message.TextBody);
    }

    [Fact]
    public async Task AForeignOriginIsRefused()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "https://evil.example" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.Post("/auth/activity", headers: new Dictionary<string, string> { ["Origin"] = "https://testserver" })).StatusCode);
        var login = await Client().Post("/auth/login", new { email = user.Email, password = Factories.Password }, new Dictionary<string, string> { ["Origin"] = "null" });
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
    }

    [Fact]
    public async Task GetRequestsNeverExtendTheSession()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        await AgeSession(user, TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, (await api.Get("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.Get("/auth/session")).StatusCode);
        await AgeSession(user, TimeSpan.FromMinutes(31));
        var response = await api.Get("/auth/me");
        Assert.Equal("session_expired_idle", await response.ErrorCode());
        Assert.Contains("Max-Age=0", response.Headers.GetValues("Set-Cookie").First());
        await using var db = Env.Db();
        Assert.Equal("idle", (await db.Sessions.FirstAsync()).RevokeReason);
    }

    [Fact]
    public async Task ActivityExtendsTheSessionAndRecordsTheDay()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        await AgeSession(user, TimeSpan.FromMinutes(29));
        await api.Post("/auth/activity").Expect(HttpStatusCode.OK);
        await AgeSession(user, TimeSpan.FromMinutes(2));
        await api.Get("/auth/me").Expect(HttpStatusCode.OK);
        await using var db = Env.Db();
        Assert.Equal(user.Id, (await db.UserActivityDays.FirstAsync()).UserId);
    }

    [Fact]
    public async Task AbsoluteLimitCannotBeExtended()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        await AgeSession(user, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(-1));
        Assert.Equal("session_expired_absolute", await (await api.Post("/auth/activity")).ErrorCode());
    }

    [Fact]
    public async Task LogoutEndsTheSession()
    {
        var api = await SignedIn(await MakeUser("asha@example.com"));
        var response = await api.Post("/auth/logout").Expect(HttpStatusCode.NoContent);
        Assert.Contains("Max-Age=0", response.Headers.GetValues("Set-Cookie").First());
        await using var db = Env.Db();
        Assert.Equal("logout", (await db.Sessions.FirstAsync()).RevokeReason);
    }

    [Fact]
    public async Task FiveFailuresLockTheAccountAndAnAdminCanClearIt()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        var api = Client();
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await api.Login(user.Email, "wrong password!")).StatusCode);
        var locked = await api.Login(user.Email, "wrong password!");
        Assert.Equal((HttpStatusCode)429, locked.StatusCode);
        Assert.Contains("Try again after", (string)(await locked.Json())["error"]!["message"]!);
        Assert.Equal((HttpStatusCode)429, (await api.Login(user.Email)).StatusCode);

        var adminApi = await SignedIn(admin);
        var users = (await adminApi.Get("/admin/users").Ok())["users"]!.AsArray();
        Assert.True((bool)users.First(u => (string?)u!["email"] == user.Email)!["sign_in_locked"]!);
        await adminApi.Post($"/admin/users/{user.Id}/clear-lock").Expect(HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.OK, (await api.Login(user.Email)).StatusCode);
    }

    [Fact]
    public async Task SignInFailsClosedWhenValkeyIsDown()
    {
        await MakeUser("asha@example.com");
        var app = AppWith(new Dictionary<string, string?> { ["VALKEY_URL"] = "redis://127.0.0.1:1/0" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Client(app).Login("asha@example.com")).StatusCode);
    }

    [Fact]
    public async Task DeactivatedPeopleAreSignedOutAtOnce()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        var adminApi = await SignedIn(admin);
        await adminApi.Patch($"/admin/users/{user.Id}", new { is_active = false }).Expect(HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Get("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client().Login(user.Email)).StatusCode);
        await using var db = Env.Db();
        Assert.Contains("user.deactivated", await db.AuditEvents.Select(e => e.Action).ToListAsync());
    }

    [Fact]
    public async Task AdminsCannotLockThemselvesOut()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var api = await SignedIn(admin);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Patch($"/admin/users/{admin.Id}", new { is_admin = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.Patch($"/admin/users/{admin.Id}", new { account_type = "requester" })).StatusCode);
    }

    [Fact]
    public async Task InviteFlowCreatesTheAccountAndMembership()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var project = await MakeProject("MKT");
        var adminApi = await SignedIn(admin);
        var created = await adminApi.Post("/admin/invites", new { email = "new.person@example.com", project_key = "mkt", project_role = "viewer" })
            .Ok(HttpStatusCode.Created);
        var link = (string)created["link"]!;
        Assert.Contains("/accept#token=", link);
        Assert.Equal("staff", (string?)created["invite"]!["account_type"]);
        var token = Token(link);
        var visitor = Client();
        Assert.Equal("new.person@example.com", (string?)(await visitor.Post("/auth/invites/inspect", new { token }).Ok())["email"]);
        await visitor.Post("/auth/invites/accept", new { token, display_name = "New", password = "short" }).Expect((HttpStatusCode)422);
        var accepted = await visitor.Post("/auth/invites/accept", new { token, display_name = "  New   Person ", password = Factories.Password }).Ok();
        Assert.Equal("New Person", (string?)accepted["user"]!["display_name"]);
        await using var db = Env.Db();
        var user = await db.Users.FirstAsync(u => u.Email == "new.person@example.com");
        Assert.Equal("viewer", (await db.ProjectMembers.FirstAsync(m => m.ProjectId == project.Id && m.UserId == user.Id)).Role);
        await visitor.Post("/auth/invites/inspect", new { token }).Expect(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task ExpiredAndRevokedInvitesAreRefused()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var adminApi = await SignedIn(admin);
        var first = await adminApi.Post("/admin/invites", new { email = "x@example.com" }).Ok(HttpStatusCode.Created);
        await using (var db = Env.Db())
            await db.Database.ExecuteSqlRawAsync("UPDATE invites SET expires_at = now() - interval '1 minute'");
        await Client().Post("/auth/invites/inspect", new { token = Token((string)first["link"]!) }).Expect(HttpStatusCode.Gone);
        var second = await adminApi.Post("/admin/invites", new { email = "y@example.com" }).Ok(HttpStatusCode.Created);
        await adminApi.Delete($"/admin/invites/{second["invite"]!["id"]}").Expect(HttpStatusCode.NoContent);
        await Client().Post("/auth/invites/inspect", new { token = Token((string)second["link"]!) }).Expect(HttpStatusCode.Gone);
        await adminApi.Post("/admin/invites", new { email = "ADMIN@example.com" }).Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AdminResetLinkRevokesEverySession()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        var oldApi = await SignedIn(user);
        var link = (string)(await (await SignedIn(admin)).Post($"/admin/users/{user.Id}/reset-link").Ok())["link"]!;
        var visitor = Client();
        await visitor.Post("/auth/password-reset/complete", new { token = Token(link), password = "a brand new password" }).Expect(HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldApi.Get("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().Login(user.Email, "a brand new password")).StatusCode);
        await visitor.Post("/auth/password-reset/complete", new { token = Token(link), password = "another password!" }).Expect(HttpStatusCode.Gone);
        await using var db = Env.Db();
        var actions = await db.AuditEvents.Select(e => e.Action).ToListAsync();
        Assert.Contains("password_reset.link_created", actions);
        Assert.Contains("password_reset.used", actions);
    }

    [Fact]
    public async Task SelfServiceResetAnswersTheSameForEveryone()
    {
        var known = await Client().Post("/auth/password-reset/request", new { email = "a@example.com" });
        var unknown = await Client().Post("/auth/password-reset/request", new { email = "zz@example.com" });
        Assert.Equal(HttpStatusCode.Accepted, known.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(await known.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ChangePasswordSignsOutOtherSessions()
    {
        var user = await MakeUser("asha@example.com");
        var phone = await SignedIn(user);
        var laptop = await SignedIn(user);
        await laptop.Post("/auth/password", new { current_password = "nope", new_password = new string('x', 12) }).Expect((HttpStatusCode)422);
        await laptop.Post("/auth/password", new { current_password = Factories.Password, new_password = new string('x', 12) }).Expect(HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.OK, (await laptop.Get("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.Get("/auth/me")).StatusCode);
    }

    [Fact]
    public async Task RequesterAccountsSignInButOnlyReachThePortalSide()
    {
        var requester = await MakeUser("req@example.com", accountType: "requester");
        var api = await SignedIn(requester);
        Assert.Equal("requester", (string?)api.User!["account_type"]);
        Assert.Equal("requester", (string?)(await api.Get("/auth/me").Ok())["user"]!["account_type"]);
        await api.Get("/notifications").Expect(HttpStatusCode.OK);
        // Staff-only routes are refused before anything else is looked up.
        var admin = await api.Get("/admin/users");
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        Assert.Equal("forbidden", await admin.ErrorCode());
    }
}
