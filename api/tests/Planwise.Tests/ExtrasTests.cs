// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Pages, teams, custom fields, workflow rules and following (test_planning.py).</summary>
public class ExtrasTests(TestEnv env) : ApiTest(env)
{
    private User _admin = null!, _lead = null!, _member = null!, _outsider = null!;
    private Project _mkt = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _admin = await MakeUser("admin@example.com", "Sita Admin", isAdmin: true);
        _lead = await MakeUser("lead@example.com", "Asha Lead");
        _member = await MakeUser("member@example.com", "Bikash Member");
        _outsider = await MakeUser("outsider@example.com", "Oscar Outsider");
        _mkt = await MakeProject("MKT", new Dictionary<User, string> { [_lead] = "admin", [_member] = "member" });
        await MakeProject("OPS", new Dictionary<User, string> { [_outsider] = "admin" });
    }

    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    private async Task<Issue> InsertIssue(string title, JsonObject? customFields = null)
    {
        await using var db = Env.Db();
        var project = await db.Projects.SingleAsync(p => p.Id == _mkt.Id);
        var status = await db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).FirstAsync();
        var issue = new Issue
        {
            ProjectId = project.Id,
            Number = project.NextIssueNumber,
            Title = title,
            StatusId = status.Id,
            ReporterId = _lead.Id,
            Rank = "a" + project.NextIssueNumber,
            CustomFields = customFields ?? [],
        };
        project.NextIssueNumber++;
        db.Issues.Add(issue);
        await db.SaveChangesAsync();
        return issue;
    }

    [Fact]
    public async Task Pages()
    {
        var member = await As(_member);
        var lead = await As(_lead);
        var page = await member.Post("/projects/MKT/pages", new { title = "Brand guide", body_md = "Use **blue**." }).Ok(HttpStatusCode.Created);
        Assert.Contains("<strong>blue</strong>", (string)page["body_html"]!);
        Assert.Equal("Bikash Member", (string?)page["created_by"]!["display_name"]);
        var list = (JsonArray)(await lead.Get("/projects/MKT/pages").Ok());
        Assert.Equal(["Brand guide"], list.Select(p => (string)p!["title"]!).ToList());
        Assert.Null(list[0]!["body_md"]);
        var id = (string)page["id"]!;
        var edited = await lead.Patch($"/projects/MKT/pages/{id}", new { body_md = "Use green." }).Ok();
        Assert.Equal("Asha Lead", (string?)edited["updated_by"]!["display_name"]);
        Assert.Equal("Brand guide", (string?)edited["title"]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.Post("/projects/MKT/pages", new { title = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Delete($"/projects/MKT/pages/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await As(_outsider)).Get($"/projects/MKT/pages/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await As(_outsider)).Get($"/projects/OPS/pages/{id}")).StatusCode);
        await lead.Delete($"/projects/MKT/pages/{id}").Expect(HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await lead.Get($"/projects/MKT/pages/{id}")).StatusCode);
    }

    [Fact]
    public async Task TeamsAddTheirPeopleToAProject()
    {
        var admin = await As(_admin);
        var lead = await As(_lead);
        var newcomer = await MakeUser("new@example.com", "Deepa New");
        var team = await admin.Post("/teams", new { name = "Design", user_ids = new[] { newcomer.Id, _member.Id } }).Ok(HttpStatusCode.Created);
        Assert.Equal(2, ((JsonArray)team["members"]!).Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await lead.Post("/teams", new { name = "Mine" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.Post("/teams", new { name = "design" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.Post("/teams", new { name = "Other", user_ids = new[] { Guid.NewGuid() } })).StatusCode);
        Assert.Equal(["Design"], ((JsonArray)(await lead.Get("/teams").Ok())).Select(t => (string)t!["name"]!).ToList());
        var id = (string)team["id"]!;
        var added = await lead.Post($"/projects/MKT/teams/{id}/add", new { role = "member" }).Ok();
        Assert.Equal("{\"team\":\"Design\",\"added\":1,\"already_members\":1}", added.ToJsonString());
        var members = ((JsonArray)(await lead.Get("/projects/MKT/members").Ok())).Select(m => (string)m!["user"]!["display_name"]!);
        Assert.Contains("Deepa New", members);
        var renamed = await admin.Patch($"/teams/{id}", new { user_ids = Array.Empty<Guid>() }).Ok();
        Assert.Empty((JsonArray)renamed["members"]!);
        await admin.Delete($"/teams/{id}").Expect(HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Delete($"/teams/{id}")).StatusCode);
    }

    [Fact]
    public async Task CustomFields()
    {
        var lead = await As(_lead);
        var region = await lead.Post("/projects/MKT/fields", new { name = "Region", kind = "select", options = new[] { "East", "West", "East", " " } }).Ok(HttpStatusCode.Created);
        Assert.Equal("[\"East\",\"West\"]", region["options"]!.ToJsonString());
        var cost = await lead.Post("/projects/MKT/fields", new { name = "Cost", kind = "number" }).Ok(HttpStatusCode.Created);
        Assert.Equal(1, (int)cost["position"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lead.Post("/projects/MKT/fields", new { name = "region" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lead.Post("/projects/MKT/fields", new { name = "Size", kind = "select" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lead.Post("/projects/MKT/fields", new { name = "Size", kind = "colour" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await As(_member)).Post("/projects/MKT/fields", new { name = "Size" })).StatusCode);
        var renamed = await lead.Patch($"/projects/MKT/fields/{region["id"]}", new { options = new[] { "North" } }).Ok();
        Assert.Equal("[\"North\"]", renamed["options"]!.ToJsonString());

        var costId = (string)cost["id"]!;
        var regionId = (string)region["id"]!;
        var issue = await InsertIssue("Flyers", new JsonObject { [regionId] = "North", [costId] = 1200 });
        await lead.Delete($"/projects/MKT/fields/{costId}").Expect(HttpStatusCode.NoContent);
        await using (var db = Env.Db())
            Assert.Equal($"{{\"{regionId}\":\"North\"}}", (await db.Issues.SingleAsync(i => i.Id == issue.Id)).CustomFields.ToJsonString());
        Assert.Equal(["Region"], ((JsonArray)(await lead.Get("/projects/MKT/fields").Ok())).Select(f => (string)f!["name"]!).ToList());
    }

    [Fact]
    public async Task WorkflowRules()
    {
        var lead = await As(_lead);
        var done = (await Factories.Statuses(Env, _mkt))["Done"].Id;
        var review = await lead.Post("/projects/MKT/rules", new
        {
            name = "Tell Bikash when work is done",
            trigger = "status_changed",
            to_status_id = done,
            action = "notify_user",
            action_user_id = _member.Id,
        }).Ok(HttpStatusCode.Created);
        Assert.Equal("Done", (string?)review["to_status"]!["name"]);
        Assert.Equal("Bikash Member", (string?)review["action_user"]!["display_name"]);
        var urgent = await lead.Post("/projects/MKT/rules", new
        {
            name = "New work goes to Bikash",
            trigger = "created",
            to_status_id = done,
            action = "assign_user",
            action_user_id = _member.Id,
            action_priority = 1,
        }).Ok(HttpStatusCode.Created);
        Assert.Null(urgent["to_status"]);
        Assert.Null(urgent["action_priority"]);
        var bad = await lead.Post("/projects/MKT/rules", new { name = "x", trigger = "created", action = "notify_user", action_user_id = _outsider.Id });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/rules", new { name = "x", trigger = "created", action = "set_priority" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/rules", new { name = "x", trigger = "sometimes", action = "set_priority", action_priority = 2 })).StatusCode);

        var off = await lead.Patch($"/projects/MKT/rules/{urgent["id"]}", new { is_active = false }).Ok();
        Assert.False((bool)off["is_active"]!);
        var priority = await lead.Patch($"/projects/MKT/rules/{urgent["id"]}", new { action = "set_priority", action_priority = 2 }).Ok();
        Assert.Null(priority["action_user"]);
        Assert.Equal(2, (int)priority["action_priority"]!);
        await lead.Delete($"/projects/MKT/rules/{review["id"]}").Expect(HttpStatusCode.NoContent);
        Assert.Single((JsonArray)(await lead.Get("/projects/MKT/rules").Ok()));
    }

    [Fact]
    public async Task FollowingNeedsALiveIssue()
    {
        await ProjectsTests.RequireIssuesPort();
        var issue = await InsertIssue("Order banners");
        var member = await As(_member);
        var followed = await member.Post($"/issues/MKT-{issue.Number}/follow").Ok();
        Assert.True((bool)followed["is_following"]!);
        Assert.False((bool)(await member.Delete($"/issues/MKT-{issue.Number}/follow").Ok())["is_following"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await (await As(_outsider)).Post($"/issues/MKT-{issue.Number}/follow")).StatusCode);
    }

    [Fact]
    public async Task OutsidersSeeNothingFromProjectsTheyAreNotIn()
    {
        const string marker = "CANARY-7391";
        await (await As(_lead)).Post("/projects/MKT/pages", new { title = marker, body_md = marker }).Expect(HttpStatusCode.Created);
        var outsider = await As(_outsider);
        foreach (var path in new[] { "/project-groups", "/projects", "/teams", "/users" })
        {
            var response = await outsider.Get(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain(marker, await response.Content.ReadAsStringAsync());
        }
        Assert.Equal("not_found", await (await outsider.Get("/projects/MKT/pages")).ErrorCode());
        Assert.Equal("not_found", await (await outsider.Get("/projects/MKT")).ErrorCode());
    }
}
