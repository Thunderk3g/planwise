using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// The portal's paged list, the request id of a new ticket, what the requester sees of the
/// desk's work, lock order, the alert window and the queue's counts.
/// </summary>
public partial class TicketingTests
{
    private static List<string> Keys(JsonNode list) => list.AsArray().Select(t => t!["key"]!.GetValue<string>()).ToList();

    private static string Total(HttpResponseMessage response) => response.Headers.GetValues("X-Total-Count").Single();

    private static async Task<string> FirstField(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Json())["error"]!["details"]!["fields"]![0]!["field"]!.GetValue<string>();
    }

    private async Task<(Ticket Ticket, Issue Issue)> Row(PlanwiseDb db, int number)
    {
        var issue = await db.Issues.SingleAsync(i => i.Number == number, Ct);
        return (await db.Tickets.SingleAsync(t => t.IssueId == issue.Id, Ct), issue);
    }

    /// <summary>A form sent again after a timeout must not raise a second ticket.</summary>
    [Fact]
    public async Task ARequestSentTwiceWithOneRequestIdIsOneTicket()
    {
        var desk = await SetUp();
        object Form(string? requestId) => requestId is null
            ? new { request_type_id = desk.TypeId, title = "Laptop is dead" }
            : new { request_type_id = desk.TypeId, title = "Laptop is dead", request_id = requestId };

        var first = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("form-0001")).Ok(HttpStatusCode.Created);
        var again = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("form-0001")).Ok();
        Assert.Equal("IT-1", first["key"]!.GetValue<string>());
        Assert.Equal("IT-1", again["key"]!.GetValue<string>());
        // The second answer is the first ticket as it is now, in the same shape.
        Assert.Equal(first.AsObject().Select(kv => kv.Key), again.AsObject().Select(kv => kv.Key));
        Assert.Single((await desk.RequesterApi.Get("/portal/tickets").Ok()).AsArray());
        // The desk was told about one ticket, not two; one item, one "created" entry.
        await using (var db = Env.Db())
        {
            var told = await db.Notifications.Where(n => n.Kind == "ticket_created").ToListAsync(Ct);
            Assert.NotEmpty(told);
            Assert.Equal(told.Count, told.Select(n => n.UserId).Distinct().Count());
            Assert.Equal(1, await db.Issues.CountAsync(Ct));
            Assert.Equal(1, await db.IssueEvents.CountAsync(e => e.Kind == "created", Ct));
        }

        // Another id, or none, is another ticket, even with the same words.
        var other = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("form-0002")).Ok(HttpStatusCode.Created);
        var plain = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form(null)).Ok(HttpStatusCode.Created);
        Assert.Equal(["IT-2", "IT-3"], new[] { other, plain }.Select(t => t["key"]!.GetValue<string>()));

        // The id belongs to the person who sent it: someone else's same id is their own ticket.
        var colleague = await As(await MakeUser("other@example.com", accountType: "requester"));
        var theirs = await colleague.Post("/portal/desks/IT/tickets", Form("form-0001")).Ok(HttpStatusCode.Created);
        Assert.Equal("IT-4", theirs["key"]!.GetValue<string>());

        // A deleted ticket is not handed back: the form raises a new one.
        await using (var db = Env.Db())
        {
            var issue = await db.Issues.SingleAsync(i => i.Number == 1, Ct);
            issue.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Ct);
        }
        var renewed = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("form-0001")).Ok(HttpStatusCode.Created);
        Assert.Equal("IT-5", renewed["key"]!.GetValue<string>());

        foreach (var bad in new[] { "short", "has spaces in it", new string('x', 65), "" })
            Assert.Equal("request_id", await FirstField(await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form(bad))));
        // Only the first rule an id breaks is named: three spaces are too short, and no more is said.
        var spaces = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("   "));
        var problems = (await spaces.Json())["error"]!["details"]!["fields"]!.AsArray();
        Assert.Equal("String should have at least 8 characters", Assert.Single(problems)!["problem"]!.GetValue<string>());
        var wrongCharacters = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("has spaces in it"));
        Assert.Equal("String should match pattern '^[A-Za-z0-9_-]+$'",
            Assert.Single((await wrongCharacters.Json())["error"]!["details"]!["fields"]!.AsArray())!["problem"]!.GetValue<string>());
        var tooLong = await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form(new string(' ', 65)));
        Assert.Equal("String should have at most 64 characters",
            Assert.Single((await tooLong.Json())["error"]!["details"]!["fields"]!.AsArray())!["problem"]!.GetValue<string>());
        // The shortest and the longest id, and every character an id may hold.
        await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form("abcd_-09")).Ok(HttpStatusCode.Created);
        await desk.RequesterApi.Post("/portal/desks/IT/tickets", Form(new string('Z', 64))).Ok(HttpStatusCode.Created);
    }

    [Fact]
    public async Task ARequestIdIsKeptForADayUnderThePersonsName()
    {
        var desk = await SetUp();
        var form = new { request_type_id = desk.TypeId, title = "Laptop is dead", request_id = "form-0001" };
        var first = await desk.RequesterApi.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created);

        var (options, database) = Planwise.Core.RateLimiter.ParseUrl(TestEnv.ValkeyUrl);
        await using var redis = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(options);
        var valkey = redis.GetDatabase(database);
        var key = $"once:ticket:{desk.Requester.Id}:form-0001";
        await using (var db = Env.Db())
            Assert.Equal((await db.Issues.SingleAsync(Ct)).Id.ToString(), (string?)await valkey.StringGetAsync(key));
        var left = (await valkey.KeyTimeToLiveAsync(key))!.Value.TotalSeconds;
        Assert.InRange(left, Tickets.RequestIdSeconds - 60, Tickets.RequestIdSeconds);

        // An id that points at another desk's ticket is not that ticket: a new one is raised.
        var hrLead = await MakeUser("hr@example.com", "Hari HR");
        await MakeProject("HR", new Dictionary<User, string> { [hrLead] = "admin" }, "People help");
        var hrApi = await As(hrLead);
        await hrApi.Patch("/projects/HR/service-desk", new { enabled = true }).Ok();
        var hrType = await hrApi.Post("/projects/HR/request-types", new { name = "Payslip" }).Ok(HttpStatusCode.Created);
        var onHr = await desk.RequesterApi.Post("/portal/desks/HR/tickets",
            new { request_type_id = hrType["id"]!.GetValue<string>(), title = "Payslip missing", request_id = "form-0001" }).Ok(HttpStatusCode.Created);
        Assert.Equal("HR-1", onHr["key"]!.GetValue<string>());
        // The id now points at the newer ticket, so the first desk's form raises a new one too.
        var back = await desk.RequesterApi.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created);
        Assert.Equal("IT-2", back["key"]!.GetValue<string>());
        Assert.Equal("IT-1", first["key"]!.GetValue<string>());

        // Something that is not an item id is ignored; once forgotten, the id is new again.
        await valkey.StringSetAsync(key, "not-an-id");
        Assert.Equal("IT-3", (await desk.RequesterApi.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created))["key"]!.GetValue<string>());
        await desk.RequesterApi.Post("/portal/desks/IT/tickets", form).Ok();
        await valkey.KeyDeleteAsync(key);
        Assert.Equal("IT-4", (await desk.RequesterApi.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created))["key"]!.GetValue<string>());
    }

    [Fact]
    public async Task WithoutValkeyARequestIdIsNotKeptAndTheTicketIsRaised()
    {
        var desk = await SetUp();
        // Nothing listens on this port: every Valkey call fails.
        var app = AppWith(new Dictionary<string, string?> { ["VALKEY_URL"] = "redis://127.0.0.1:9/0" });
        var api = await Env.SignInDirect(Client(app), desk.Requester);
        var form = new { request_type_id = desk.TypeId, title = "Laptop is dead", request_id = "form-0001" };
        var first = await api.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created);
        var second = await api.Post("/portal/desks/IT/tickets", form).Ok(HttpStatusCode.Created);
        Assert.Equal(["IT-1", "IT-2"], new[] { first, second }.Select(t => t["key"]!.GetValue<string>()));
    }

    /// <summary>The list says how many tickets there are, and every one can be reached page by page.</summary>
    [Fact]
    public async Task MyTicketsComeInPagesWithATotal()
    {
        var desk = await SetUp();
        for (var n = 1; n <= 5; n++) await Raise(desk, $"Ticket {n}");
        var api = desk.RequesterApi;

        var everything = await api.Get("/portal/tickets"); // as before: no parameters, the whole list
        Assert.Equal("5", Total(everything));
        var keys = Keys(await everything.Json());
        Assert.Equal(["IT-1", "IT-2", "IT-3", "IT-4", "IT-5"], keys.Order(StringComparer.Ordinal));

        var first = await api.Get("/portal/tickets?limit=2");
        var rest = await api.Get("/portal/tickets?limit=2&offset=2");
        var last = await api.Get("/portal/tickets?limit=2&offset=4");
        Assert.Equal(["5", "5"], new[] { Total(first), Total(last) });
        Assert.Equal(keys, [.. Keys(await first.Json()), .. Keys(await rest.Json()), .. Keys(await last.Json())]);
        Assert.Empty((await api.Get("/portal/tickets?offset=5").Ok()).AsArray());

        // The total follows the state filter, and counts only the person's own tickets.
        var closed = await api.Get("/portal/tickets?state=closed&limit=1");
        Assert.Empty((await closed.Json()).AsArray());
        Assert.Equal("0", Total(closed));
        await api.Post("/portal/tickets/IT-2/resolve").Ok();
        Assert.Equal("1", Total(await api.Get("/portal/tickets?state=closed&limit=1")));
        Assert.Equal("4", Total(await api.Get("/portal/tickets?state=open&limit=1")));
        Assert.Equal("5", Total(await api.Get("/portal/tickets?state=all&limit=1")));
        var other = await As(await MakeUser("other@example.com", accountType: "requester"));
        Assert.Equal("0", Total(await other.Get("/portal/tickets?state=all")));

        // An offset the database cannot hold is refused like any other bad one.
        foreach (var bad in new[] { "limit=0", "limit=501", "limit=x", "offset=-1", "offset=1000001", "offset=9223372036854775808", "offset=x" })
            Assert.Equal(bad.Split('=')[0], await FirstField(await api.Get($"/portal/tickets?{bad}")));
        Assert.Equal("5", Total(await api.Get("/portal/tickets?state=all&limit=500")));
        Assert.Empty((await api.Get("/portal/tickets?offset=1000000").Ok()).AsArray());
        // Every bad parameter is named in one answer.
        var all = await api.Get("/portal/tickets?state=bogus&limit=0&offset=-1");
        Assert.Equal(["state", "limit", "offset"],
            (await all.Json())["error"]!["details"]!["fields"]!.AsArray().Select(f => f!["field"]!.GetValue<string>()));
    }

    /// <summary>
    /// The list is in the order of what the requester can see: the last public activity, then
    /// the newest ticket. Page by page it is the same list.
    /// </summary>
    [Fact]
    public async Task InternalWorkDoesNotMoveATicketInTheRequestersList()
    {
        var desk = await SetUp();
        for (var n = 1; n <= 3; n++) await Raise(desk, $"Ticket {n}");
        var api = desk.RequesterApi;

        async Task<List<string>> Paged()
        {
            var keys = Keys(await api.Get("/portal/tickets").Ok());
            var oneByOne = new List<string>();
            for (var n = 0; n < 3; n++) oneByOne.Add(Keys(await api.Get($"/portal/tickets?limit=1&offset={n}").Ok())[0]);
            Assert.Equal(keys, oneByOne);
            return keys;
        }

        Assert.Equal(["IT-3", "IT-2", "IT-1"], await Paged());
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "Ask finance first", is_internal = true }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Patch("/issues/IT-1", new { priority = 1 }).Ok();
        Assert.Equal(["IT-3", "IT-2", "IT-1"], await Paged());
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "On it." }).Ok(HttpStatusCode.Created);
        Assert.Equal(["IT-1", "IT-3", "IT-2"], await Paged());
    }

    /// <summary>With the same last public activity the newer ticket comes first, then the higher item id.</summary>
    [Fact]
    public async Task TicketsWithTheSameActivityKeepOneOrder()
    {
        var desk = await SetUp();
        for (var n = 1; n <= 3; n++) await Raise(desk, $"Ticket {n}");
        var moment = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        List<Guid> ids;
        await using (var db = Env.Db())
        {
            var tickets = await db.Tickets.ToListAsync(Ct);
            foreach (var ticket in tickets) ticket.LastPublicActivityAt = moment;
            // IT-1 and IT-2 were also raised at the same moment; IT-3 a second later.
            var (first, _) = await Row(db, 1);
            var (second, _) = await Row(db, 2);
            var (third, _) = await Row(db, 3);
            first.CreatedAt = second.CreatedAt = moment;
            third.CreatedAt = moment.AddSeconds(1);
            await db.SaveChangesAsync(Ct);
            // The database's order of the two tied item ids, highest first.
            ids = await db.Issues.Where(i => i.Number < 3).OrderByDescending(i => i.Id).Select(i => i.Id).ToListAsync(Ct);
        }
        await using var check = Env.Db();
        var numbers = new List<string> { "IT-3" };
        foreach (var id in ids) numbers.Add($"IT-{(await check.Issues.SingleAsync(i => i.Id == id, Ct)).Number}");
        Assert.Equal(numbers, Keys(await desk.RequesterApi.Get("/portal/tickets").Ok()));
        Assert.Equal(numbers[1], Keys(await desk.RequesterApi.Get("/portal/tickets?limit=1&offset=1").Ok())[0]);
    }

    /// <summary>The same order as a board move, so a requester and an agent never wait on each other.</summary>
    [Fact]
    public async Task ResolvingLocksTheProjectBeforeTheTicket()
    {
        var desk = await SetUp();
        await Raise(desk);
        var (response, commands) = await _sql.Record(() => desk.RequesterApi.Post("/portal/tickets/IT-1/resolve"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Json())["resolved"]!.GetValue<bool>());
        Assert.Equal(["projects", "issues"], SqlLog.Locked(commands).Take(2));
    }

    /// <summary>
    /// The hourly task must not read every stale ticket for ever: a target missed more than a
    /// week ago was alerted then, one missed this week is alerted now.
    /// </summary>
    [Fact]
    public async Task SlaAlertsLeaveLongMissedTargetsAlone()
    {
        var desk = await SetUp();
        await Raise(desk, "Old");
        await Raise(desk, "New");
        var now = DateTime.UtcNow;
        await using (var db = Env.Db())
        {
            var (old, _) = await Row(db, 1);
            var (@new, _) = await Row(db, 2);
            old.FirstResponseDueAt = now.AddDays(-30);
            old.ResolutionDueAt = now.AddDays(-29);
            @new.FirstResponseDueAt = now.AddDays(-30); // long ago, already alerted
            @new.ResolutionDueAt = now.AddHours(-2);
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = Env.Db())
        {
            var result = await Tickets.SlaBreachAlertsAsync(db, Env.Settings);
            Assert.Equal(1, result["tickets"]!.GetValue<int>());
            Assert.Equal(1, result["notified"]!.GetValue<int>());
        }
        await using var check = Env.Db();
        var note = await check.Notifications.SingleAsync(n => n.Kind == "sla_breached", Ct);
        Assert.Equal("New", note.Payload["issue_title"]!.GetValue<string>());
        Assert.Equal("resolution", note.Payload["target"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheAlertWindowIsSevenDays()
    {
        var desk = await SetUp();
        await Raise(desk, "Just inside");
        await Raise(desk, "Just outside");
        var now = DateTime.UtcNow;
        await using (var db = Env.Db())
        {
            var (inside, _) = await Row(db, 1);
            var (outside, _) = await Row(db, 2);
            inside.FirstResponseDueAt = now.AddDays(-Tickets.SlaAlertDays).AddMinutes(5);
            inside.ResolutionDueAt = now.AddDays(1);
            outside.FirstResponseDueAt = now.AddDays(-Tickets.SlaAlertDays).AddMinutes(-5);
            outside.ResolutionDueAt = now.AddDays(1);
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = Env.Db())
        {
            var result = await Tickets.SlaBreachAlertsAsync(db, Env.Settings);
            Assert.Equal(1, result["tickets"]!.GetValue<int>());
            Assert.Equal(1, result["notified"]!.GetValue<int>());
        }
        await using var check = Env.Db();
        var note = await check.Notifications.SingleAsync(n => n.Kind == "sla_breached", Ct);
        Assert.Equal("Just inside", note.Payload["issue_title"]!.GetValue<string>());
        Assert.Equal("first_response", note.Payload["target"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheAlertTaskReadsADesksAdminsOnce()
    {
        var desk = await SetUp();
        for (var n = 1; n <= 4; n++) await Raise(desk, $"Ticket {n}");
        var now = DateTime.UtcNow;
        await using (var db = Env.Db())
        {
            foreach (var ticket in await db.Tickets.ToListAsync(Ct)) ticket.FirstResponseDueAt = now.AddMinutes(-5);
            // One of the four has an assignee: the admins are not needed for it.
            (await db.Issues.SingleAsync(i => i.Number == 4, Ct)).AssigneeId = desk.Agent.Id;
            await db.SaveChangesAsync(Ct);
        }
        var options = new DbContextOptionsBuilder<PlanwiseDb>();
        PlanwiseDb.Configure(options, Env.Settings.AppConnectionString);
        options.AddInterceptors(_sql);
        await using var recorded = new PlanwiseDb(options.Options);
        var (result, commands) = await _sql.Record(async () => await Tickets.SlaBreachAlertsAsync(recorded, Env.Settings));
        Assert.Equal(4, result["tickets"]!.GetValue<int>());
        Assert.Equal(4, result["notified"]!.GetValue<int>());
        // The other statements on project_members are the notification's own membership checks.
        Assert.Single(commands, c => c.Sql.Contains("project_members", StringComparison.Ordinal) && c.Sql.Contains("'admin'", StringComparison.Ordinal));
        await using var check = Env.Db();
        var notes = await check.Notifications.Where(n => n.Kind == "sla_breached").ToListAsync(Ct);
        Assert.Equal(3, notes.Count(n => n.UserId == desk.Admin.Id));
        Assert.Equal(1, notes.Count(n => n.UserId == desk.Agent.Id));
    }

    /// <summary>
    /// An internal note or an agent's edit must not move the time the requester sees: it would
    /// tell them that, and when, the desk is talking about their ticket.
    /// </summary>
    [Fact]
    public async Task InternalWorkDoesNotShowInTheRequesterTimes()
    {
        var desk = await SetUp();
        await Raise(desk);
        var before = (await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok())["updated_at"]!.GetValue<string>();
        var listed = (await desk.RequesterApi.Get("/portal/tickets").Ok())[0]!["updated_at"]!.GetValue<string>();
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "Looks like a scam", is_internal = true }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Patch("/issues/IT-1", new { priority = 1 }).Ok();
        Assert.Equal(before, (await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok())["updated_at"]!.GetValue<string>());
        Assert.Equal(listed, (await desk.RequesterApi.Get("/portal/tickets").Ok())[0]!["updated_at"]!.GetValue<string>());
        // A public reply does move it.
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "On it." }).Ok(HttpStatusCode.Created);
        var after = (await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok())["updated_at"]!.GetValue<string>();
        Assert.True(DateTimeOffset.Parse(after) > DateTimeOffset.Parse(before));
        Assert.Equal(after, (await desk.RequesterApi.Get("/portal/tickets").Ok())[0]!["updated_at"]!.GetValue<string>());
        await using var db = Env.Db();
        var ticket = await db.Tickets.SingleAsync(Ct);
        Assert.Equal(ticket.LastPublicActivityAt, DateTimeOffset.Parse(after).UtcDateTime);
    }

    private static string QueueCursor(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"[\"queue\", {json}]")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task AMadeUpQueueCursorIsRefused()
    {
        var desk = await SetUp();
        await Raise(desk);
        foreach (var value in new[] { "1000000000000000000000000000000", "-1", "\"5\"", "true", "null", "1000001", "5.5", "[5]" })
            Assert.Equal("cursor", await FirstField(await desk.AgentApi.Get($"/projects/IT/queue?cursor={QueueCursor(value)}")));
        foreach (var cursor in new[] { "!!!", "e30", QueueCursor("5, 6"), Convert.ToBase64String("[\"other\", 5]"u8).TrimEnd('='), new string('A', 201) })
            Assert.Equal("cursor", await FirstField(await desk.AgentApi.Get($"/projects/IT/queue?cursor={cursor}")));
        var far = await desk.AgentApi.Get($"/projects/IT/queue?cursor={QueueCursor("50")}").Ok();
        Assert.Empty(far["items"]!.AsArray());
        Assert.Empty((await desk.AgentApi.Get($"/projects/IT/queue?cursor={QueueCursor("1000000")}").Ok())["items"]!.AsArray());
        Assert.Single((await desk.AgentApi.Get($"/projects/IT/queue?cursor={QueueCursor("0")}").Ok())["items"]!.AsArray());
    }

    [Fact]
    public async Task TheQueueCountsEveryViewInOneStatement()
    {
        var desk = await SetUp(firstResponseHours: 4, resolutionHours: 48);
        foreach (var title in new[] { "First", "Second", "Third", "Fourth" }) await Raise(desk, title);
        await using (var db = Env.Db())
        {
            var (second, _) = await Row(db, 2);
            second.ResolutionDueAt = DateTime.UtcNow.AddHours(-1);
            var (third, thirdIssue) = await Row(db, 3);
            thirdIssue.AssigneeId = desk.Agent.Id;
            third.WaitingOn = "requester";
            // A resolved ticket is in no count, whatever else is true of it.
            var (_, fourthIssue) = await Row(db, 4);
            fourthIssue.AssigneeId = desk.Agent.Id;
            await db.SaveChangesAsync(Ct);
        }
        var done = (await Factories.Statuses(Env, desk.Project))["Done"];
        await desk.AgentApi.Patch("/issues/IT-4", new { status_id = done.Id }).Ok();

        var (answer, commands) = await _sql.Record(() => desk.AgentApi.Get("/projects/IT/queue").Ok());
        var expected = new Dictionary<string, int> { ["open"] = 3, ["unassigned"] = 2, ["mine"] = 1, ["breached"] = 1, ["waiting_on_requester"] = 1 };
        static Dictionary<string, int> Counts(JsonNode queue) => queue["counts"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<int>());
        Assert.Equal(expected, Counts(answer));
        Assert.Equal(expected.Keys, answer["counts"]!.AsObject().Select(kv => kv.Key));
        var counting = commands.Where(c => c.Sql.Contains("count(*)", StringComparison.OrdinalIgnoreCase) && c.Sql.Contains("FROM tickets", StringComparison.Ordinal)).ToList();
        var one = Assert.Single(counting);
        Assert.Equal(5, one.Sql.Split("FILTER (WHERE").Length - 1);
        // The counts are of the desk, not of the view that is open.
        foreach (var view in new[] { "mine", "breached", "resolved" })
            Assert.Equal(expected, Counts(await desk.AgentApi.Get($"/projects/IT/queue?view={view}").Ok()));
        var filtered = await desk.AgentApi.Get($"/projects/IT/queue?request_type_id={Guid.NewGuid()}").Ok();
        Assert.Equal(expected.Keys.ToDictionary(k => k, _ => 0), Counts(filtered));
    }

    /// <summary>The cursor and the client filter are checked with the other parameters, in the route's order.</summary>
    [Fact]
    public async Task TheQueueNamesEveryBadParameter()
    {
        var desk = await SetUp();
        var response = await desk.AgentApi.Get($"/projects/IT/queue?view=bogus&request_type_id=x&cursor={new string('A', 201)}&limit=0&client_id={new string('c', 101)}&level=L9");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(["view", "request_type_id", "cursor", "limit", "client_id", "level"],
            (await response.Json())["error"]!["details"]!["fields"]!.AsArray().Select(f => f!["field"]!.GetValue<string>()));
        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get("/projects/IT/queue?client_id=x")));
    }

    [Fact]
    public async Task ARequesterReplyTellsTheAssigneeAndEveryoneWhoWroteOnTheTicket()
    {
        // docs/ticketing.md, lifecycle 3. An internal note counts as writing on the ticket.
        // Someone who only follows it is not told, and a ticket with no assignee on which
        // nobody from the desk has written tells no one.
        var desk = await SetUp();
        await Raise(desk);

        async Task<List<Guid>> ToldByAReply()
        {
            await using (var db = Env.Db()) await db.Notifications.ExecuteDeleteAsync(Ct);
            await desk.RequesterApi.Post("/portal/tickets/IT-1/comments", new { body = "Any news?" }).Ok(HttpStatusCode.Created);
            await using var check = Env.Db();
            var notes = await check.Notifications.ToListAsync(Ct);
            Assert.All(notes, note => Assert.Equal("commented", note.Kind));
            return [.. notes.Select(note => note.UserId).Order()];
        }

        Assert.Empty(await ToldByAReply()); // no assignee, and only the requester has written

        await desk.AdminApi.Post("/issues/IT-1/follow").Ok();
        Assert.Empty(await ToldByAReply()); // following is for status changes

        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "Ask for the asset tag", is_internal = true }).Ok(HttpStatusCode.Created);
        Assert.Equal([desk.Agent.Id], await ToldByAReply());

        await using (var db = Env.Db())
        {
            await db.Issues.ExecuteUpdateAsync(s => s.SetProperty(i => i.AssigneeId, desk.Admin.Id), Ct);
        }
        Assert.Equal(new[] { desk.Admin.Id, desk.Agent.Id }.Order(), await ToldByAReply());
    }
}
