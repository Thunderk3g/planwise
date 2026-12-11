// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The board and card moves (test_board.py).</summary>
public class BoardTests(TestEnv env) : ApiTest(env)
{
    private User _member = null!;

    private async Task<Api> Setup()
    {
        _member = await MakeUser("member@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [_member] = "member" });
        await MakeProject("OPS", new Dictionary<User, string> { [_member] = "member" });
        return await Env.SignInDirect(Client(), _member);
    }

    private static async Task<Dictionary<string, string>> Statuses(Api api, string project = "MKT") =>
        ((JsonArray)await api.Get($"/projects/{project}/statuses").Ok()).ToDictionary(s => (string)s!["name"]!, s => (string)s!["id"]!);

    private static Task<JsonNode> New(Api api, string title, string project = "MKT") =>
        api.Post($"/projects/{project}/issues", new { title }).Ok(HttpStatusCode.Created);

    private static List<string> Column(JsonNode board, string name)
    {
        var titles = ((JsonArray)board["issues"]!).ToDictionary(i => (string)i!["id"]!, i => (string)i!["title"]!);
        var column = ((JsonArray)board["columns"]!).First(c => (string?)c!["name"] == name)!;
        return ((JsonArray)column["issue_ids"]!).Select(i => titles[(string)i!]).ToList();
    }

    [Fact]
    public async Task BoardColumnsFollowStatusOrderAndRank()
    {
        var api = await Setup();
        foreach (var title in new[] { "A", "B", "C" }) await New(api, title);
        var board = await api.Get("/projects/MKT/board").Ok();
        Assert.Equal(["To Do", "In Progress", "Done"], ((JsonArray)board["columns"]!).Select(c => (string)c!["name"]!));
        Assert.Equal(["A", "B", "C"], Column(board, "To Do"));
        Assert.Equal(3, (int)board["columns"]![0]!["total"]!);
    }

    [Fact]
    public async Task MovesReorderAndChangeStatus()
    {
        var api = await Setup();
        var a = await New(api, "A");
        var b = await New(api, "B");
        var c = await New(api, "C");
        var statuses = await Statuses(api);
        // C to the top of To Do: before A. A rank-only move adds no history.
        await api.Post($"/issues/{c["key"]}/move", new { status_id = statuses["To Do"], before_id = a["id"]!.ToString() }).Expect(HttpStatusCode.OK);
        Assert.Equal(["C", "A", "B"], Column(await api.Get("/projects/MKT/board").Ok(), "To Do"));
        await using (var db = Env.Db())
            Assert.False(await db.IssueEvents.AnyAsync(e => e.Kind == "field_changed"));
        // A into In Progress (an empty column), then B after it.
        await api.Post($"/issues/{a["key"]}/move", new { status_id = statuses["In Progress"] }).Expect(HttpStatusCode.OK);
        await api.Post($"/issues/{b["key"]}/move", new { status_id = statuses["In Progress"], after_id = a["id"]!.ToString() }).Expect(HttpStatusCode.OK);
        var board = await api.Get("/projects/MKT/board").Ok();
        Assert.Equal(["C"], Column(board, "To Do"));
        Assert.Equal(["A", "B"], Column(board, "In Progress"));
        var history = (JsonArray)await api.Get($"/issues/{a["key"]}/history").Ok();
        Assert.Equal("status", (string?)history[^1]!["field"]);
        Assert.Equal("In Progress", (string?)history[^1]!["new"]!["name"]);
        // Between two cards.
        await api.Post($"/issues/{c["key"]}/move", new { status_id = statuses["In Progress"], after_id = a["id"]!.ToString(), before_id = b["id"]!.ToString() }).Expect(HttpStatusCode.OK);
        Assert.Equal(["A", "C", "B"], Column(await api.Get("/projects/MKT/board").Ok(), "In Progress"));
    }

    [Fact]
    public async Task NeighboursMustBeInTheSameProject()
    {
        var api = await Setup();
        var mine = await New(api, "Mine");
        var other = await New(api, "Elsewhere", "OPS");
        var statuses = await Statuses(api);
        await api.Post($"/issues/{mine["key"]}/move", new { status_id = statuses["Done"], after_id = other["id"]!.ToString() }).Expect(HttpStatusCode.UnprocessableEntity);
        await api.Post($"/issues/{mine["key"]}/move", new { status_id = statuses["Done"], before_id = other["id"]!.ToString() }).Expect(HttpStatusCode.UnprocessableEntity);
        var opsStatus = (await Statuses(api, "OPS"))["To Do"];
        await api.Post($"/issues/{mine["key"]}/move", new { status_id = opsStatus }).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task DoneCardsLeaveTheBoardAfterTheWindow()
    {
        var api = await Setup();
        var old = await New(api, "Old");
        var fresh = await New(api, "Fresh");
        var done = (await Statuses(api))["Done"];
        await api.Post($"/issues/{old["key"]}/move", new { status_id = done }).Expect(HttpStatusCode.OK);
        await api.Post($"/issues/{fresh["key"]}/move", new { status_id = done }).Expect(HttpStatusCode.OK);
        await using (var db = Env.Db())
        {
            var oldId = Guid.Parse((string)old["id"]!);
            var when = DateTime.UtcNow.AddDays(-15);
            await db.Issues.Where(i => i.Id == oldId).ExecuteUpdateAsync(s => s.SetProperty(i => i.ResolvedAt, when));
        }
        Assert.Equal(["Fresh"], Column(await api.Get("/projects/MKT/board").Ok(), "Done"));
    }

    [Fact]
    public async Task StatusChangedOnTheItemPageMovesTheCardAndTheEtag()
    {
        // Reported: To Do -> In Progress -> Done from the item's page, card stayed in To Do.
        var api = await Setup();
        var statuses = await Statuses(api);
        var issue = await New(api, "Fix login");
        var etag = (await api.Get("/projects/MKT/board")).Headers.ETag!.ToString();
        foreach (var name in new[] { "In Progress", "Done" })
        {
            await api.Patch($"/issues/{issue["key"]}", new { status_id = statuses[name] }).Expect(HttpStatusCode.OK);
            var response = await api.Get("/projects/MKT/board", new Dictionary<string, string> { ["If-None-Match"] = etag });
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"board still cached after moving to {name}");
            var board = await response.Json();
            Assert.Equal(["Fix login"], Column(board, name));
            Assert.Empty(Column(board, "To Do"));
            etag = response.Headers.ETag!.ToString();
        }
    }

    [Fact]
    public async Task UnchangedBoardAnswers304()
    {
        var api = await Setup();
        await New(api, "A");
        var first = await api.Get("/projects/MKT/board");
        var etag = first.Headers.ETag!.ToString();
        var again = await api.Get("/projects/MKT/board", new Dictionary<string, string> { ["If-None-Match"] = etag });
        Assert.Equal(HttpStatusCode.NotModified, again.StatusCode);
        await New(api, "B");
        var changed = await api.Get("/projects/MKT/board", new Dictionary<string, string> { ["If-None-Match"] = etag });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    [Fact]
    public async Task ColumnLimitReportsTheTotal()
    {
        var api = await Setup();
        for (var i = 0; i < 5; i++) await New(api, $"Card {i}");
        var todo = (await api.Get("/projects/MKT/board?column_limit=2").Ok())["columns"]![0]!;
        Assert.Equal(2, ((JsonArray)todo["issue_ids"]!).Count);
        Assert.Equal(5, (int)todo["total"]!);
    }

    [Fact]
    public async Task ConcurrentMovesKeepATotalOrder()
    {
        var api = await Setup();
        var cards = new List<JsonNode>();
        for (var i = 0; i < 8; i++) cards.Add(await New(api, $"Card {i}"));
        var statuses = await Statuses(api);
        var clients = new List<Api>();
        for (var i = 0; i < 4; i++) clients.Add(await Env.SignInDirect(Client(), _member));
        var codes = await Task.WhenAll(Enumerable.Range(0, 7).Select(async index =>
        {
            var response = await clients[index % 4].Post($"/issues/{cards[index + 1]["key"]}/move",
                new { status_id = statuses["In Progress"], after_id = cards[0]["id"]!.ToString() });
            return response.StatusCode;
        }));
        Assert.All(codes, code => Assert.Contains(code, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        await using var db = Env.Db();
        var ranks = await db.Issues.Where(i => db.Projects.Any(p => p.Id == i.ProjectId && p.Key == "MKT")).Select(i => i.Rank).ToListAsync();
        Assert.Equal(8, ranks.Count);
        Assert.Equal(8, ranks.Distinct().Count());
    }
}
