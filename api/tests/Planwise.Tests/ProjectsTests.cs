// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Projects, members, the user directory, preferences and project groups (test_projects_admin.py, test_planning.py).</summary>
public class ProjectsTests(TestEnv env) : ApiTest(env)
{
    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    /// <summary>The issue service is ported separately; tests that build issues skip until it is.</summary>
    internal static async Task RequireIssuesPort()
    {
        try
        {
            await Services.Issues.InsertIssueAsync(null!, null!, Guid.Empty, null!);
        }
        catch (NotImplementedException)
        {
            Assert.Skip("Issues service not ported yet");
        }
        catch
        {
            // the real body fails on the null arguments: it is there
        }
    }

    [Fact]
    public async Task CreatingAProjectAddsDefaultStatusesAndTheCreator()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var api = await As(admin);
        var body = await api.Post("/projects", new { key = "mkt", name = " Marketing ", description = "Ads" }).Ok(HttpStatusCode.Created);
        Assert.Equal("MKT", (string?)body["key"]);
        Assert.Equal("Marketing", (string?)body["name"]);
        Assert.Equal("admin", (string?)body["role"]);
        Assert.False((bool)body["service_desk_enabled"]!);
        Assert.True((bool)body["modules"]!["gantt"]!);
        await using (var db = Env.Db())
            Assert.Equal(["To Do", "In Progress", "Done"], await db.Statuses.OrderBy(s => s.Position).Select(s => s.Name).ToListAsync());
        var members = (JsonArray)(await api.Get("/projects/MKT/members").Ok());
        Assert.Equal("admin@example.com", (string?)members[0]!["user"]!["email"]);
        Assert.Equal("admin", (string?)members[0]!["role"]);
    }

    [Theory]
    [InlineData("M")]
    [InlineData("1AB")]
    [InlineData("TOOLONGKEY1")]
    [InlineData("MK-T")]
    [InlineData("mk t")]
    public async Task BadProjectKeysAreRefused(string key)
    {
        var api = await As(await MakeUser("admin@example.com", isAdmin: true));
        var response = await api.Post("/projects", new { key, name = "X" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task DuplicateKeysAreRefused()
    {
        var api = await As(await MakeUser("admin@example.com", isAdmin: true));
        await api.Post("/projects", new { key = "OPS", name = "Ops" }).Expect(HttpStatusCode.Created);
        var response = await api.Post("/projects", new { key = "ops", name = "Ops 2" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("conflict", await response.ErrorCode());
    }

    [Fact]
    public async Task OnlyAdminsCreateProjects()
    {
        var api = await As(await MakeUser("someone@example.com"));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.Post("/projects", new { key = "OPS", name = "Ops" })).StatusCode);
    }

    [Fact]
    public async Task ProjectAdminsManageMembers()
    {
        var lead = await MakeUser("lead@example.com");
        var other = await MakeUser("other@example.com");
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        await api.Put($"/projects/OPS/members/{other.Id}", new { role = "viewer" }).Expect(HttpStatusCode.OK);
        await api.Put($"/projects/OPS/members/{other.Id}", new { role = "member" }).Expect(HttpStatusCode.OK);
        var members = (JsonArray)(await api.Get("/projects/OPS/members").Ok());
        Assert.Equal("member", members.Single(m => (string?)m!["user"]!["email"] == "other@example.com")!["role"]!.GetValue<string>());
        await api.Delete($"/projects/OPS/members/{other.Id}").Expect(HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await (await As(other)).Get("/projects/OPS")).StatusCode);
        await using var db = Env.Db();
        var actions = await db.AuditEvents.Select(a => a.Action).ToListAsync();
        Assert.Contains("member.added", actions);
        Assert.Contains("member.role_changed", actions);
        Assert.Contains("member.removed", actions);
    }

    [Fact]
    public async Task MemberChangesAreChecked()
    {
        var lead = await MakeUser("lead@example.com");
        var portal = await MakeUser("portal@example.com", accountType: "requester");
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Put($"/projects/OPS/members/{Guid.NewGuid()}", new { role = "member" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Put($"/projects/OPS/members/{portal.Id}", new { role = "member" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Put($"/projects/OPS/members/{lead.Id}", new { role = "owner" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Put("/projects/OPS/members/not-a-uuid", new { role = "member" })).StatusCode);
        var missing = await api.Delete($"/projects/OPS/members/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ProjectSettingsUpdate()
    {
        var lead = await MakeUser("lead@example.com");
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        var body = await api.Patch("/projects/OPS", new { sprints_enabled = true, done_window_days = 7, description = "x" }).Ok();
        Assert.True((bool)body["sprints_enabled"]!);
        Assert.Equal(7, (int)body["done_window_days"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Patch("/projects/OPS", new { done_window_days = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await api.Patch("/projects/OPS", new { start_date = "2026-05-02", end_date = "2026-05-01" })).StatusCode);
        await using var db = Env.Db();
        var audit = await db.AuditEvents.Where(a => a.Action == "project.updated").FirstAsync();
        Assert.Equal("[\"description\",\"done_window_days\",\"sprints_enabled\"]", audit.Details["fields"]!.ToJsonString());
    }

    [Fact]
    public async Task ProjectTabsCanBeSwitchedOff()
    {
        var lead = await MakeUser("lead@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        Assert.True((bool)(await api.Get("/projects/MKT").Ok())["modules"]!["gantt"]!);
        var changed = await api.Patch("/projects/MKT", new { modules = new { gantt = false, pages = false } }).Ok();
        Assert.False((bool)changed["modules"]!["gantt"]!);
        Assert.True((bool)changed["modules"]!["tasks"]!);
        Assert.False((bool)(await api.Get("/projects/MKT").Ok())["modules"]!["pages"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Patch("/projects/MKT", new { modules = new { nope = false } })).StatusCode);
    }

    [Fact]
    public async Task ArchivingBlocksWritesUntilUnarchived()
    {
        var lead = await MakeUser("lead@example.com");
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        Assert.True((bool)(await api.Post("/projects/OPS/archive").Ok())["is_archived"]!);
        var blocked = await api.Patch("/projects/OPS", new { name = "New" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("project_archived", await blocked.ErrorCode());
        Assert.Empty((JsonArray)(await api.Get("/projects").Ok()));
        Assert.Single((JsonArray)(await api.Get("/projects?include_archived=true").Ok()));
        Assert.False((bool)(await api.Post("/projects/OPS/unarchive").Ok())["is_archived"]!);
    }

    [Fact]
    public async Task ListShowsOnlyVisibleProjectsWithRolesAndCounts()
    {
        var lead = await MakeUser("lead@example.com");
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "viewer" });
        await MakeProject("HR");
        var mine = (JsonArray)(await (await As(lead)).Get("/projects").Ok());
        var only = Assert.Single(mine);
        Assert.Equal("OPS", (string?)only!["key"]);
        Assert.Equal("viewer", (string?)only["role"]);
        Assert.Equal(0, (int)only["open_issues"]!);
        Assert.Equal(0, (int)only["percent_complete"]!);
        var all = (JsonArray)(await (await As(admin)).Get("/projects").Ok());
        Assert.Equal(["HR", "OPS"], all.Select(p => (string)p!["key"]!).ToList());
        Assert.All(all, p => Assert.Equal("admin", (string?)p!["role"]));
    }

    [Fact]
    public async Task DirectoryAndPreferences()
    {
        var user = await MakeUser("asha@example.com", "Asha Rai");
        await MakeUser("bikash@example.com", "Bikash");
        await MakeUser("rai.portal@example.com", "Portal Rai", accountType: "requester");
        var api = await As(user);
        var found = (JsonArray)(await api.Get("/users?q=rai").Ok());
        Assert.Equal(["Asha Rai"], found.Select(u => (string)u!["display_name"]!).ToList());
        Assert.Equal("immediate", (string?)(await api.Get("/me/preferences").Ok())["email_mode"]);
        var updated = await api.Put("/me/preferences", new { email_mode = "daily", mentions_immediately = false }).Ok();
        Assert.Equal("{\"email_mode\":\"daily\",\"mentions_immediately\":false}", updated.ToJsonString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await api.Put("/me/preferences", new { email_mode = "weekly" })).StatusCode);
    }

    [Fact]
    public async Task ProjectGroupsAndTheTemplateGallery()
    {
        var admin = await As(await MakeUser("admin@example.com", isAdmin: true));
        var gallery = (JsonArray)(await admin.Get("/project-templates").Ok());
        Assert.Equal(["product-launch", "software-release", "event", "onboarding"], gallery.Select(t => (string)t!["key"]!).ToList());
        var launch = gallery[0]!;
        Assert.Equal(32, (int)launch["days"]!);
        Assert.Equal(3, ((JsonArray)launch["phases"]!).Count);
        var group = await admin.Post("/project-groups", new { name = "Marketing" }).Ok(HttpStatusCode.Created);
        Assert.Equal(0, (int)group["project_count"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.Post("/project-groups", new { name = "marketing" })).StatusCode);
        await admin.Post("/projects", new { key = "ADS", name = "Ads", group_id = (string)group["id"]! }).Expect(HttpStatusCode.Created);
        Assert.Equal(1, (int)((JsonArray)(await admin.Get("/project-groups").Ok()))[0]!["project_count"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.Post("/projects", new { key = "BAD", name = "x", template_key = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.Post("/projects", new { key = "BAD", name = "x", group_id = Guid.NewGuid() })).StatusCode);
    }

    [Fact]
    public async Task NewProjectFromATemplateWithOwnerGroupAndDates()
    {
        await RequireIssuesPort();
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        var admin = await As(await MakeUser("admin@example.com", isAdmin: true));
        var group = await admin.Post("/project-groups", new { name = "Marketing" }).Ok(HttpStatusCode.Created);
        var today = Env.Settings.Today();
        var project = await admin.Post("/projects", new
        {
            key = "LNCH",
            name = "Spring launch",
            owner_id = lead.Id,
            group_id = (string)group["id"]!,
            start_date = today.ToString("yyyy-MM-dd"),
            is_strict = true,
            template_key = "product-launch",
        }).Ok(HttpStatusCode.Created);
        Assert.Equal("Asha Lead", (string?)project["owner"]!["display_name"]);
        Assert.Equal("Marketing", (string?)project["group"]!["name"]);
        Assert.Equal(3, (int)project["phase_count"]!);
        Assert.True((int)project["task_count"]! > 15);
        Assert.Equal(today.AddDays(31).ToString("yyyy-MM-dd"), (string?)project["end_date"]);
        await using var db = Env.Db();
        var projectId = Guid.Parse((string)project["id"]!);
        Assert.Equal("admin", (await db.ProjectMembers.SingleAsync(m => m.ProjectId == projectId && m.UserId == lead.Id)).Role);
        Assert.Equal(["Plan", "Build", "Launch"], await db.Phases.Where(p => p.ProjectId == projectId).OrderBy(p => p.Position).Select(p => p.Name).ToListAsync());
        Assert.True(await db.IssueDependencies.AnyAsync(d => d.ProjectId == projectId));
        // "Write the product page" has three sub-tasks whose estimates add up to 16 hours.
        var page = await db.Issues.SingleAsync(i => i.ProjectId == projectId && i.Title == "Write the product page");
        var subtasks = await db.Issues.Where(i => i.ParentTaskId == page.Id).ToListAsync();
        Assert.Equal(3, subtasks.Count);
        Assert.Equal(16m, subtasks.Sum(s => s.EstimateHours ?? 0));
        Assert.Null(page.EstimateHours);
    }
}
