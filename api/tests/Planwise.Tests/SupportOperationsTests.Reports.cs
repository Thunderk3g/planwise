using System.Net;
using System.Text.Json.Nodes;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// The desks list, a client's open tickets on every desk, and the support reports as the
/// database works them out: counted and cut into pages there, not in the API.
/// </summary>
public partial class SupportOperationsTests
{
    /// <summary>A desk the agent is not a member of: its lead's session and its request type.</summary>
    private async Task<(Api Api, Guid TypeId)> SecondDesk()
    {
        var hrLead = await MakeUser("hr@example.com", "Hari HR");
        await MakeProject("HR", new Dictionary<User, string> { [hrLead] = "admin" }, "People help");
        var hrApi = await As(hrLead);
        await hrApi.Patch("/projects/HR/service-desk", new { enabled = true }).Ok();
        var hrType = await hrApi.Post("/projects/HR/request-types", new { name = "Payslip" }).Ok(HttpStatusCode.Created);
        return (hrApi, Guid.Parse(Id(hrType)));
    }

    private static List<string> DeskKeys(JsonNode desks) => desks.AsArray().Select(d => d!["key"]!.GetValue<string>()).ToList();

    private static string Label(JsonNode? item) => $"{item!["issue"]!["key"]!.GetValue<string>()}:{item["target"]!.GetValue<string>()}";

    private static List<string> Labels(JsonNode report) => report["items"]!.AsArray().Select(Label).ToList();

    /// <summary>The statements about tickets that one call sends, with their parameters.</summary>
    private async Task<(JsonNode Answer, List<(string Sql, Dictionary<string, object?> Parameters)> Statements)> Read(Api api, string path)
    {
        var (answer, commands) = await _sql.Record(() => api.Get(path).Ok());
        return (answer, commands.Where(c => c.Sql.Contains("tickets", StringComparison.Ordinal)).ToList());
    }

