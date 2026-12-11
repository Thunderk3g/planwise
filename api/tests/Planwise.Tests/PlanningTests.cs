// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The people and projects test_planning.py starts from: MKT (lead admin, member) and OPS (outsider admin).</summary>
public abstract class PlanningTestBase(TestEnv env) : ApiTest(env)
{
    protected User Admin = null!, Lead = null!, Member = null!, Outsider = null!;
    protected Project Mkt = null!;
    protected DateOnly Today;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        Admin = await MakeUser("admin@example.com", "Sita Admin", isAdmin: true);
        Lead = await MakeUser("lead@example.com", "Asha Lead");
        Member = await MakeUser("member@example.com", "Bikash Member");
        Outsider = await MakeUser("outsider@example.com", "Oscar Outsider");
        Mkt = await MakeProject("MKT", new Dictionary<User, string> { [Lead] = "admin", [Member] = "member" });
        await MakeProject("OPS", new Dictionary<User, string> { [Outsider] = "admin" });
        Today = Env.Settings.Today();
    }

    protected Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    protected static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    protected static async Task<JsonNode> Task(Api api, object body) =>
        await api.Post("/projects/MKT/issues", body).Ok(HttpStatusCode.Created);

    protected async Task<string> StatusId(string name) => (await Factories.Statuses(Env, Mkt))[name].Id.ToString();
}

