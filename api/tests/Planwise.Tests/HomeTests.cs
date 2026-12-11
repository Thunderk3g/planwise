// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The home dashboard (test_planning.py).</summary>
public class HomeTests(TestEnv env) : PlanningTestBase(env)
{
    [Fact]
    public async Task HomeShowsTheNewestChangesAcrossProjects()
    {
        // The newest twelve, whichever project they are in; never a deleted item's, never
        // another team's.
        var lead = await As(Lead);
        await MakeProject("DEV", new Dictionary<User, string> { [Lead] = "member" });
        await (await As(Outsider)).Post("/projects/OPS/issues", new { title = "Another team's" }).Expect(HttpStatusCode.Created);
        var old = new List<JsonNode>();
        for (var n = 0; n < 8; n++) old.Add(await Task(lead, new { title = $"Old {n}" }));
        var gone = await Task(lead, new { title = "Thrown away" });
        await lead.Delete($"/issues/{gone["key"]}").Expect(HttpStatusCode.OK);
        var created = new List<JsonNode>();
        for (var n = 0; n < 7; n++)
            created.Add(await lead.Post("/projects/DEV/issues", new { title = $"New {n}" }).Ok(HttpStatusCode.Created));

        var recent = (await lead.Get("/home").Ok())["recent"]!.AsArray();
        Assert.Equal(
            created.AsEnumerable().Reverse().Select(i => (string)i["key"]!).Concat(old.Skip(3).Reverse().Select(i => (string)i["key"]!)),
            recent.Select(r => (string)r!["issue"]!["key"]!));
        Assert.Equal("Asha Lead", (string?)recent[0]!["actor"]);
        Assert.Equal("created", (string?)recent[0]!["kind"]);
        Assert.Equal("New 6", (string?)recent[0]!["issue"]!["title"]);
        var times = recent.Select(r => (string)r!["created_at"]!).ToList();
        Assert.Equal(times.OrderByDescending(t => t, StringComparer.Ordinal), times);
    }

    [Fact]
    public async Task HomeAndDocuments()
    {
        var lead = await As(Lead);
        var item = await Task(lead, new { title = "Overdue thing", assignee_id = Lead.Id, due_date = Iso(Today.AddDays(-2)) });
        await lead.Post($"/issues/{item["key"]}/time-logs", new { hours = 3, log_date = Iso(Today) }).Expect(HttpStatusCode.Created);
        await lead.Post("/projects/MKT/phases", new { name = "Launch", end_date = Iso(Today.AddDays(3)) }).Expect(HttpStatusCode.Created);
        var home = await lead.Get("/home").Ok();
        Assert.Equal(Iso(Today), (string?)home["today"]);
        Assert.Equal(1, (int)home["counts"]!["open"]!);
        Assert.Equal(1, (int)home["counts"]!["overdue"]!);
        Assert.Equal(0, (int)home["counts"]!["due_this_week"]!);
        Assert.Equal(1, (int)home["counts"]!["pending_approvals"]!);
        Assert.Equal((string?)item["key"], (string?)home["my_tasks"]![0]!["key"]);
        Assert.Equal(3, (double)home["week"]!["total"]!);
        Assert.Equal(["MKT"], ((JsonArray)home["projects"]!).Select(p => (string)p!["key"]!).ToList());
        Assert.Equal((string?)item["key"], (string?)home["recent"]![0]!["issue"]!["key"]);
        Assert.Equal("Launch", (string?)home["upcoming_phases"]![0]!["name"]);
        Assert.Equal("MKT", (string?)home["upcoming_phases"]![0]!["project"]!["key"]);
        // Charts: eight weeks of flow and hours, and each project's work by status group.
        var weekly = (JsonArray)home["trends"]!["weekly"]!;
        Assert.Equal(8, weekly.Count);
        Assert.True(string.CompareOrdinal((string)weekly[^1]!["week"]!, Iso(Today)) <= 0);
        Assert.True((int)weekly[^1]!["created"]! >= 1);
        Assert.Equal(3, (double)weekly[^1]!["hours"]!);
        Assert.Equal(3, weekly.Sum(w => (double)w!["hours"]!));
        var mkt = ((JsonArray)home["trends"]!["by_project"]!).Single(p => (string?)p!["key"] == "MKT")!;
        Assert.Equal(1, (int)mkt["overdue"]!);
        Assert.Equal(3, (double)mkt["hours_30_days"]!);
        Assert.True((int)mkt["todo"]! + (int)mkt["in_progress"]! >= 1);
        var stats = await lead.Get("/projects/MKT/stats").Ok();
        Assert.Equal(8, ((JsonArray)stats["weekly"]!).Count);
        Assert.Equal(3, (double)stats["weekly"]![7]!["hours"]!);
        Assert.Empty((JsonArray)(await lead.Get("/projects/MKT/documents").Ok()));
    }

    [Fact]
    public async Task PeopleSeeNothingFromProjectsTheyAreNotIn()
    {
        const string marker = "CANARY-7391";
        var lead = await As(Lead);
        var item = await Task(lead, new { title = $"{marker} task", assignee_id = Lead.Id, due_date = Iso(Today) });
        await lead.Post($"/issues/{item["key"]}/time-logs", new { hours = 2, note = marker }).Expect(HttpStatusCode.Created);
        await lead.Post("/projects/MKT/phases", new { name = marker, end_date = Iso(Today) }).Expect(HttpStatusCode.Created);
        var outsider = await As(Outsider);
        foreach (var path in new[] { "/home", $"/timesheet?week={Iso(Today)}", "/approvals", "/approvals?state=approved", "/projects" })
        {
            var response = await outsider.Get(path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {text}");
            Assert.DoesNotContain(marker, text);
        }
        Assert.Equal("not_found", await (await outsider.Get("/projects/MKT/outline")).ErrorCode());
        Assert.Contains(marker, await (await lead.Get("/home")).Content.ReadAsStringAsync());
    }
}
