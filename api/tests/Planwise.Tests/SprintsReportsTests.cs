// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Sprints, the project dashboard, CSV export and adoption (test_sprints_reports.py, Phase 6).</summary>
public class SprintsReportsTests(TestEnv env) : ApiTest(env)
{
    private User _leadUser = null!;
    private Api _lead = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _leadUser = await MakeUser("lead@example.com", "Lena");
        await MakeProject("MKT", new Dictionary<User, string> { [_leadUser] = "admin" });
        _lead = await Env.SignInDirect(Client(), _leadUser);
        await _lead.Patch("/projects/MKT", new { sprints_enabled = true, story_points_enabled = true }).Ok();
    }

    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    private async Task<JsonNode> NewIssue(string title, object? fields = null)
    {
        var body = fields is null ? new JsonObject() : (JsonObject)Core.Json.ToNode(fields)!;
        body["title"] = title;
        return await _lead.Post("/projects/MKT/issues", body).Ok(HttpStatusCode.Created);
    }

    [Fact]
    public async Task SprintLifecycleAndCarryOver()
    {
        var first = await _lead.Post("/projects/MKT/sprints", new { name = "Sprint 1", start_date = "2026-12-01", end_date = "2026-12-14" }).Ok(HttpStatusCode.Created);
        var second = await _lead.Post("/projects/MKT/sprints", new { name = "Sprint 2" }).Ok(HttpStatusCode.Created);
        Assert.Equal("planned", (string?)first["state"]);
        await _lead.Post("/projects/MKT/sprints", new { name = "Bad", start_date = "2026-12-10", end_date = "2026-12-01" }).Expect(HttpStatusCode.UnprocessableEntity);
        var statuses = await _lead.Get("/projects/MKT/statuses").Ok();
        var doneStatus = (string)statuses.AsArray().First(s => (string?)s!["name"] == "Done")!["id"]!;
        var firstId = (string)first["id"]!;
        var secondId = (string)second["id"]!;
        var finished = await NewIssue("Finished", new { sprint_id = firstId, story_points = 3 });
        var unfinished = await NewIssue("Unfinished", new { sprint_id = firstId, story_points = 5 });
        await _lead.Patch($"/issues/{finished["key"]}", new { status_id = doneStatus }).Ok();

        Assert.Equal("active", (string?)(await _lead.Post($"/projects/MKT/sprints/{firstId}/start").Ok())["state"]);
        await _lead.Post($"/projects/MKT/sprints/{secondId}/start").Expect(HttpStatusCode.Conflict); // one active
        // (The board's sprint header is covered with the board's own tests.)
        await _lead.Patch("/projects/MKT", new { sprints_enabled = false }).Expect(HttpStatusCode.Conflict);
        await _lead.Delete($"/projects/MKT/sprints/{firstId}").Expect(HttpStatusCode.Conflict);

        var listed = (await _lead.Get("/projects/MKT/sprints").Ok()).AsArray().ToDictionary(s => (string)s!["name"]!);
        Assert.Equal(["Sprint 1", "Sprint 2"], listed.Keys); // active first, then planned
        Assert.Equal(2, (int)listed["Sprint 1"]!["issue_count"]!);
        Assert.Equal(1, (int)listed["Sprint 1"]!["done_count"]!);
        Assert.Equal(8, (int)listed["Sprint 1"]!["points"]!);

        var done = await _lead.Post($"/projects/MKT/sprints/{firstId}/complete", new { carry_to = secondId }).Ok();
        Assert.Equal("completed", (string?)done["state"]);
        Assert.Equal(1, (int)done["carried_over"]!);
        Assert.Equal(secondId, (string?)(await _lead.Get($"/issues/{unfinished["key"]}").Ok())["sprint_id"]);
        Assert.Equal(firstId, (string?)(await _lead.Get($"/issues/{finished["key"]}").Ok())["sprint_id"]);
        var history = (await _lead.Get($"/issues/{unfinished["key"]}/history").Ok()).AsArray();
        Assert.Equal("sprint_carried_over", (string?)history[^1]!["kind"]);
        Assert.Equal("Sprint 2", (string?)history[^1]!["new"]!["name"]);
        await _lead.Patch($"/projects/MKT/sprints/{firstId}", new { name = "x" }).Expect(HttpStatusCode.Conflict);
        // A completed sprint can't take new items.
        await _lead.Patch($"/issues/{unfinished["key"]}", new { sprint_id = firstId }).Expect(HttpStatusCode.UnprocessableEntity);
        await _lead.Delete($"/projects/MKT/sprints/{secondId}").Expect(HttpStatusCode.NoContent);
        Assert.Null((await _lead.Get($"/issues/{unfinished["key"]}").Ok())["sprint_id"]);
    }

    [Fact]
    public async Task CompletingToTheBacklogAndBadTargets()
    {
        var sprint = await _lead.Post("/projects/MKT/sprints", new { name = "Only" }).Ok(HttpStatusCode.Created);
        var id = (string)sprint["id"]!;
        var item = await NewIssue("Left over", new { sprint_id = id });
        await _lead.Post($"/projects/MKT/sprints/{id}/complete", new { }).Expect(HttpStatusCode.Conflict); // not active yet
        await _lead.Post($"/projects/MKT/sprints/{id}/start").Ok();
        var bad = await _lead.Post($"/projects/MKT/sprints/{id}/complete", new { carry_to = id }).Expect(HttpStatusCode.UnprocessableEntity);
        Assert.Contains("carry_to", await bad.Content.ReadAsStringAsync());
        var done = await _lead.Post($"/projects/MKT/sprints/{id}/complete", new { carry_to = (string?)null }).Ok();
        Assert.Equal(1, (int)done["carried_over"]!);
        Assert.Null((await _lead.Get($"/issues/{item["key"]}").Ok())["sprint_id"]);
        var history = (await _lead.Get($"/issues/{item["key"]}/history").Ok()).AsArray();
        Assert.Equal("the backlog", (string?)history[^1]!["new"]!["name"]);
    }

    [Fact]
    public async Task SprintsNeedTheSwitch()
    {
        var user = await MakeUser("ops-lead@example.com");
        await MakeProject("OPS", new Dictionary<User, string> { [user] = "admin" });
        await (await As(user)).Post("/projects/OPS/sprints", new { name = "S" }).Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DashboardCounts()
    {
        await NewIssue("Late", new { assignee_id = _leadUser.Id, due_date = "2020-01-01" });
        await NewIssue("Open");
        var stats = await _lead.Get("/projects/MKT/stats").Ok();
        Assert.Equal(2, (int)stats["by_status"]!.AsArray().First(s => (string?)s!["name"] == "To Do")!["count"]!);
        Assert.Equal(2, (int)stats["open"]!);
        Assert.Equal(2, (int)stats["created_last_7_days"]!);
        Assert.Equal(["Late"], stats["overdue"]!.AsArray().Select(i => (string)i!["title"]!));
        var names = stats["by_assignee"]!.AsArray()
            .Select(a => a!["user"] is { } u ? (string)u["display_name"]! : "Unassigned").Order().ToList();
        Assert.Equal(["Lena", "Unassigned"], names);
    }

    [Fact]
    public async Task CsvExportIsSafeAndAudited()
    {
        await NewIssue("=HYPERLINK(\"http://evil\")", new { description_md = "नमस्ते" });
        await NewIssue("Normal, with comma");
        var response = await _lead.Get("/projects/MKT/export.csv").Expect(HttpStatusCode.OK);
        Assert.StartsWith("attachment;", response.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
        Assert.StartsWith("﻿", text);
        var rows = ParseCsv(text.TrimStart('﻿'));
        Assert.Equal(["key", "project", "type", "title"], rows[0].Take(4));
        var titles = rows.Skip(1).Select(r => r[3]).ToHashSet();
        Assert.Contains("'=HYPERLINK(\"http://evil\")", titles);
        Assert.Contains("Normal, with comma", titles);
        Assert.Contains("नमस्ते", text);
        await using (var db = Env.Db())
            Assert.Contains("export.csv", await db.AuditEvents.Select(a => a.Action).ToListAsync());
        Assert.Equal("'-1", Reports.SafeCell("-1"));
        Assert.Equal("'@x", Reports.SafeCell("@x"));
        Assert.Equal("5", Reports.SafeCell("5"));
    }

    [Fact]
    public async Task FullExportAndAdoptionAreForGlobalAdmins()
    {
        await _lead.Get("/admin/export.csv").Expect(HttpStatusCode.Forbidden);
        var admin = await As(await MakeUser("admin@example.com", isAdmin: true));
        await NewIssue("Counted");
        await admin.Get("/admin/export.csv").Expect(HttpStatusCode.OK);
        var adoption = await admin.Get("/admin/adoption").Ok();
        var mkt = adoption["projects"]!.AsArray().First(p => (string?)p!["project"]!["key"] == "MKT")!;
        Assert.Equal(1, (int)mkt["members"]!);
        Assert.Equal(1, (int)mkt["active_last_7_days"]!);
        Assert.Equal(1.0, (double)mkt["active_share"]!);
        Assert.Equal(1, (int)mkt["weeks"]![0]!["created"]!);
    }

    [Fact]
    public async Task AdoptionCountsEachTeamAndWeekWithAFixedNumberOfQuestions()
    {
        var statements = new StatementLog();
        var admin = await Env.SignInDirect(Client(AppWith(services: statements.Install)), await MakeUser("admin@example.com", isAdmin: true));
        var quiet = await MakeUser("quiet@example.com", "Quiet"); // never signed in
        var left = await MakeUser("left@example.com", "Left");
        await MakeProject("OPS", new Dictionary<User, string> { [quiet] = "member", [left] = "member" });
        await MakeProject("OLD", new Dictionary<User, string> { [quiet] = "member" });
        var recent = await NewIssue("a");
        var older = Guid.Parse((string)(await NewIssue("b"))["id"]!);
        var closed = Guid.Parse((string)(await NewIssue("c"))["id"]!);
        var deleted = Guid.Parse((string)(await NewIssue("d"))["id"]!);
        await using (var db = Env.Db())
        {
            await db.Database.ExecuteSqlAsync($"UPDATE users SET is_active = false WHERE email = 'left@example.com'");
            await db.Database.ExecuteSqlAsync($"UPDATE projects SET is_archived = true WHERE key = 'OLD'");
            await db.Database.ExecuteSqlAsync($"UPDATE issues SET created_at = now() - interval '10 days' WHERE id = {older}");
            await db.Database.ExecuteSqlAsync(
                $"UPDATE issues SET created_at = now() - interval '24 days', resolved_at = now() - interval '15 days' WHERE id = {closed}");
            await db.Database.ExecuteSqlAsync($"UPDATE issues SET deleted_at = now() WHERE id = {deleted}");
        }

        statements.Clear();
        var report = await admin.Get("/admin/adoption").Ok();
        var asked = statements.Statements.Count;
        var teams = report["projects"]!.AsArray().ToDictionary(p => (string)p!["project"]!["key"]!, p => p!);
        Assert.Equal(["MKT", "OPS"], teams.Keys.Order());
        var (mkt, ops) = (teams["MKT"], teams["OPS"]);
        Assert.Equal((1, 1, 1.0), ((int)mkt["members"]!, (int)mkt["active_last_7_days"]!, (double)mkt["active_share"]!));
        Assert.Equal([(1, 0), (1, 0), (0, 1), (1, 0)], mkt["weeks"]!.AsArray().Select(w => ((int)w!["created"]!, (int)w["closed"]!)));
        Assert.Equal((1, 0, 0.0), ((int)ops["members"]!, (int)ops["active_last_7_days"]!, (double)ops["active_share"]!));
        Assert.Equal(Enumerable.Repeat((0, 0), 4), ops["weeks"]!.AsArray().Select(w => ((int)w!["created"]!, (int)w["closed"]!)));
        // Each week ends seven days before the one listed before it, the first one today.
        var endings = mkt["weeks"]!.AsArray().Select(w => DateOnly.Parse((string)w!["week_ending"]!)).ToList();
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), endings[0]);
        Assert.Equal(Enumerable.Range(0, 4).Select(back => endings[0].AddDays(-7 * back)), endings);
        // The same few questions however many teams there are (it was ten for each team).
        Assert.InRange(asked, 5, 12);
        Assert.StartsWith("MKT-", (string)recent["key"]!);

        // Ten more teams: not one more question.
        for (var n = 0; n < 10; n++) await MakeProject($"T{n}", new Dictionary<User, string> { [quiet] = "member" });
        statements.Clear();
        Assert.Equal(12, (await admin.Get("/admin/adoption").Ok())["projects"]!.AsArray().Count);
        Assert.Equal(asked, statements.Statements.Count);
    }

    /// <summary>A small RFC 4180 reader (Python's csv.reader for the test).</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = []; }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }
}