/// <summary>Phases, task lists, roll-up and dependencies (test_planning.py).</summary>
public class PlanningTests(TestEnv env) : PlanningTestBase(env)
{
    [Fact]
    public async Task PhasesTaskListsAndRollUp()
    {
        var lead = await As(Lead);
        var phase = await lead.Post("/projects/MKT/phases", new { name = "Plan", start_date = Iso(Today), end_date = Iso(Today.AddDays(9)) })
            .Ok(HttpStatusCode.Created);
        var phaseId = (string)phase["id"]!;
        var taskList = await lead.Post("/projects/MKT/task-lists", new { name = "Research", phase_id = phaseId }).Ok(HttpStatusCode.Created);
        var listId = (string)taskList["id"]!;
        var done = await StatusId("Done");
        var parent = await Task(lead, new { title = "Write the brief", task_list_id = listId, estimate_hours = 10 });
        var first = await Task(lead, new { title = "Outline", parent_task_id = (string)parent["id"]!, estimate_hours = 3 });
        await Task(lead, new { title = "Draft", parent_task_id = (string)parent["id"]!, estimate_hours = 5 });
        await Task(lead, new { title = "Interview customers", task_list_id = listId, estimate_hours = 4 });
        // A sub-task sits in its parent's list, and goes one level deep.
        Assert.Equal(listId, (string?)first["task_list"]!["id"]);
        Assert.Equal((string?)parent["key"], (string?)first["parent_task"]!["key"]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/issues", new { title = "Too deep", parent_task_id = (string)first["id"]! })).StatusCode);
        await lead.Patch($"/issues/{first["key"]}", new { status_id = done }).Expect(HttpStatusCode.OK);

        var outline = await lead.Get("/projects/MKT/outline").Ok();
        // Leaves: Outline (done), Draft, Interview customers. The parent is not a leaf.
        var rollup = outline["project"]!["rollup"]!;
        Assert.Equal(3, (int)rollup["task_count"]!);
        Assert.Equal(1, (int)rollup["done_count"]!);
        Assert.Equal(33, (int)rollup["percent_complete"]!);
        // The parent's own 10 hours give way to its sub-tasks' 3 + 5.
        Assert.Equal(12, (double)outline["phases"]![0]!["rollup"]!["estimate_hours"]!);
        Assert.Equal("Plan", (string?)outline["phases"]![0]!["name"]);
        Assert.Equal(3, (int)outline["task_lists"]![0]!["rollup"]!["task_count"]!);
        Assert.False((bool)outline["truncated"]!);
        var byKey = ((JsonArray)outline["tasks"]!).ToDictionary(t => (string)t!["key"]!);
        Assert.Equal(2, (int)byKey[(string)parent["key"]!]!["subtasks"]!["total"]!);
        Assert.Equal(1, (int)byKey[(string)parent["key"]!]!["subtasks"]!["done"]!);
        Assert.Equal(50, (int)byKey[(string)parent["key"]!]!["percent_complete"]!);

        var listed = await lead.Get($"/projects/MKT/issues?phase={phaseId}").Ok();
        Assert.Equal(4, ((JsonArray)listed["items"]!).Count);
        // Deleting the phase keeps its lists; deleting the list keeps its tasks.
        await lead.Delete($"/projects/MKT/phases/{phaseId}").Expect(HttpStatusCode.NoContent);
        Assert.Null((await lead.Get("/projects/MKT/outline").Ok())["task_lists"]![0]!["phase_id"]);
        await lead.Delete($"/projects/MKT/task-lists/{listId}").Expect(HttpStatusCode.NoContent);
        Assert.Null((await lead.Get($"/issues/{parent["key"]}").Ok())["task_list"]);
    }

    [Fact]
    public async Task FinishingARepeatingTaskCreatesTheNextOne()
    {
        var lead = await As(Lead);
        var done = await StatusId("Done");
        var item = await Task(lead, new
        {
            title = "Weekly report",
            start_date = Iso(Today),
            due_date = Iso(Today.AddDays(1)),
            recurrence = new { unit = "week", interval = 1, remaining = 2 },
        });
        Assert.Equal("{\"unit\":\"week\",\"interval\":1,\"remaining\":2}", item["recurrence"]!.ToJsonString());
        Assert.Null(item["repeat_of"]);
        var finished = await lead.Patch($"/issues/{item["key"]}", new { status_id = done }).Ok();
        Issue first, second;
        await using (var db = Env.Db())
        {
            var issues = await db.Issues.Where(i => i.Title == "Weekly report").OrderBy(i => i.Number).ToListAsync();
            Assert.Equal(2, issues.Count);
            (first, second) = (issues[0], issues[1]);
        }
        // The finished item says where its next copy went (the item page and board show it).
        var next = finished["next_occurrence"]!;
        Assert.Equal($"MKT-{second.Number}", (string?)next["key"]);
        Assert.Equal(Iso(Today.AddDays(8)), (string?)next["due_date"]);
        Assert.Equal(Iso(Today.AddDays(7)), (string?)next["start_date"]);
        Assert.Equal("To Do", (string?)next["status"]);
        Assert.Equal(4, ((JsonObject)next).Count);
        var copy = await lead.Get($"/issues/MKT-{second.Number}").Ok();
        Assert.Null(copy["next_occurrence"]);
        Assert.Equal((string?)item["key"], (string?)copy["repeat_of"]);
        var board = (JsonArray)(await lead.Get("/projects/MKT/board").Ok())["issues"]!;
        Assert.Equal((string?)item["key"], (string?)board.Single(i => (string?)i!["key"] == $"MKT-{second.Number}")!["repeat_of"]);
        Assert.Null(first.Recurrence);
        Assert.Equal(Today.AddDays(8), second.DueDate);
        Assert.Equal(1, (int)second.Recurrence!["remaining"]!);
        // The last repeat ends the series.
        await lead.Patch($"/issues/MKT-{second.Number}", new { status_id = done }).Expect(HttpStatusCode.OK);
        await using (var db = Env.Db())
        {
            var third = await db.Issues.Where(i => i.Title == "Weekly report").OrderByDescending(i => i.Number).FirstAsync();
            Assert.Equal(second.Number + 1, third.Number);
            Assert.Null(third.Recurrence);
        }
        // A task that does not repeat creates nothing when finished (here via the board).
        var oneOff = await Task(lead, new { title = "One-off" });
        var moved = await lead.Post($"/issues/{oneOff["key"]}/move", new { status_id = done }).Ok();
        Assert.True(((JsonObject)moved).ContainsKey("next_occurrence"));
        Assert.Null(moved["next_occurrence"]);
    }

    [Fact]
    public async Task PhasesNeedAProjectAdminAndAMemberAsOwner()
    {
        var member = await As(Member);
        var lead = await As(Lead);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Post("/projects/MKT/phases", new { name = "Mine" })).StatusCode);
        var bad = await lead.Post("/projects/MKT/phases", new { name = "Plan", owner_id = Outsider.Id });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        var phase = await lead.Post("/projects/MKT/phases", new { name = "Plan", owner_id = Member.Id }).Ok(HttpStatusCode.Created);
        Assert.Equal("Bikash Member", (string?)phase["owner"]!["display_name"]);
        var renamed = await lead.Patch($"/projects/MKT/phases/{phase["id"]}", new { name = "Build" }).Ok();
        Assert.Equal("Build", (string?)renamed["name"]);
        Assert.Equal("Bikash Member", (string?)renamed["owner"]!["display_name"]);
        // Members may add lists but not delete them.
        var list = await member.Post("/projects/MKT/task-lists", new { name = "Ideas" }).Ok(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Delete($"/projects/MKT/task-lists/{list["id"]}")).StatusCode);
    }

    [Fact]
    public async Task ReferencesMustStayInsideTheProject()
    {
        var lead = await As(Lead);
        var other = await As(Outsider);
        var foreignPhase = await other.Post("/projects/OPS/phases", new { name = "Elsewhere" }).Ok(HttpStatusCode.Created);
        var foreignList = await other.Post("/projects/OPS/task-lists", new { name = "Elsewhere" }).Ok(HttpStatusCode.Created);
        var foreignTask = await other.Post("/projects/OPS/issues", new { title = "Elsewhere" }).Ok(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/issues", new { title = "x", task_list_id = (string)foreignList["id"]! })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/issues", new { title = "x", parent_task_id = (string)foreignTask["id"]! })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post("/projects/MKT/task-lists", new { name = "x", phase_id = (string)foreignPhase["id"]! })).StatusCode);
        var mine = await Task(lead, new { title = "Mine" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await lead.Post($"/issues/{mine["key"]}/dependencies", new { predecessor_key = (string)foreignTask["key"]! })).StatusCode);
        // Another project's phase is simply not found under this project's path.
        Assert.Equal(HttpStatusCode.NotFound, (await lead.Patch($"/projects/MKT/phases/{foreignPhase["id"]}", new { })).StatusCode);
    }

    [Fact]
    public async Task DependenciesRefuseCircles()
    {
        var lead = await As(Lead);
        var first = await Task(lead, new { title = "First" });
        var second = await Task(lead, new { title = "Second" });
        var third = await Task(lead, new { title = "Third" });
        var link = await lead.Post($"/issues/{second["key"]}/dependencies", new { predecessor_key = (string)first["key"]! }).Ok(HttpStatusCode.Created);
        Assert.Equal([(string)first["key"]!], ((JsonArray)link["blocked_by"]!).Select(b => (string)b!["key"]!).ToList());
        await lead.Post($"/issues/{third["key"]}/dependencies", new { predecessor_key = ((string)second["key"]!).ToLowerInvariant() })
            .Expect(HttpStatusCode.Created);
        var again = await lead.Post($"/issues/{third["key"]}/dependencies", new { predecessor_key = (string)second["key"]! });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        var self = await lead.Post($"/issues/{third["key"]}/dependencies", new { predecessor_key = (string)third["key"]! });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        var circle = await lead.Post($"/issues/{first["key"]}/dependencies", new { predecessor_key = (string)third["key"]! });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, circle.StatusCode);
        Assert.Contains("circle", (string)(await circle.Json())["error"]!["message"]!);
        Assert.Equal((string?)second["key"], (string?)(await lead.Get($"/issues/{first["key"]}").Ok())["blocks"]![0]!["key"]);
        Assert.Equal(2, ((JsonArray)(await lead.Get("/projects/MKT/outline").Ok())["dependencies"]!).Count);
        var removed = await lead.Delete($"/issues/{second["key"]}/dependencies/{first["id"]}").Ok();
        Assert.Empty((JsonArray)removed["blocked_by"]!);
        Assert.Equal("not_found", await (await lead.Delete($"/issues/{second["key"]}/dependencies/{first["id"]}")).ErrorCode());
        var history = (JsonArray)(await lead.Get($"/issues/{second["key"]}/history").Ok());
        Assert.Equal(2, history.Count(e => (string?)e!["field"] == "dependency"));
    }

    [Fact]
    public async Task DocumentsAndOutlineStayInsideTheProject()
    {
        var lead = await As(Lead);
        Assert.Empty((JsonArray)(await lead.Get("/projects/MKT/documents").Ok()));
        var outsider = await As(Outsider);
        Assert.Equal("not_found", await (await outsider.Get("/projects/MKT/outline")).ErrorCode());
        Assert.Equal("not_found", await (await outsider.Get("/projects/MKT/documents")).ErrorCode());
    }
}
