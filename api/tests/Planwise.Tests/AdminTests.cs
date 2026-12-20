using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Admin screens: people, invites, the status page and the audit trail.</summary>
public class AdminTests(TestEnv env) : ApiTest(env)
{
    [Fact]
    public async Task StatusPageHasSixChecks()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var body = await (await SignedIn(admin)).Get("/admin/status").Ok();
        var checks = body["checks"]!.AsArray();
        Assert.Equal(["licence", "backups", "worker", "disk", "email", "tls"], checks.Select(c => (string)c!["key"]!));
        foreach (var check in checks)
        {
            Assert.Contains((string)check!["level"]!, new[] { "ok", "warn", "critical" });
            Assert.Contains("docs/ops.md", (string)check["fix"]!);
        }
        Assert.Contains((string)body["level"]!, new[] { "warn", "critical" });
    }

    [Fact]
    public async Task StatusPageReadsBackupAndWorkerRuns()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await using (var db = Env.Db())
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO job_runs (job, period_key, status, finished_at, detail) VALUES
                ('backup', '2026-12-01', 'ok', now(), '{{"offsite": "uploaded", "tls": {{"not_after": "Dec  1 00:00:00 2099 GMT"}}}}'),
                ('worker', 'heartbeat', 'ok', now(), '{{}}')
                """);
        }
        var checks = (await (await SignedIn(admin)).Get("/admin/status").Ok())["checks"]!.AsArray()
            .ToDictionary(c => (string)c!["key"]!, c => c!);
        Assert.Equal("ok", (string?)checks["backups"]["level"]);
        Assert.Equal("ok", (string?)checks["worker"]["level"]);
        Assert.Equal("ok", (string?)checks["tls"]["level"]);
    }

    [Fact]
    public void CertificateDatesParseLikeOpenssl()
    {
        Assert.Equal(new DateTime(2099, 12, 1, 0, 0, 0, DateTimeKind.Utc), Admin.ParseCertificateDate("Dec  1 00:00:00 2099 GMT"));
        Assert.Null(Admin.ParseCertificateDate("not a date"));
    }

    [Fact]
    public async Task TestEmailNeedsSmtp()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await (await SignedIn(admin)).Post("/admin/status/test-email").Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AuditLogListsAdminActions()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var other = await MakeUser("other@example.com");
        var api = await SignedIn(admin);
        await api.Patch($"/admin/users/{other.Id}", new { display_name = "Other Person" }).Expect(HttpStatusCode.OK);
        await api.Post($"/admin/users/{other.Id}/reset-link").Expect(HttpStatusCode.OK);
        var entries = (await api.Get("/admin/audit").Ok()).AsArray();
        Assert.Equal("password_reset.link_created", (string?)entries[0]!["action"]);
        Assert.Equal(admin.DisplayName, (string?)entries[0]!["actor"]);
    }

    [Fact]
    public async Task OrdinaryPeopleCannotUseAdminScreens()
    {
        var api = await SignedIn(await MakeUser("asha@example.com"));
        await api.Get("/admin/users").Expect(HttpStatusCode.Forbidden);
        await api.Get("/admin/status").Expect(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UserListShowsAccountTypes()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeUser("req@example.com", accountType: "requester");
        var users = (await (await SignedIn(admin)).Get("/admin/users").Ok())["users"]!.AsArray();
        Assert.Equal("requester", (string?)users.First(u => (string?)u!["email"] == "req@example.com")!["account_type"]);
        Assert.Equal("staff", (string?)users.First(u => (string?)u!["email"] == "admin@example.com")!["account_type"]);
    }

    [Fact]
    public async Task RequesterInvitesCannotCarryAProjectOrAdminRights()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeProject("MKT");
        var api = await SignedIn(admin);
        foreach (var body in new object[]
                 {
                     new { email = "r1@example.com", account_type = "requester", project_key = "MKT" },
                     new { email = "r2@example.com", account_type = "requester", make_admin = true },
                 })
        {
            var refused = await api.Post("/admin/invites", body);
            Assert.Equal((HttpStatusCode)422, refused.StatusCode);
            Assert.Equal("account_type", (string?)(await refused.Json())["error"]!["details"]!["fields"]![0]!["field"]);
        }
        await api.Post("/admin/invites", new { email = "r3@example.com", account_type = "nobody" }).Expect((HttpStatusCode)422);
    }

    [Fact]
    public async Task AcceptingARequesterInviteCreatesARequesterAccount()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var created = await (await SignedIn(admin)).Post("/admin/invites", new { email = "req@example.com", account_type = "requester" })
            .Ok(HttpStatusCode.Created);
        Assert.Equal("requester", (string?)created["invite"]!["account_type"]);
        var token = ((string)created["link"]!).Split("#token=")[1];
        var accepted = await Client().Post("/auth/invites/accept", new { token, display_name = "Rita", password = Factories.Password }).Ok();
        Assert.Equal("requester", (string?)accepted["user"]!["account_type"]);
        Assert.False((bool)accepted["user"]!["is_admin"]!);
        await using var db = Env.Db();
        var user = await db.Users.FirstAsync(u => u.Email == "req@example.com");
        Assert.Equal("requester", user.AccountType);
        Assert.False(await db.ProjectMembers.AnyAsync(m => m.UserId == user.Id));
    }

    [Fact]
    public async Task MakingSomeoneARequesterRemovesMembershipsAndAdminRights()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var other = await MakeUser("other@example.com", isAdmin: true);
        await MakeProject("MKT", new Dictionary<User, string> { [other] = "member" });
        var api = await SignedIn(admin);
        var changed = await api.Patch($"/admin/users/{other.Id}", new { account_type = "requester" }).Ok();
        Assert.Equal("requester", (string?)changed["account_type"]);
        Assert.False((bool)changed["is_admin"]!);
        await using (var db = Env.Db())
        {
            Assert.False(await db.ProjectMembers.AnyAsync(m => m.UserId == other.Id));
            Assert.Contains("user.account_type_changed", await db.AuditEvents.Select(e => e.Action).ToListAsync());
        }
        await api.Patch($"/admin/users/{other.Id}", new { is_admin = true }).Expect((HttpStatusCode)422);
        var back = await api.Patch($"/admin/users/{other.Id}", new { account_type = "staff" }).Ok();
        Assert.Equal("staff", (string?)back["account_type"]);
    }

    [Fact]
    public async Task AdminsNameWhoMayUseMeetingsAndAi()
    {
        var admin = await MakeUser("admin@example.com", "Sita Admin", isAdmin: true);
        var asha = await MakeUser("asha@example.com", "Asha");
        var api = await SignedIn(admin);
        var listed = ((JsonArray)(await api.Get("/admin/users").Ok())["users"]!).Single(u => (string)u!["email"]! == asha.Email)!;
        Assert.False((bool)listed["ai_access"]!);
        var updated = await api.Patch($"/admin/users/{asha.Id}", new { ai_access = true }).Ok();
        Assert.True((bool)updated["ai_access"]!);
        // Saying the same again changes nothing and is not audited twice.
        await api.Patch($"/admin/users/{asha.Id}", new { ai_access = true }).Expect(HttpStatusCode.OK);
        listed = ((JsonArray)(await api.Get("/admin/users").Ok())["users"]!).Single(u => (string)u!["email"]! == asha.Email)!;
        Assert.True((bool)listed["ai_access"]!);
        Assert.False((bool)(await api.Patch($"/admin/users/{asha.Id}", new { ai_access = (bool?)null }).Ok())["ai_access"]!);
        await using var db = Env.Db();
        var actions = await db.AuditEvents.Where(e => e.TargetId == asha.Id).OrderBy(e => e.CreatedAt).Select(e => e.Action).ToListAsync();
        Assert.Equal(["user.ai_access_granted", "user.ai_access_removed"], actions);
    }

    [Fact]
    public async Task MalformedIdsAreValidationErrors()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await (await SignedIn(admin)).Patch("/admin/users/not-a-uuid", new JsonObject()).Expect((HttpStatusCode)422);
    }
}
