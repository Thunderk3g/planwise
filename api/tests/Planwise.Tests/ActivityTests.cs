// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>F-02: the activity log, for global admins only, with CSV and Excel downloads (tests/test_activity.py).</summary>
public class ActivityTests(TestEnv env) : ApiTest(env)
{
    private static string Entry(byte[] zip, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task ActivityLogListsActionsNewestFirstWithFilters()
    {
        var admin = await MakeUser("admin@example.com", "Sita Admin", isAdmin: true);
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin" });
        await MakeProject("OPS", new Dictionary<User, string> { [lead] = "admin" });
        var boss = await SignedIn(admin);
        var asha = await SignedIn(lead);

        var item = await asha.Post("/projects/MKT/issues", new { title = "Print flyers" }).Ok(HttpStatusCode.Created);
        var key = (string)item["key"]!;
        var statuses = ((JsonArray)await asha.Get("/projects/MKT/statuses").Ok())
            .ToDictionary(s => (string)s!["name"]!, s => (string)s!["id"]!);
        await asha.Post($"/issues/{key}/move", new { status_id = statuses["In Progress"] }).Expect(HttpStatusCode.OK);
        var log = await asha.Post($"/issues/{key}/time-logs", new { hours = 1.5 }).Ok(HttpStatusCode.Created);
        await asha.Post($"/projects/MKT/time-logs/{(string)log["id"]!}/reject").Expect(HttpStatusCode.OK);
        await asha.Post("/projects/OPS/issues", new { title = "Check the van" }).Expect(HttpStatusCode.Created);

        // Only global admins see it.
        await asha.Get("/admin/activity").Expect(HttpStatusCode.Forbidden);
        await asha.Get("/admin/activity.csv").Expect(HttpStatusCode.Forbidden);

        var page = await boss.Get("/admin/activity").Ok();
        Assert.False((bool)page["more"]!);
        Assert.Equal(500, (int)page["limit"]!);
        var entries = (JsonArray)page["entries"]!;
        var whats = entries.Select(e => (string)e!["what"]!).ToList();
        Assert.Equal("Created the item", whats[0]); // newest first: the OPS task
        Assert.Equal("OPS", (string?)entries[0]!["project"]!["key"]);
        Assert.Equal("OPS-1", (string?)entries[0]!["item"]!["key"]);
        Assert.Equal("Asha Lead", (string?)entries[0]!["actor"]!["display_name"]);
        Assert.Contains("Moved from To Do to In Progress", whats);
        Assert.Contains(whats, w => w.StartsWith("Logged 1.5 h for ", StringComparison.Ordinal));
        Assert.Contains(whats, w => w.StartsWith("Rejected 1.5 h logged by Asha Lead for ", StringComparison.Ordinal));
        var times = entries.Select(e => (string)e!["at"]!).ToList();
        Assert.Equal(times.OrderByDescending(t => t, StringComparer.Ordinal).ToList(), times);

        var mkt = (JsonArray)(await boss.Get("/admin/activity?project=mkt").Ok())["entries"]!;
        Assert.NotEmpty(mkt);
        Assert.All(mkt, e => Assert.Equal("MKT", (string?)e!["project"]!["key"]));
        Assert.Superset(new HashSet<string> { "Task", "Status", "Time" }, mkt.Select(e => (string)e!["area"]!).ToHashSet());

        var mine = (JsonArray)(await boss.Get($"/admin/activity?user={admin.Id}").Ok())["entries"]!;
        Assert.All(mine, e => Assert.Equal(admin.Id.ToString(), (string?)e!["actor"]!["id"]));
        Assert.DoesNotContain(mine, e => (string)e!["area"]! == "Task");

        var later = DateOnly.FromDateTime(DateTime.Today).AddDays(2).ToString("yyyy-MM-dd");
        Assert.Empty((JsonArray)(await boss.Get($"/admin/activity?start={later}").Ok())["entries"]!);
        await boss.Get($"/admin/activity?start={later}&end=2020-01-01").Expect(HttpStatusCode.UnprocessableEntity);
        var missing = await boss.Get("/admin/activity?project=NOPE").Expect(HttpStatusCode.NotFound);
        Assert.Equal("There is no project with that key.", (string?)(await missing.Json())["error"]!["message"]);
        await boss.Get("/admin/activity.pdf").Expect(HttpStatusCode.UnprocessableEntity);

        // Downloads match the page and are written to the audit trail.
        var download = await boss.Get("/admin/activity.csv?project=MKT").Expect(HttpStatusCode.OK);
        Assert.Contains("attachment", download.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal("text/csv; charset=utf-8", download.Content.Headers.ContentType!.ToString());
        var csv = await download.Content.ReadAsStringAsync();
        var rows = csv.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("When,Who,Project,Item,Area,What happened", rows[0]);
        Assert.Equal(mkt.Count, rows.Length - 1);
        Assert.True(rows.Count(r => r.Contains($",{key} Print flyers,")) >= 3);

        var excel = await boss.Get("/admin/activity.xlsx").Expect(HttpStatusCode.OK);
        Assert.StartsWith("application/vnd.openxmlformats", excel.Content.Headers.ContentType!.ToString());
        var sheet = Entry(await excel.Content.ReadAsByteArrayAsync(), "xl/worksheets/sheet1.xml");
        Assert.Contains("What happened", sheet);
        Assert.Contains("Print flyers", sheet);

        var newest = (string)(await boss.Get("/admin/activity").Ok())["entries"]![0]!["what"]!;
        Assert.StartsWith("Activity xlsx (rows: ", newest);
    }

    [Fact]
    public void ExcelCellsStayTextAndValidXml()
    {
        var data = Xlsx.Workbook("Log: one/two", ["A", "B"], [["=SUM(1)", 2], ["a & <b>\x01", null]]);
        var sheet = Entry(data, "xl/worksheets/sheet1.xml");
        var book = Entry(data, "xl/workbook.xml");
        Assert.Contains("<c r=\"A2\" s=\"0\" t=\"inlineStr\"><is><t xml:space=\"preserve\">=SUM(1)</t>", sheet);
        Assert.Contains("<c r=\"B2\" s=\"0\"><v>2</v></c>", sheet);
        Assert.Contains("a &amp; &lt;b&gt;</t>", sheet);
        Assert.Contains("name=\"Log  one two\"", book);
    }

    [Fact]
    public void HistoryAndAuditEntriesReadLikeThePythonRelease()
    {
        static JsonNode? J(string json) => JsonNode.Parse(json);
        Assert.Equal(("Task", "Changed the priority from Medium to Highest"), Activity.DescribeEvent("field_changed", "priority", J("3"), J("1")));
        Assert.Equal(("Task", "Changed the assignee from none to Asha"), Activity.DescribeEvent("field_changed", "assignee", null, J("{\"id\":\"x\",\"display_name\":\"Asha\"}")));
        Assert.Equal(("Task", "Changed the labels from none to bug, urgent"), Activity.DescribeEvent("field_changed", "labels", J("[]"), J("[\"bug\",\"urgent\"]")));
        Assert.Equal(("Task", "Changed the repeat from every week to every 2 months"), Activity.DescribeEvent("field_changed", "repeat", J("{\"unit\":\"week\",\"interval\":1}"), J("{\"unit\":\"month\",\"interval\":2}")));
        Assert.Equal(("Task", "Changed the repeat from none to repeat of MKT-3"), Activity.DescribeEvent("field_changed", "repeat", null, J("{\"repeats\":\"MKT-3\"}")));
        Assert.Equal(("Task", "Changed the estimate (hours) from 2.5 to 4.0"), Activity.DescribeEvent("field_changed", "estimate_hours", J("2.5"), J("4")));
        Assert.Equal(("Task", "Changed the story points from none to 3"), Activity.DescribeEvent("field_changed", "story_points", null, J("3")));
        Assert.Equal(("Task", "Renamed from “Old” to “New”"), Activity.DescribeEvent("field_changed", "title", J("\"Old\""), J("\"New\"")));
        Assert.Equal(("Task", "Made it wait for MKT-2 Book the hall"), Activity.DescribeEvent("field_changed", "dependency", null, J("{\"key\":\"MKT-2\",\"title\":\"Book the hall\"}")));
        Assert.Equal(("Task", "Removed the wait for MKT-2"), Activity.DescribeEvent("field_changed", "dependency", J("{\"key\":\"MKT-2\"}"), null));
        Assert.Equal(("Task", "Changed colour from red to True"), Activity.DescribeEvent("field_changed", "colour", J("\"red\""), J("true")));
        Assert.Equal(("File", "Attached plan.pdf"), Activity.DescribeEvent("attachment_added", null, null, J("{\"filename\":\"plan.pdf\"}")));
        Assert.Equal(("File", "Removed the file"), Activity.DescribeEvent("attachment_removed", null, null, null));
        Assert.Equal(("Comment", "Deleted a comment"), Activity.DescribeEvent("comment_deleted", null, null, null));
        Assert.Equal(("Task", "Carried over to Sprint 4"), Activity.DescribeEvent("sprint_carried_over", null, null, J("{\"name\":\"Sprint 4\"}")));
        Assert.Equal(("Task", "Ticket escalated"), Activity.DescribeEvent("ticket_Escalated", null, null, null));

        Assert.Equal("User role changed (role: admin; projects: MKT, OPS; count: 0)",
            Activity.DescribeAudit("user.role_changed", (JsonObject)J("{\"role\":\"admin\",\"projects\":[\"MKT\",\"OPS\"],\"count\":0,\"note\":\"\",\"gone\":null}")!));
        Assert.Equal("Login", Activity.DescribeAudit("login", []));
    }
}
