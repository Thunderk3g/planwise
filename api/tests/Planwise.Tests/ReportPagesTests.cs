// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The Reports area: project status, all projects and time by person (test_report_pages.py).</summary>
public class ReportPagesTests(TestEnv env) : ApiTest(env)
{
    private DateOnly _today;
    private User _memberUser = null!;
    private Api _admin = null!; // global admin
    private Api _lead = null!; // admin of MKT, member of WEB
    private Api _member = null!; // member of MKT, admin of WEB
    private Api _viewer = null!; // viewer of MKT, administers nothing
    private Api _outsider = null!; // admin of OPS only

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<JsonNode> NewTask(Api api, string key, string title, object? fields = null)
    {
        var body = fields is null ? new JsonObject() : (JsonObject)Core.Json.ToNode(fields)!;
        body["title"] = title;
        return await api.Post($"/projects/{key}/issues", body).Ok(HttpStatusCode.Created);
    }

    private static async Task<string> Log(Api api, JsonNode issue, double hours, DateOnly day, bool? isBillable = null)
    {
        var body = new JsonObject { ["hours"] = hours, ["log_date"] = Iso(day) };
        if (isBillable is { } billable) body["is_billable"] = billable;
        return (string)(await api.Post($"/issues/{issue["key"]}/time-logs", body).Ok(HttpStatusCode.Created))["id"]!;
    }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _today = Env.Settings.Today();
        var admin = await MakeUser("admin@example.com", "Sita Admin", isAdmin: true);
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        _memberUser = await MakeUser("member@example.com", "Bikash Member");
        var viewer = await MakeUser("viewer@example.com", "Vera Viewer");
        var outsider = await MakeUser("outsider@example.com", "Oscar Outsider");
        var mkt = await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin", [_memberUser] = "member", [viewer] = "viewer" }, "Marketing");
        await MakeProject("WEB", new Dictionary<User, string> { [_memberUser] = "admin", [lead] = "member" }, "Website");
        await MakeProject("OPS", new Dictionary<User, string> { [outsider] = "admin" }, "Hidden operations");
        var done = (await Factories.Statuses(Env, mkt))["Done"].Id.ToString();
        _admin = await Env.SignInDirect(Client(), admin);
        _lead = await Env.SignInDirect(Client(), lead);
        _member = await Env.SignInDirect(Client(), _memberUser);
        _viewer = await Env.SignInDirect(Client(), viewer);
        _outsider = await Env.SignInDirect(Client(), outsider);

        // MKT: one phase with one list, and two tasks outside any phase.
        var phase = await _lead.Post("/projects/MKT/phases", new { name = "Plan" }).Ok(HttpStatusCode.Created);
        var research = (string)(await _lead.Post("/projects/MKT/task-lists", new { name = "Research", phase_id = (string)phase["id"]! }).Ok(HttpStatusCode.Created))["id"]!;
        var brief = await NewTask(_lead, "MKT", "Write the brief", new { task_list_id = research, estimate_hours = 10 });
        var outline = await NewTask(_lead, "MKT", "Outline", new { parent_task_id = (string)brief["id"]!, estimate_hours = 3 });
        var draft = await NewTask(_lead, "MKT", "Draft", new { parent_task_id = (string)brief["id"]!, estimate_hours = 5 });
        var interview = await NewTask(_lead, "MKT", "Interview", new { task_list_id = research, estimate_hours = 4 });
        var loose = await NewTask(_lead, "MKT", "Loose task");
        await NewTask(_lead, "MKT", "=SUM(1) is broken", new
        {
            type = "bug", priority = 1, due_date = Iso(_today.AddDays(-3)), assignee_id = _memberUser.Id,
        });
        await _lead.Patch($"/issues/{outline["key"]}", new { status_id = done }).Ok();

        // Hours in MKT: approved, pending and rejected inside the last 30 days, one log long before.
        var approved = await Log(_member, interview, 2, _today);
        await Log(_member, draft, 1.5, _today.AddDays(-1), isBillable: false);
        var rejected = await Log(_lead, loose, 3, _today.AddDays(-2));
        await Log(_member, interview, 4, _today.AddDays(-60));
        await _lead.Post($"/projects/MKT/time-logs/{approved}/approve").Ok();
        await _lead.Post($"/projects/MKT/time-logs/{rejected}/reject").Ok();