    [Fact]
    public async Task TheDesksListNamesTheDesksAPersonCanSee()
    {
        var desk = await SetUp();
        var (hrApi, hrType) = await SecondDesk();
        // A plain project is not a desk; a desk whose portal was turned off after tickets were
        // raised still is one; so is an archived desk with tickets.
        await MakeProject("APP", new Dictionary<User, string> { [desk.Agent] = "member" }, "App build");
        await MakeProject("OLD", new Dictionary<User, string> { [desk.Agent] = "admin" }, "alpha desk");
        await desk.AgentApi.Patch("/projects/OLD/service-desk", new { enabled = true }).Ok();
        var oldType = await desk.AgentApi.Post("/projects/OLD/request-types", new { name = "Any" }).Ok(HttpStatusCode.Created);
        await Raise(desk.RequesterApi, Guid.Parse(Id(oldType)), "Before it closed", "OLD");
        await desk.AgentApi.Patch("/projects/OLD/service-desk", new { enabled = false }).Ok();

        Assert.Equal("""[{"key":"OLD","name":"alpha desk"},{"key":"IT","name":"IT help"}]""",
            (await desk.AgentApi.Get("/support/desks").Ok()).ToJsonString());
        Assert.Equal("""[{"key":"HR","name":"People help"}]""", (await hrApi.Get("/support/desks").Ok()).ToJsonString());
        Assert.Equal(["OLD", "IT", "HR"], DeskKeys(await desk.BossApi.Get("/support/desks").Ok()));
        // The same desks as the overview lists.
        var overview = await desk.BossApi.Get("/support/overview").Ok();
        Assert.Equal(["OLD", "IT", "HR"], overview["by_desk"]!.AsArray().Select(d => d!["project"]!["key"]!.GetValue<string>()));

        var outsider = await As(await MakeUser("outsider@example.com"));
        Assert.Empty((await outsider.Get("/support/desks").Ok()).AsArray());
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.RequesterApi.Get("/support/desks")));
        await Raise(desk.RequesterApi, hrType, "Payslip missing", "HR");
        Assert.Equal(["OLD", "IT"], DeskKeys(await desk.AgentApi.Get("/support/desks").Ok()));
    }

    [Fact]
    public async Task TheDesksListLeavesOutEmptyDesksThatAreOffOrArchived()
    {
        var desk = await SetUp();
        // Two desks of the same name come in the order of their keys; names sort without case.
        var made = new Dictionary<string, Project>();
        foreach (var (key, name) in new[] { ("ZED", "it HELP"), ("ABC", "it help"), ("OFF", "Never used"), ("ARC", "Archived"), ("GONE", "Emptied") })
        {
            made[key] = await MakeProject(key, new Dictionary<User, string> { [desk.Agent] = "admin" }, name);
            await desk.AgentApi.Patch($"/projects/{key}/service-desk", new { enabled = true }).Ok();
        }
        var type = await desk.AgentApi.Post("/projects/ARC/request-types", new { name = "Any" }).Ok(HttpStatusCode.Created);
        var gone = await desk.AgentApi.Post("/projects/GONE/request-types", new { name = "Any" }).Ok(HttpStatusCode.Created);
        await Raise(desk.RequesterApi, Guid.Parse(Id(type)), "Kept", "ARC");
        await Raise(desk.RequesterApi, Guid.Parse(Id(gone)), "Deleted later", "GONE");
        // OFF never had a ticket and is switched off; GONE's only ticket is deleted and it is
        // switched off; ARC is archived but has a ticket.
        await desk.AgentApi.Patch("/projects/OFF/service-desk", new { enabled = false }).Ok();
        await desk.AgentApi.Patch("/projects/GONE/service-desk", new { enabled = false }).Ok();
        await Edit("GONE-1", (_, issue) => issue.DeletedAt = DateTime.UtcNow);
        await using (var db = Env.Db())
        {
            db.Attach(made["ARC"]);
            made["ARC"].IsArchived = true;
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(["ARC", "ABC", "IT", "ZED"], DeskKeys(await desk.AgentApi.Get("/support/desks").Ok()));
    }

    [Fact]
    public async Task AClientsOpenTicketsOnEveryDeskComeInOneAnswer()
    {
        var desk = await SetUp();
        var (hrApi, hrType) = await SecondDesk();
        var acme = await MakeClient("Acme");
        var beta = await MakeClient("Beta");
        for (var n = 1; n <= 5; n++) await Raise(desk.RequesterApi, desk.TypeId, $"IT {n}");
        await Raise(desk.RequesterApi, hrType, "Payslip missing", "HR");
        foreach (var key in new[] { "IT-1", "IT-2", "IT-3", "IT-5" })
            await desk.AgentApi.Patch($"/issues/{key}/ticket", new { client_id = acme.Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-4/ticket", new { client_id = beta.Id }).Ok();
        await hrApi.Patch("/issues/HR-1/ticket", new { client_id = acme.Id }).Ok();
        // IT-3 is resolved and IT-5 deleted: neither is an open ticket. IT-2 is due before IT-1.
        var done = (await Factories.Statuses(Env, desk.Project))["Done"];
        await desk.AgentApi.Patch("/issues/IT-3", new { status_id = done.Id }).Ok();
        await Edit("IT-5", (_, issue) => issue.DeletedAt = DateTime.UtcNow);
        await Edit("IT-2", (ticket, _) => ticket.FirstResponseDueAt = DateTime.UtcNow.AddHours(-1));

        static async Task<string> Keys(Api api, string query)
        {
            var answer = await api.Get($"/support/client-tickets?{query}").Ok();
            return string.Join("; ", answer["desks"]!.AsArray().Select(d =>
                $"{d!["project"]!["key"]!.GetValue<string>()}: {string.Join(",", d["items"]!.AsArray().Select(i => i!["issue"]!["key"]!.GetValue<string>()))}"));
        }

        // The agent sees their own desk only, in the queue's order; a global admin both desks.
        Assert.Equal("IT: IT-2,IT-1", await Keys(desk.AgentApi, $"client_id={acme.Id}"));
        Assert.Equal("IT: IT-2,IT-1; HR: HR-1", await Keys(desk.BossApi, $"client_id={acme.Id}"));
        Assert.Equal("IT: IT-4", await Keys(desk.AgentApi, $"client_id={beta.Id}"));
        Assert.Equal("", await Keys(desk.AgentApi, "client_id=none"));
        await desk.AgentApi.Patch("/issues/IT-4/ticket", new { client_id = (Guid?)null }).Ok();
        Assert.Equal("IT: IT-4", await Keys(desk.AgentApi, "client_id=none"));
        Assert.Equal("", await Keys(desk.AgentApi, $"client_id={Guid.NewGuid()}"));

        // The items are the queue's items, and the desks come by name.
        var answer = await desk.BossApi.Get($"/support/client-tickets?client_id={acme.Id}").Ok();
        Assert.Equal(["desks"], answer.AsObject().Select(kv => kv.Key));
        Assert.Equal(["""{"key":"IT","name":"IT help"}""", """{"key":"HR","name":"People help"}"""],
            answer["desks"]!.AsArray().Select(d => d!["project"]!.ToJsonString()));
        Assert.Equal([false, false], answer["desks"]!.AsArray().Select(d => d!["more"]!.GetValue<bool>()));
        Assert.Equal(["project", "items", "more"], answer["desks"]![0]!.AsObject().Select(kv => kv.Key));
        var queue = await desk.AgentApi.Get($"/projects/IT/queue?view=open&client_id={acme.Id}").Ok();
        Assert.Equal(queue["items"]!.ToJsonString(), answer["desks"]![0]!["items"]!.ToJsonString());

        // `limit` is per desk; `more` says the desk has others.
        var cut = await desk.BossApi.Get($"/support/client-tickets?client_id={acme.Id}&limit=1").Ok();
        Assert.Equal(["IT 1 True", "HR 1 False"], cut["desks"]!.AsArray().Select(d =>
            $"{d!["project"]!["key"]!.GetValue<string>()} {d["items"]!.AsArray().Count} {d["more"]!.GetValue<bool>()}"));
        Assert.Equal("IT-2", cut["desks"]![0]!["items"]![0]!["issue"]!["key"]!.GetValue<string>());
        // One statement reads the tickets of every desk, at most one more per desk than asked for.
        var (_, sent) = await Read(desk.BossApi, $"/support/client-tickets?client_id={acme.Id}&limit=1");
        var reading = Assert.Single(sent);
        Assert.Contains("ROW_NUMBER() OVER(PARTITION BY t.project_id ORDER BY", reading.Sql, StringComparison.Ordinal);
        Assert.Contains(2, reading.Parameters.Values.OfType<int>());
        // Exactly as many as the limit: nothing more to say.
        var exact = await desk.BossApi.Get($"/support/client-tickets?client_id={acme.Id}&limit=2").Ok();
        Assert.Equal([false, false], exact["desks"]!.AsArray().Select(d => d!["more"]!.GetValue<bool>()));
        await desk.BossApi.Get($"/support/client-tickets?client_id={acme.Id}&limit=100").Ok();

        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get("/support/client-tickets")));
        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get("/support/client-tickets?client_id=x")));
        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get("/support/client-tickets?client_id=")));
        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get($"/support/client-tickets?client_id={new string('c', 101)}")));
        foreach (var bad in new[] { "limit=0", "limit=101", "limit=x" })
            Assert.Equal("limit", await FirstField(await desk.AgentApi.Get($"/support/client-tickets?client_id=none&{bad}")));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.RequesterApi.Get("/support/client-tickets?client_id=none")));
    }

    /// <summary>
    /// Neither report loads the tickets: more tickets mean the same statements, and the long
    /// texts of an item are never read.
    /// </summary>
    [Fact]
    public async Task SupportReportsAreWorkedOutInTheDatabase()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId, "Big one");

        async Task<(JsonNode Overview, JsonNode Report, List<string> Statements)> ReadBoth()
        {
            var (overview, first) = await Read(desk.AgentApi, "/support/overview");
            var (report, second) = await Read(desk.AgentApi, "/support/sla-report");
            return (overview, report, first.Concat(second).Select(c => c.Sql).ToList());
        }

        var (one, slaReport, withOne) = await ReadBoth();
        Assert.Equal(1, one["totals"]!["open"]!.GetValue<int>());
        Assert.Empty(slaReport["items"]!.AsArray());
        for (var n = 0; n < 5; n++) await Raise(desk.RequesterApi, desk.TypeId, $"More {n}");
        var (six, _, withSix) = await ReadBoth();
        Assert.Equal(6, six["totals"]!["open"]!.GetValue<int>());
        Assert.Equal(withOne, withSix);
        var counted = withSix.Where(s => s.Contains("FROM tickets AS", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(counted);
        Assert.All(counted, s => Assert.Contains("count(*)", s, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(withSix, s => s.Contains("description_md", StringComparison.Ordinal) || s.Contains("search_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheOverviewKeepsTheTicketsOfADeskThatWasSwitchedOff()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId, "Before the desk closed");
        await desk.AdminApi.Patch("/projects/IT/service-desk", new { enabled = false }).Ok();
        var overview = await desk.AgentApi.Get("/support/overview").Ok();
        Assert.Equal(1, overview["totals"]!["open"]!.GetValue<int>());
        Assert.Equal("""[{"project":{"key":"IT","name":"IT help"},"open":1,"closed":0,"breached":0}]""", overview["by_desk"]!.ToJsonString());
    }

    [Fact]
    public async Task TheSlaReportComesInPages()
    {
        var desk = await SetUp();
        var now = DateTime.UtcNow;
        for (var n = 1; n <= 5; n++)
        {
            await Raise(desk.RequesterApi, desk.TypeId, $"Ticket {n}");
            if (n == 5) await desk.AgentApi.Patch("/issues/IT-5/ticket", new { level = "L3" }).Ok();
            var hours = n;
            await Edit($"IT-{n}", (ticket, _) =>
            {
                ticket.FirstResponseDueAt = now.AddHours(-10 * hours);
                ticket.ResolutionDueAt = now.AddHours(-hours);
            });
        }

        var whole = await desk.AgentApi.Get("/support/sla-report").Ok();
        Assert.Equal(10, whole["total"]!.GetValue<int>());
        Assert.Equal(["items", "summary", "total"], whole.AsObject().Select(kv => kv.Key));
        Assert.Equal("""{"L1":8,"L2":0,"L3":2}""", whole["summary"]!.ToJsonString());
        var everything = Labels(whole);
        // By level, then the most overdue first.
        Assert.Equal(["IT-4:first_response", "IT-3:first_response", "IT-2:first_response"], everything.Take(3));
        Assert.Equal(["IT-5:first_response", "IT-5:resolution"], everything.TakeLast(2));

        var pages = new List<string>();
        foreach (var (offset, expected) in new[] { (0, 4), (4, 4), (8, 2), (12, 0) })
        {
            var page = await desk.AgentApi.Get($"/support/sla-report?limit=4&offset={offset}").Ok();
            Assert.Equal(expected, page["items"]!.AsArray().Count);
            // The counts are of every target, not of the page.
            Assert.Equal(10, page["total"]!.GetValue<int>());
            Assert.Equal(whole["summary"]!.ToJsonString(), page["summary"]!.ToJsonString());
            pages.AddRange(Labels(page));
        }
        Assert.Equal(everything, pages);
        // `offset` alone: the rest of the list, up to the default limit.
        Assert.Equal(everything.Skip(7), Labels(await desk.AgentApi.Get("/support/sla-report?offset=7").Ok()));
        var exact = await desk.AgentApi.Get("/support/sla-report?limit=10").Ok();
        Assert.Equal(10, exact["items"]!.AsArray().Count);
        Assert.Equal(10, exact["total"]!.GetValue<int>());
        // The filters come first, then the page: the total is of the filtered list.
        var filtered = await desk.AgentApi.Get("/support/sla-report?level=L3&limit=1&offset=1").Ok();
        Assert.Equal(["IT-5:resolution"], Labels(filtered));
        Assert.Equal(2, filtered["total"]!.GetValue<int>());
        Assert.Equal("""{"L1":0,"L2":0,"L3":2}""", filtered["summary"]!.ToJsonString());

        foreach (var bad in new[] { "limit=0", "limit=1001", "limit=x", "offset=-1", "offset=1000001", "offset=x", "offset=9223372036854775808" })
            Assert.Equal(bad.Split('=')[0], await FirstField(await desk.AgentApi.Get($"/support/sla-report?{bad}")));
        Assert.Equal(10, (await desk.AgentApi.Get("/support/sla-report?limit=1000&offset=1000000").Ok())["total"]!.GetValue<int>());
        // The cursor of the first draft of this report is not a parameter: it changes nothing.
        var ignored = await desk.AgentApi.Get("/support/sla-report?limit=4&cursor=WyJzbGEiLDRd").Ok();
        Assert.Equal(everything.Take(4), Labels(ignored));
        Assert.False(ignored.AsObject().ContainsKey("next_cursor"));
    }

    /// <summary>
    /// <c>limit</c>, <c>offset</c> and <c>total</c> are worked out by the database: a page reads
    /// its own rows only, and the statements are the same however many targets there are.
    /// </summary>
    [Fact]
    public async Task AnSlaReportPageIsCutInTheDatabase()
    {
        var desk = await SetUp();
        var now = DateTime.UtcNow;

        async Task RaiseLate(int first, int last)
        {
            for (var n = first; n <= last; n++)
            {
                await Raise(desk.RequesterApi, desk.TypeId, $"Ticket {n}");
                var hours = n;
                await Edit($"IT-{n}", (ticket, _) => ticket.ResolutionDueAt = now.AddHours(-hours));
            }
        }

        static List<string> Keys(JsonNode report) => report["items"]!.AsArray().Select(i => i!["issue"]!["key"]!.GetValue<string>()).ToList();

        await RaiseLate(1, 3);
        var (few, withThree) = await Read(desk.AgentApi, "/support/sla-report?limit=2&offset=1");
        Assert.Equal(["IT-2", "IT-1"], Keys(few));
        Assert.Equal(3, few["total"]!.GetValue<int>());
        await RaiseLate(4, 9);
        var (page, withNine) = await Read(desk.AgentApi, "/support/sla-report?limit=2&offset=1");
        // Most overdue first: IT-9, then IT-8 and IT-7 on this page.
        Assert.Equal(["IT-8", "IT-7"], Keys(page));
        Assert.Equal(9, page["total"]!.GetValue<int>());
        Assert.Equal("""{"L1":9,"L2":0,"L3":0}""", page["summary"]!.ToJsonString());
        Assert.Equal(withThree.Select(c => c.Sql), withNine.Select(c => c.Sql));
        // One statement counts the targets by level, one reads the page: nothing reads them all.
        Assert.Equal(2, withNine.Count);
        var (counted, listed) = (withNine[0].Sql, withNine[1].Sql);
        Assert.Contains("count(*)", counted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("GROUP BY", counted, StringComparison.Ordinal);
        Assert.DoesNotContain("LIMIT", counted, StringComparison.Ordinal);
        Assert.DoesNotContain("OFFSET", counted, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", listed, StringComparison.Ordinal);
        Assert.Contains("LIMIT", listed, StringComparison.Ordinal);
        Assert.Contains("OFFSET", listed, StringComparison.Ordinal);
        Assert.DoesNotContain(withNine, c => c.Sql.Contains("description_md", StringComparison.Ordinal) || c.Sql.Contains("search_", StringComparison.Ordinal));
        // The page's size and start go to the database as they were asked for.
        var sent = withNine[1].Parameters.Values.OfType<int>().ToHashSet();
        Assert.Superset(new HashSet<int> { 2, 1 }, sent);
        // Past the end nothing is read: the count alone answers.
        var (past, statements) = await Read(desk.AgentApi, "/support/sla-report?limit=2&offset=9");
        Assert.Empty(past["items"]!.AsArray());
        Assert.Equal(9, past["total"]!.GetValue<int>());
        var only = Assert.Single(statements);
        Assert.Contains("count(*)", only.Sql, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Desk and status both have a name: each goes to its own place, whatever the page.</summary>
    [Fact]
    public async Task TheSlaReportNamesTheDeskAndTheStatusOnEveryPage()
    {
        var desk = await SetUp();
        var (hrApi, hrType) = await SecondDesk();
        var now = DateTime.UtcNow;
        for (var n = 1; n <= 3; n++) await Raise(desk.RequesterApi, desk.TypeId, $"Ticket {n}");
        await Raise(desk.RequesterApi, hrType, "Payslip missing", "HR");
        var status = await Factories.Statuses(Env, desk.Project);
        await desk.AgentApi.Patch("/issues/IT-2", new { status_id = status["In Progress"].Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-3", new { status_id = status["Done"].Id }).Ok();
        // Overdue by 4, 3, 2 and 1 hours: IT-1, IT-2, IT-3 (resolved late), HR-1.
        foreach (var (key, hours) in new[] { ("IT-1", 4), ("IT-2", 3), ("HR-1", 1) })
            await Edit(key, (ticket, _) => ticket.ResolutionDueAt = now.AddHours(-hours));
        await Edit("IT-3", (ticket, issue) =>
        {
            Assert.NotNull(issue.ResolvedAt);
            ticket.ResolutionDueAt = issue.ResolvedAt.Value.AddHours(-2);
        });

        async Task<List<string>> Rows(string query)
        {
            var report = await desk.BossApi.Get($"/support/sla-report{query}").Ok();
            Assert.Equal(4, report["total"]!.GetValue<int>());
            Assert.Equal("""{"L1":4,"L2":0,"L3":0}""", report["summary"]!.ToJsonString());
            return report["items"]!.AsArray().Select(item => string.Join('|',
                item!["issue"]!["key"]!.GetValue<string>(), item["issue"]!["status"]!["name"]!.GetValue<string>(),
                item["issue"]!["status"]!["category"]!.GetValue<string>(), item["project"]!["name"]!.GetValue<string>(),
                item["state"]!.GetValue<string>())).ToList();
        }

        string[] expected =
        [
            "IT-1|To Do|todo|IT help|breached",
            "IT-2|In Progress|in_progress|IT help|breached",
            "IT-3|Done|done|IT help|missed",
            "HR-1|To Do|todo|People help|breached",
        ];
        Assert.Equal(expected, await Rows(""));
        Assert.Equal(expected[..2], await Rows("?limit=2"));
        Assert.Equal(expected[2..], await Rows("?limit=2&offset=2"));
        Assert.Equal(expected[3..], await Rows("?limit=1&offset=3"));
        // The desk filter and the page together; the other desk's lead sees only that desk.
        var onlyHr = await hrApi.Get("/support/sla-report?limit=1").Ok();
        Assert.Equal(1, onlyHr["total"]!.GetValue<int>());
        Assert.Equal("""{"key":"HR","name":"People help"}""", onlyHr["items"]![0]!["project"]!.ToJsonString());
        var oneDesk = await desk.BossApi.Get("/support/sla-report?project_key=IT&limit=1&offset=2").Ok();
        Assert.Equal(3, oneDesk["total"]!.GetValue<int>());
        Assert.Equal("IT-3", oneDesk["items"]![0]!["issue"]!["key"]!.GetValue<string>());
        Assert.Equal("""{"key":"IT","name":"IT help"}""", oneDesk["items"]![0]!["project"]!.ToJsonString());
    }

    [Fact]
    public async Task TheSlaReportFiltersByTheLocalDueDate()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId, "Due on 30 November here");
        await Raise(desk.RequesterApi, desk.TypeId, "Due on 1 December here");
        // Asia/Kathmandu is UTC+5:45: 2026-11-30 20:00 UTC is already 1 December there.
        foreach (var (key, hour) in new[] { ("IT-1", 18), ("IT-2", 20) })
            await Edit(key, (ticket, _) => ticket.ResolutionDueAt = new DateTime(2026, 11, 30, hour, 0, 0, DateTimeKind.Utc));

        async Task<List<string>> Keys(string query)
        {
            var report = await desk.AgentApi.Get($"/support/sla-report{query}").Ok();
            return report["items"]!.AsArray().Where(i => i!["target"]!.GetValue<string>() == "resolution")
                .Select(i => i!["issue"]!["key"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
        }

        Assert.Equal(["IT-1", "IT-2"], await Keys(""));
        Assert.Equal(["IT-1"], await Keys("?to=2026-11-30"));
        Assert.Equal(["IT-2"], await Keys("?from=2026-12-01"));
        Assert.Equal(["IT-1"], await Keys("?from=2026-11-30&to=2026-11-30"));
        Assert.Empty(await Keys("?from=2026-12-02"));
    }

    /// <summary>An item of the report has the same fields in the same order on every page.</summary>
    [Fact]
    public async Task AnSlaReportItemKeepsItsShape()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId, "Late");
        var now = DateTime.UtcNow;
        await Edit("IT-1", (ticket, _) => ticket.ResolutionDueAt = now.AddMinutes(-93));
        var item = (await desk.AgentApi.Get("/support/sla-report").Ok())["items"]![0]!;
        Assert.Equal(["issue", "project", "client", "level", "target", "state", "due_at", "met_at", "overdue_hours"],
            item.AsObject().Select(kv => kv.Key));
        Assert.Equal(["key", "title", "status"], item["issue"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal(["name", "category"], item["issue"]!["status"]!.AsObject().Select(kv => kv.Key));
        // 93 minutes is 1.55 hours: one decimal place.
        Assert.InRange(item["overdue_hours"]!.GetValue<double>(), 1.5, 1.6);
    }
}