        // WEB: the lead logs an hour as an ordinary member. OPS: nobody else may see it.
        await Log(_lead, await NewTask(_member, "WEB", "Home page"), 1, _today);
        await Log(_outsider, await NewTask(_outsider, "OPS", "Hidden task"), 5, _today);
    }

    private static Dictionary<string, JsonNode?> Figures(JsonNode report) =>
        report["summary"]!.AsArray().ToDictionary(f => (string)f!["label"]!, f => f!["value"]);

    private static double Figure(JsonNode report, string label) => Figures(report)[label]!.GetValue<double>();

    private static JsonNode Table(JsonNode report, string id) =>
        report["tables"]!.AsArray().First(t => (string?)t!["id"] == id)!;

    private static List<JsonNode> Rows(JsonNode report, string id) => Table(report, id)["rows"]!.AsArray().Select(r => r!).ToList();

    private static double Number(JsonNode? value) => value!.GetValue<double>();

    /// <summary>The rows of a CSV download, read the way a spreadsheet reads them.</summary>
    private static async Task<List<List<string>>> CsvRows(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.StartsWith("attachment;", response.Content.Headers.GetValues("Content-Disposition").Single());
        var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
        Assert.StartsWith(Reports.Bom, text);
        return ParseCsv(text[Reports.Bom.Length..]);
    }

    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"')
            {
                quoted = true;
                any = true;
            }
            else if (c == ',')
            {
                row.Add(cell.ToString());
                cell.Clear();
                any = true;
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                if (any || cell.Length > 0) row.Add(cell.ToString());
                rows.Add(row);
                row = [];
                cell.Clear();
                any = false;
                i++;
            }
            else cell.Append(c);
        }
        Assert.True(cell.Length == 0 && row.Count == 0, "the file ends with a line ending");
        return rows;
    }

    private static bool Has(List<List<string>> rows, params string[] wanted) => rows.Any(row => row.SequenceEqual(wanted));

    [Fact]
    public async Task ProjectStatusReport()
    {
        var report = await _lead.Get("/projects/MKT/reports/status").Ok();
        Assert.Equal("Project status: Marketing", (string?)report["title"]);
        Assert.Equal("Asha Lead", (string?)report["generated_by"]);
        Assert.Equal("Asia/Kathmandu", (string?)report["timezone"]);
        // With no dates chosen: the last 30 days, up to today.
        Assert.Equal($$"""{"start_date":"{{Iso(_today.AddDays(-29))}}","end_date":"{{Iso(_today)}}"}""", report["period"]!.ToJsonString());
        Assert.Equal(20, Figure(report, "Complete")); // 1 of 5 tasks: a parent is counted through its sub-tasks
        Assert.Equal(1, Figure(report, "Overdue tasks"));
        Assert.Equal(1, Figure(report, "Open bugs"));
        Assert.Equal(12, Figure(report, "Estimated hours")); // the parent's own 10 h is covered by its sub-tasks
        // Rejected time (the lead's 3 h) is not counted as logged (B-02).
        Assert.Equal(7.5, Figure(report, "Hours logged to date"));
        Assert.Equal(3.5, Figure(report, "Hours logged")); // the log 60 days ago is outside the period
        Assert.Equal(6, Figure(report, "Tasks created"));
        Assert.Equal(1, Figure(report, "Tasks finished"));
        Assert.Equal(1, Figure(report, "Bugs opened"));
        Assert.Equal(0, Figure(report, "Bugs fixed"));
        // Position figures are marked apart from what happened in the period.
        var basis = report["summary"]!.AsArray().ToDictionary(f => (string)f!["label"]!, f => (string?)f!["basis"]);
        Assert.Equal("position", basis["Complete"]);
        Assert.Equal("activity", basis["Hours logged"]);
        // The detail lines say what is behind a figure.
        var detail = report["summary"]!.AsArray().ToDictionary(f => (string)f!["label"]!, f => (string?)f!["detail"]);
        Assert.Equal("1 of 5 tasks done", detail["Complete"]);
        Assert.Equal("1 high priority", detail["Open bugs"]);
        Assert.Equal("2 tasks with no estimate", detail["Estimated hours"]);
        Assert.Equal("2 h approved, 1.5 h pending", detail["Hours logged"]);

        var phases = Table(report, "phases");
        var rows = phases["rows"]!.AsArray().ToDictionary(r => (string)r!["phase"]!, r => r!);
        Assert.Equal(1, (int)rows["Plan"]["done"]!);
        Assert.Equal(3, (int)rows["Plan"]["tasks"]!);
        Assert.Equal(33, (int)rows["Plan"]["percent"]!);
        Assert.Equal(12, Number(rows["Plan"]["estimated"]));
        Assert.Equal(7.5, Number(rows["Plan"]["logged"]));
        var outside = rows["Outside any phase"];
        Assert.Equal(2, (int)outside["tasks"]!);
        Assert.Equal(0, Number(outside["logged"])); // its 3 h were rejected
        // The phase rows add up to the whole project.
        Assert.Equal(5, (int)phases["total"]!["tasks"]!);
        Assert.Equal(7.5, Number(phases["total"]!["logged"]));

        var overdue = Rows(report, "overdue");
        var late = Assert.Single(overdue);
        Assert.Equal("MKT-6", (string?)late["key"]);
        Assert.Equal("Bikash Member", (string?)late["assignee"]);
        Assert.Equal(3, (int)late["days_late"]!);

        var hours = Table(report, "hours");
        var byPerson = hours["rows"]!.AsArray().ToDictionary(r => (string)r!["person"]!, r => r!);
        Assert.Equal(
            """{"person":"Bikash Member","logged":3.5,"approved":2.0,"pending":1.5,"rejected":0.0,"billable":2.0,"billable_approved":2.0}""",
            byPerson["Bikash Member"].ToJsonString());
        Assert.Equal(3.0, Number(byPerson["Asha Lead"]["rejected"]));
        var total = hours["total"]!;
        Assert.Equal(3.5, Number(total["logged"]));
        Assert.Equal(3.5, Number(total["approved"]) + Number(total["pending"]));
        Assert.Equal(3.0, Number(total["rejected"])); // listed on its own, not part of "logged"
        Assert.Equal(2.0, Number(total["billable"]));
        Assert.Equal(2.0, Number(total["billable_approved"]));
    }

    [Fact]
    public async Task TheReportHasTheSameShapeAsThePythonOne()
    {
        var report = (JsonObject)await _lead.Get("/projects/MKT/reports/status").Ok();
        Assert.Equal(
            ["report", "title", "project", "scope", "can_export", "summary", "tables", "definitions", "generated_at", "generated_by", "timezone", "period"],
            report.Select(p => p.Key));
        Assert.Equal("""{"key":"MKT","name":"Marketing"}""", report["project"]!.ToJsonString());
        Assert.Equal("MKT \u00b7 Marketing", (string?)report["scope"]);
        Assert.True((bool)report["can_export"]!);
        Assert.Equal(["label", "value", "kind", "basis", "detail"], ((JsonObject)report["summary"]![0]!).Select(p => p.Key));
        Assert.Equal(["phases", "overdue", "hours"], report["tables"]!.AsArray().Select(t => (string?)t!["id"]));
        var phases = (JsonObject)Table(report, "phases");
        Assert.Equal(["id", "title", "basis", "columns", "rows", "total", "note", "empty"], phases.Select(p => p.Key));
        Assert.Equal("""{"key":"start_date","label":"Start","kind":"date"}""", phases["columns"]![2]!.ToJsonString());
        Assert.Equal(
            ["phase", "owner", "start_date", "end_date", "done", "tasks", "percent", "estimated", "logged"],
            ((JsonObject)phases["rows"]![0]!).Select(p => p.Key));
        Assert.Null(phases["rows"]![0]!["start_date"]);
        Assert.Equal(8, report["definitions"]!.AsArray().Count);

        var time = (JsonObject)await _lead.Get("/reports/time").Ok();
        Assert.Equal(
            ["report", "title", "project", "scope", "can_export", "summary", "tables", "definitions", "generated_at", "generated_by", "timezone", "period"],
            time.Select(p => p.Key));
        Assert.Null(time["project"]);
        Assert.Equal(["people", "detail", "entries"], time["tables"]!.AsArray().Select(t => (string?)t!["id"]));
        var entry = (JsonObject)Rows(time, "entries")[0];
        Assert.Equal(
            ["log_date", "work_time", "person", "project", "key", "task", "hours", "billable", "approval", "note", "logged_at"],
            entry.Select(p => p.Key));
        // "11 Dec 2026, 14:05" in the Planwise time zone.
        var entered = DateTime.ParseExact((string)entry["logged_at"]!, "d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        Assert.InRange(entered, Env.Settings.ToLocal(DateTime.UtcNow).AddMinutes(-10), Env.Settings.ToLocal(DateTime.UtcNow).AddMinutes(1));

        var all = (JsonObject)await _lead.Get("/reports/projects").Ok();
        Assert.Equal(
            ["report", "title", "scope", "can_export", "summary", "tables", "definitions", "generated_at", "generated_by", "timezone", "period"],
            all.Select(p => p.Key));
    }

    [Fact]
    public async Task ThePeriodChangesActivityButNotPosition()
    {
        var start = _today.AddDays(-70);
        var wide = await _lead.Get($"/projects/MKT/reports/status?start_date={Iso(start)}").Ok();
        Assert.Equal(7.5, Figure(wide, "Hours logged"));
        var past = await _lead.Get($"/projects/MKT/reports/status?start_date={Iso(start)}&end_date={Iso(start.AddDays(20))}").Ok();
        Assert.Equal(4.0, Figure(past, "Hours logged"));
        Assert.Equal(0, Figure(past, "Tasks created"));
        Assert.Equal(20, Figure(past, "Complete")); // completion is always as of now
        Assert.Equal("Bikash Member", (string?)Rows(past, "hours")[0]["person"]);

        var backwards = await _lead.Get($"/projects/MKT/reports/status?start_date={Iso(_today)}&end_date={Iso(start)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, backwards.StatusCode);
        var problem = (await backwards.Json())["error"]!;
        Assert.Equal("end_date", (string?)problem["details"]!["fields"]![0]!["field"]);
        Assert.Equal("The end date must be on or after the start date.", (string?)problem["message"]);
        var tooLong = await _lead.Get("/reports/time?start_date=2020-01-01&end_date=2026-12-01");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal("start_date", (string?)(await tooLong.Json())["error"]!["details"]!["fields"]![0]!["field"]);
        // A year and a day (366 days) is the longest period.
        await _lead.Get("/reports/projects?start_date=2025-01-01&end_date=2026-01-02").Expect(HttpStatusCode.UnprocessableEntity);
        await _lead.Get("/reports/projects?start_date=2025-01-01&end_date=2026-01-01").Expect(HttpStatusCode.OK);
        await _lead.Get("/reports/time?start_date=yesterday").Expect(HttpStatusCode.UnprocessableEntity);
        await _lead.Get("/reports/time?person=someone").Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task ThePeriodIsCutAtMidnightInThePlanwiseTimeZone()
    {
        // 18:00 UTC is 23:45 in Kathmandu the same day; 18:30 UTC is 00:15 the next day.
        var day = _today.AddDays(-10);
        var late = await NewTask(_lead, "MKT", "Just before midnight");
        var early = await NewTask(_lead, "MKT", "Just after midnight");
        await using (var db = Env.Db())
        {
            var at = day.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc);
            var lateId = Guid.Parse((string)late["id"]!);
            var earlyId = Guid.Parse((string)early["id"]!);
            (await db.Issues.SingleAsync(i => i.Id == lateId)).CreatedAt = at;
            (await db.Issues.SingleAsync(i => i.Id == earlyId)).CreatedAt = at.AddMinutes(30);
            await db.SaveChangesAsync();
        }
        async Task<double> Created(DateOnly on) =>
            Figure(await _lead.Get($"/projects/MKT/reports/status?start_date={Iso(on)}&end_date={Iso(on)}").Ok(), "Tasks created");
        Assert.Equal(1, await Created(day));
        Assert.Equal(1, await Created(day.AddDays(1)));
    }

    [Fact]
    public async Task AProjectWithNothingInIt()
    {
        await MakeProject("NEW", name: "Brand new");
        var report = await _admin.Get("/projects/NEW/reports/status").Ok();
        Assert.Equal(0, Figure(report, "Complete"));
        Assert.Equal(0, Figure(report, "Hours logged"));
        Assert.Empty(Rows(report, "phases"));
        Assert.Equal(0, (int)Table(report, "phases")["total"]!["tasks"]!);
        Assert.Empty(Rows(report, "overdue"));
        Assert.Null(Table(report, "hours")["total"]);
        // Nothing to add up is the whole number 0 in the file, as the Python API wrote it.
        var rows = await CsvRows(await _admin.Get("/projects/NEW/reports/status.csv"));
        Assert.True(Has(rows, "Estimated hours", "0", "As of now", "0 tasks with no estimate"));
        Assert.True(Has(rows, "Hours logged", "0", "In the period", "0 h approved, 0 h pending"));
        Assert.True(Has(rows, "Whole project", "", "", "", "0", "0", "0", "0", "0"));
    }

    [Fact]
    public async Task StatusCsvIsForProjectAdminsAndAudited()
    {
        Assert.False((bool)(await _viewer.Get("/projects/MKT/reports/status").Ok())["can_export"]!);
        await _member.Get("/projects/MKT/reports/status.csv").Expect(HttpStatusCode.Forbidden);
        await _outsider.Get("/projects/MKT/reports/status.csv").Expect(HttpStatusCode.NotFound);
        var response = await _lead.Get("/projects/MKT/reports/status.csv");
        var rows = await CsvRows(response);
        Assert.Equal(["Project status: Marketing"], rows[0]);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal(
            $"attachment; filename=\"planwise-project-status-mkt-{Iso(_today.AddDays(-29))}-to-{Iso(_today)}.csv\"",
            response.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.True(Has(rows, "Complete", "20", "As of now", "1 of 5 tasks done"));
        Assert.True(Has(rows, "Phases", "As of now"));
        Assert.True(Has(rows, "Hours by person", "In the period"));
        // A title that starts like a formula is quoted, so a spreadsheet won't run it.
        Assert.Contains(rows, row => row.Take(2).SequenceEqual(["MKT-6", "'=SUM(1) is broken"]));
        await using var db = Env.Db();
        var entry = await db.AuditEvents.SingleAsync(e => e.Action == "report.csv");
        Assert.Equal("project_status", (string?)entry.Details["report"]);
        Assert.Equal(Iso(_today), (string?)entry.Details["end_date"]);
        Assert.Equal(Iso(_today.AddDays(-29)), (string?)entry.Details["start_date"]);
        Assert.Equal("project", entry.TargetType);
    }

    [Fact]
    public async Task TheStatusCsvIsWrittenAsThePythonApiWroteIt()
    {
        var response = await _lead.Get("/projects/MKT/reports/status.csv").Expect(HttpStatusCode.OK);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3)); // the byte order mark Excel needs
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n");
        Assert.Equal("", lines[^1]); // every line ends with CR LF, the last one too
        Assert.DoesNotContain(lines, line => line.Contains('\n') || line.Contains('\r'));
        Assert.Equal("Project status: Marketing", lines[0]);
        Assert.Equal($"Period,{Iso(_today.AddDays(-29))},{Iso(_today)}", lines[1]);
        Assert.Matches(@"^Generated,\d{4}-\d\d-\d\d \d\d:\d\d UTC,Asha Lead$", lines[2]);
        Assert.Equal("Covers,MKT \u00b7 Marketing", lines[3]);
        Assert.Equal("", lines[4]);
        Assert.Equal("Summary,Value,Basis,Note", lines[5]);
        // Whole numbers stay whole; hours are floats and always show a decimal.
        Assert.Equal("Complete,20,As of now,1 of 5 tasks done", lines[6]);
        Assert.Contains("Estimated hours,12.0,As of now,2 tasks with no estimate", lines);
        Assert.Contains("Hours logged to date,7.5,As of now,", lines);
        // Only a cell with a comma, a quote or a line break is quoted.
        Assert.Contains("Hours logged,3.5,In the period,\"2 h approved, 1.5 h pending\"", lines);
        Assert.Contains("Phase,Owner,Start,End,Done,Tasks,Complete,Estimated,Logged to date", lines);
        Assert.Contains("Plan,,,,1,3,33,12.0,7.5", lines);
        Assert.Contains("Outside any phase,,,,0,2,0,0.0,0.0", lines);
        Assert.Contains("Whole project,,,,1,5,20,12.0,7.5", lines);
        Assert.Contains($"MKT-6,'=SUM(1) is broken,Bikash Member,To Do,{Iso(_today.AddDays(-3))},3", lines);
        Assert.Contains("Bikash Member,3.5,2.0,1.5,0.0,2.0,2.0", lines);
        Assert.Contains("Total,3.5,2.0,1.5,3.0,2.0,2.0", lines);
    }

    [Fact]
    public void NumbersAndCellsAreWrittenTheWayPythonWritesThem()
    {
        (double Value, string Text)[] floats =
        [
            (0, "0.0"), (12, "12.0"), (3.5, "3.5"), (0.25, "0.25"), (7.05, "7.05"), (1234567.89, "1234567.89"), (100, "100.0"),
            (0.0001, "0.0001"), (0.00001, "1e-05"), (1e15, "1000000000000000.0"), (1e16, "1e+16"), (1.5e16, "1.5e+16"),
            (123456789012345680.0, "1.2345678901234568e+17"), (-2.5, "-2.5"), (1.0 / 3, "0.3333333333333333"),
        ];
        foreach (var (value, text) in floats) Assert.Equal(text, ReportPages.PythonFloat(value));
        Assert.Equal("20", ReportPages.Cell(20));
        Assert.Equal("", ReportPages.Cell(null));
        Assert.Equal("2026-12-01", ReportPages.Cell(new DateOnly(2026, 12, 1)));

        var buffer = new StringBuilder();
        Reports.WriteRow(buffer, ["plain", "a,b", "say \"hi\"", "two\nlines", ""]);
        Reports.WriteRow(buffer, []);
        Reports.WriteRow(buffer, [""]);
        Assert.Equal("plain,\"a,b\",\"say \"\"hi\"\"\",\"two\nlines\",\r\n\r\n\"\"\r\n", buffer.ToString());
    }

    [Fact]
    public async Task AllProjectsReportShowsOnlyVisibleProjects()
    {
        var report = await _lead.Get("/reports/projects").Ok();
        var rows = Rows(report, "projects").ToDictionary(r => (string)r["key"]!);
        Assert.Equal(["MKT", "WEB"], rows.Keys.Order());
        Assert.StartsWith("2 projects you can see.", (string?)report["scope"]);
        // The row for a project equals that project's own status report.
        var status = await _lead.Get("/projects/MKT/reports/status").Ok();
        var whole = Table(status, "phases")["total"]!;
        foreach (var name in new[] { "done", "tasks", "percent", "estimated", "logged" })
            Assert.Equal(Number(whole[name]), Number(rows["MKT"][name]));
        Assert.Equal(1, (int)rows["MKT"]["overdue"]!);
        Assert.Equal(1, (int)rows["MKT"]["open_bugs"]!);
        Assert.Equal(3.5, Number(rows["MKT"]["period_hours"]));
        Assert.Equal(2.0, Number(rows["MKT"]["period_approved"]));
        Assert.Equal(1.0, Number(rows["WEB"]["period_hours"]));
        var total = Table(report, "projects")["total"]!;
        Assert.Equal(6, (int)total["tasks"]!);
        Assert.Equal(4.5, Number(total["period_hours"]));
        Assert.Equal("Total, 2 projects", (string?)total["project"]);
        Assert.Equal(2, Figure(report, "Projects"));

        Assert.DoesNotContain("Hidden", await (await _lead.Get("/reports/projects")).Content.ReadAsStringAsync());
        var theirs = Rows(await _outsider.Get("/reports/projects").Ok(), "projects");
        Assert.Equal(["OPS"], theirs.Select(r => (string?)r["key"]));
        var everything = await _admin.Get("/reports/projects").Ok();
        // In order of name: Hidden operations, Marketing, Website.
        Assert.Equal(["OPS", "MKT", "WEB"], Rows(everything, "projects").Select(r => (string?)r["key"]));
        await _admin.Post("/projects/OPS/archive").Ok();
        var after = await _admin.Get("/reports/projects").Ok();
        Assert.Equal(["MKT", "WEB"], Rows(after, "projects").Select(r => (string?)r["key"]));

        // The CSV holds only the projects the reader administers; with none there is no file.
        Assert.False((bool)(await _viewer.Get("/reports/projects").Ok())["can_export"]!);
        var refused = await _viewer.Get("/reports/projects.csv");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("forbidden", await refused.ErrorCode());
        var response = await _lead.Get("/reports/projects.csv");
        var rowsCsv = await CsvRows(response);
        Assert.Contains(rowsCsv, row => row.Take(2).SequenceEqual(["MKT", "Marketing"]));
        Assert.DoesNotContain(rowsCsv, row => row.Take(1).SequenceEqual(["WEB"]));
        Assert.True(Has(rowsCsv, "Covers", "1 project you administer. Archived projects are left out."));
        Assert.True(Has(rowsCsv, "MKT", "Marketing", "", "", "", "", "1", "5", "20", "1", "1", "12.0", "7.5", "3.5", "2.0"));
        Assert.True(Has(rowsCsv, "", "Total, 1 project", "", "", "", "", "1", "5", "20", "1", "1", "12.0", "7.5", "3.5", "2.0"));
        Assert.Equal(
            $"attachment; filename=\"planwise-all-projects-{Iso(_today.AddDays(-29))}-to-{Iso(_today)}.csv\"",
            response.Content.Headers.GetValues("Content-Disposition").Single());
    }

    [Fact]
    public async Task AReaderWithNoProjectsGetsAnEmptyReport()
    {
        var nobody = await Env.SignInDirect(Client(), await MakeUser("nobody@example.com", "Nima Nobody"));
        var report = await nobody.Get("/reports/projects").Ok();
        Assert.Equal("0 projects you can see. Archived projects are left out.", (string?)report["scope"]);
        Assert.Empty(Rows(report, "projects"));
        Assert.Null(Table(report, "projects")["total"]);
        Assert.Equal("0 h approved", (string?)report["summary"]![4]!["detail"]);
        var time = await nobody.Get("/reports/time").Ok();
        Assert.Equal("0 people", (string?)time["summary"]![0]!["detail"]);
        Assert.All(time["tables"]!.AsArray(), table => Assert.Null(table!["total"]));
        await nobody.Get("/reports/time.csv").Expect(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TimeReportFollowsWhoMaySeeWhoseHours()
    {
        async Task<Dictionary<string, double>> People(Api api, string query = "")
        {
            var response = await api.Get("/reports/time" + query).Ok();
            return Rows(response, "people").ToDictionary(r => (string)r["person"]!, r => Number(r["logged"]));
        }

        // A project admin sees everyone in that project, and only their own hours elsewhere.
        Assert.Equal(new() { ["Asha Lead"] = 1.0, ["Bikash Member"] = 3.5 }, await People(_lead)); // 3 h rejected
        Assert.Equal(new() { ["Bikash Member"] = 3.5, ["Asha Lead"] = 1.0 }, await People(_member));
        Assert.Empty(await People(_viewer));
        Assert.Equal(new() { ["Oscar Outsider"] = 5.0 }, await People(_outsider));
        Assert.Equal(new() { ["Asha Lead"] = 1.0, ["Bikash Member"] = 3.5, ["Oscar Outsider"] = 5.0 }, await People(_admin));
        // The most hours first.
        Assert.Equal(["Oscar Outsider", "Bikash Member", "Asha Lead"], (await People(_admin)).Keys);

        var report = await _lead.Get("/reports/time").Ok();
        Assert.Contains("the 1 project you administer", (string?)report["scope"]);
        Assert.Contains("Your own hours.", (string?)(await _viewer.Get("/reports/time").Ok())["scope"]);
        Assert.Equal("Everyone's hours in every project.", (string?)(await _admin.Get("/reports/time").Ok())["scope"]);
        var detail = Table(report, "detail");
        Assert.Equal(
            [("Asha Lead", "MKT"), ("Asha Lead", "WEB"), ("Bikash Member", "MKT")],
            detail["rows"]!.AsArray().Select(r => ((string)r!["person"]!, (string)r["key"]!)));
        var total = detail["total"]!;
        Assert.Equal(4.5, Number(total["logged"]));
        Assert.Equal(4.5, Number(total["approved"]) + Number(total["pending"]));
        Assert.Equal(3.0, Number(total["rejected"]));
        Assert.Equal(2.5, Figure(report, "Pending approval"));
        Assert.Equal(2, (int)Rows(report, "people").Single(r => (string?)r["person"] == "Asha Lead")["projects"]!);

        // One row per entry: who, which project and task, how long, which day.
        var entries = Rows(report, "entries");
        Assert.Equal(["Asha Lead", "Bikash Member"], entries.Select(r => (string)r["person"]!).Distinct().Order());
        Assert.All(entries, r => Assert.Contains(((string)r["key"]!).Split('-')[0], new[] { "MKT", "WEB" }));
        var days = entries.Select(r => (string)r["log_date"]!).ToList();
        Assert.Equal(days.OrderByDescending(d => d, StringComparer.Ordinal), days);
        Assert.Equal(Number(total["logged"]), entries.Where(r => (string?)r["approval"] != "Rejected").Sum(r => Number(r["hours"])));
        Assert.Contains("Rejected", entries.Select(r => (string?)r["approval"]));
        // Every entry says when it was entered; the time of the work shows when one was given.
        Assert.All(entries, r => Assert.False(string.IsNullOrEmpty((string?)r["logged_at"])));
        Assert.All(entries, r => Assert.True(((JsonObject)r).ContainsKey("work_time")));

        // One person at a time.
        var bikash = _memberUser.Id;
        var only = await _lead.Get($"/reports/time?person={bikash}").Ok();
        Assert.Equal(["Bikash Member"], Rows(only, "entries").Select(r => (string)r["person"]!).Distinct());
        Assert.StartsWith("Bikash Member only.", (string?)only["scope"]);
        await _lead.Get($"/reports/time?person={Guid.NewGuid()}").Expect(HttpStatusCode.NotFound);

        // One project at a time; a project the reader can't see reads as missing.
        Assert.Equal(new() { ["Asha Lead"] = 0.0, ["Bikash Member"] = 3.5 }, await People(_lead, "?project=mkt"));
        Assert.Equal(new() { ["Asha Lead"] = 1.0 }, await People(_lead, "?project=WEB"));
        var one = await _lead.Get("/reports/time?project=mkt").Ok();
        Assert.Equal("""{"key":"MKT","name":"Marketing"}""", one["project"]!.ToJsonString());
        Assert.StartsWith("MKT \u00b7 Marketing. Everyone's hours in the 1 project you administer", (string?)one["scope"]);
        Assert.Equal("not_found", await (await _lead.Get("/reports/time?project=OPS")).ErrorCode());
        var theirs = await (await _lead.Get("/reports/time")).Content.ReadAsStringAsync();
        foreach (var text in new[] { "Oscar", "Hidden", "OPS" }) Assert.DoesNotContain(text, theirs);

        // A deactivated person stays in the report, marked as such.
        await _admin.Patch($"/admin/users/{bikash}", new { is_active = false }).Ok();
        Assert.Contains("Bikash Member (deactivated)", (await People(_lead)).Keys);
    }

    [Fact]
    public async Task TimeEntriesShowTheTimeOfDayNewestFirst()
    {
        var task = await NewTask(_member, "WEB", "Contact page");
        var key = (string)task["key"]!;
        var day = Iso(_today);
        await _member.Post($"/issues/{key}/time-logs", new { log_date = day, start_time = "09:15", end_time = "10:45", note = "Layout" }).Ok(HttpStatusCode.Created);
        await _member.Post($"/issues/{key}/time-logs", new { hours = 1, log_date = day, start_time = "14:00" }).Ok(HttpStatusCode.Created);
        await _member.Post($"/issues/{key}/time-logs", new { hours = 0.5, log_date = day }).Ok(HttpStatusCode.Created);
        var report = await _member.Get($"/reports/time?project=WEB&person={_memberUser.Id}").Ok();
        var entries = Rows(report, "entries");
        // Later in the day first; entries with no time of day come last.
        Assert.Equal(["from 14:00", "09:15\u201310:45", ""], entries.Select(r => (string?)r["work_time"]));
        Assert.Equal([1.0, 1.5, 0.5], entries.Select(r => Number(r["hours"])));
        Assert.Equal(["", "Layout", ""], entries.Select(r => (string?)r["note"]));
        Assert.All(entries, r => Assert.Equal(("Yes", "Pending", "Website", "WEB-2", "Contact page", day),
            ((string?)r["billable"], (string?)r["approval"], (string?)r["project"], (string?)r["key"], (string?)r["task"], (string?)r["log_date"])));
        Assert.StartsWith("Time: when on the day the work was done", (string?)Table(report, "entries")["note"]);
        Assert.Equal("Bikash Member only. WEB \u00b7 Website. Everyone's hours in the 1 project you administer, and your own hours in the other projects you can see.", (string?)report["scope"]);
    }

    [Fact]
    public async Task TimeCsvHoldsAdministeredProjectsOnly()
    {
        await _viewer.Get("/reports/time.csv").Expect(HttpStatusCode.Forbidden);
        var rows = await CsvRows(await _lead.Get("/reports/time.csv"));
        Assert.Equal(["Time by person"], rows[0]);
        Assert.True(Has(rows, "Asha Lead", "MKT", "Marketing", "0.0", "0.0", "0.0", "3.0", "0.0", "0.0"));
        Assert.DoesNotContain(rows, row => row.Contains("WEB")); // the lead is only a member there
        Assert.True(Has(rows, "Covers", "Everyone's hours in the 1 project you administer."));
        var response = await _member.Get("/reports/time.csv?project=WEB");
        var one = await CsvRows(response);
        Assert.True(Has(one, "Asha Lead", "WEB", "Website", "1.0", "0.0", "1.0", "0.0", "1.0", "0.0"));
        Assert.Equal(
            $"attachment; filename=\"planwise-time-by-person-web-{Iso(_today.AddDays(-29))}-to-{Iso(_today)}.csv\"",
            response.Content.Headers.GetValues("Content-Disposition").Single());
        await using var db = Env.Db();
        var events = await db.AuditEvents.Where(e => e.Action == "report.csv").OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(["time_by_person", "time_by_person"], events.Select(e => (string?)e.Details["report"]));
        Assert.All(events, e => Assert.Null(e.TargetType));
    }

    [Fact]
    public async Task TheTimeReportShowsOnlyTheLatestEntriesOfALongPeriod()
    {
        Guid projectId, issueId;
        await using (var db = Env.Db())
        {
            projectId = (await db.Projects.SingleAsync(p => p.Key == "WEB")).Id;
            issueId = (await db.Issues.SingleAsync(i => i.ProjectId == projectId)).Id;
            for (var n = 0; n < ReportPages.EntryLimit + 5; n++)
            {
                db.TimeLogs.Add(new TimeLog
                {
                    ProjectId = projectId, IssueId = issueId, UserId = _memberUser.Id, LogDate = _today.AddDays(-(n % 20)), Hours = 0.25m,
                });
            }
            await db.SaveChangesAsync();
        }
        var report = await _member.Get("/reports/time?project=WEB").Ok();
        var entries = Table(report, "entries");
        Assert.Equal(ReportPages.EntryLimit, entries["rows"]!.AsArray().Count);
        Assert.Equal(
            "Showing the latest 2,000 entries. Choose a shorter period, a project or a person to see the rest.",
            (string?)entries["note"]);
        // The totals still cover every entry: 2,005 quarter hours and the lead's one hour.
        Assert.Equal(502.25, Figure(report, "Hours logged"));
    }
}
