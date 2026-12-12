using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// Where the help desk meets the rest of Planwise (tests/test_helpdesk_interplay.py): requester
/// accounts and the newer staff areas (calendar, activity log, AI access), internal notes in
/// everything that lists or exports activity, and ticket time next to time of day and approvals.
/// </summary>
public partial class SupportOperationsTests
{
    private const string Secret = "zebra-crossing-4471";
    private const string Public = "heron-lake-9028";

    /// <summary>A ticket with one internal note and one public reply from the agent.</summary>
    private async Task Talk(Desk desk)
    {
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = $"Internal: {Secret}", is_internal = true }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = $"Reply: {Public}" }).Ok(HttpStatusCode.Created);
    }

    [Fact]
    public async Task RequestersAreKeptOutOfReportsCalendarActivityAndAi()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var planned = await desk.AgentApi.Post("/projects/IT/events", new { title = "Patch night", on_date = Iso(today) }).Ok(HttpStatusCode.Created);
        (HttpMethod Method, string Path)[] calls =
        [
            (HttpMethod.Get, "/reports/projects"),
            (HttpMethod.Get, "/reports/projects.csv"),
            (HttpMethod.Get, "/reports/time"),
            (HttpMethod.Get, "/reports/time.csv"),
            (HttpMethod.Get, "/projects/IT/reports/status"),
            (HttpMethod.Get, "/projects/IT/reports/status.csv"),
            (HttpMethod.Get, "/projects/IT/export.csv"),
            (HttpMethod.Get, "/support/overview"),
            (HttpMethod.Get, "/support/sla-report"),
            (HttpMethod.Get, "/support/desks"),
            (HttpMethod.Get, "/support/client-tickets?client_id=none"),
            (HttpMethod.Get, "/support/time-report?from=2026-01-01&to=2026-01-07"),
            (HttpMethod.Get, "/calendar"),
            (HttpMethod.Get, "/calendar/events"),
            (HttpMethod.Post, "/projects/IT/events"),
            (HttpMethod.Patch, $"/projects/IT/events/{Id(planned)}"),
            (HttpMethod.Delete, $"/projects/IT/events/{Id(planned)}"),
            (HttpMethod.Get, "/projects/IT/meetings"),
            (HttpMethod.Post, "/projects/IT/meetings"),
            (HttpMethod.Post, "/issues/IT-1/ai/description"),
            (HttpMethod.Post, "/issues/IT-1/ai/subtasks"),
            (HttpMethod.Get, "/issues/IT-1/time-logs"),
            (HttpMethod.Post, "/issues/IT-1/time-logs"),
            (HttpMethod.Get, "/approvals"),
            (HttpMethod.Get, "/admin/activity"),
            (HttpMethod.Get, "/admin/activity.csv"),
            (HttpMethod.Get, "/admin/activity.xlsx"),
            (HttpMethod.Get, "/admin/integrations"),
            (HttpMethod.Get, "/admin/clients"),
        ];
        foreach (var (method, path) in calls)
        {
            var response = await desk.RequesterApi.Send(method, path, method == HttpMethod.Get || method == HttpMethod.Delete ? null : new { });
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
            Assert.Equal("forbidden", await response.ErrorCode());
        }
        // Their own ticket is still theirs, and the sign-in says there is no AI for them.
        Assert.Equal("IT-1", (string?)(await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok())["key"]);
        var me = await desk.RequesterApi.Get("/auth/me").Ok();
        Assert.Equal("requester", (string?)me["user"]!["account_type"]);
        Assert.Equal("""{"access":false,"ai_ready":false,"meetings_ready":false}""", me["ai"]!.ToJsonString());
    }

    [Fact]
    public async Task InternalNotesStayOutOfTheActivityLogReportsAndDownloads()
    {
        var desk = await SetUp();
        await Talk(desk);
        var day = Iso(Env.Settings.Today());
        await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 1, log_date = day }).Ok(HttpStatusCode.Created);

        // The agent sees both; the requester sees only the reply.
        var staffView = (await desk.AgentApi.Get("/issues/IT-1/comments").Ok()).ToJsonString();
        Assert.Contains(Secret, staffView);
        Assert.Contains(Public, staffView);
        var portalView = (await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok()).ToJsonString();
        Assert.Contains(Public, portalView);
        Assert.DoesNotContain(Secret, portalView);
        Assert.DoesNotContain(Secret, (await desk.RequesterApi.Get("/notifications").Ok()).ToJsonString());

        // The activity log says a comment was made, never what it said: on screen and in files.
        var log = await desk.BossApi.Get("/admin/activity").Ok();
        Assert.Equal(2, log["entries"]!.AsArray().Count(e => (string?)e!["what"] == "Commented"));
        Assert.DoesNotContain(Secret, log.ToJsonString());
        Assert.DoesNotContain(Public, log.ToJsonString());
        var asCsv = await (await desk.BossApi.Get("/admin/activity.csv").Expect(HttpStatusCode.OK)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("Commented", asCsv);
        Assert.DoesNotContain(Secret, asCsv);
        var asXlsx = await (await desk.BossApi.Get("/admin/activity.xlsx").Expect(HttpStatusCode.OK)).Content.ReadAsByteArrayAsync(Ct);
        var sheets = new StringBuilder();
        using (var book = new ZipArchive(new MemoryStream(asXlsx)))
        {
            foreach (var entry in book.Entries)
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                sheets.Append(await reader.ReadToEndAsync(Ct));
            }
        }
        Assert.Contains("Commented", sheets.ToString());
        Assert.DoesNotContain(Secret, sheets.ToString());

        // Reports and exports carry tasks, people and hours, not the conversation.
        foreach (var path in new[]
                 {
                     "/reports/projects", "/reports/projects.csv", "/reports/time", "/reports/time.csv",
                     "/projects/IT/reports/status", "/projects/IT/reports/status.csv",
                     "/projects/IT/export.csv", "/admin/export.csv", "/projects/IT/stats", "/support/overview",
                     "/support/sla-report", "/support/desks", "/support/client-tickets?client_id=none",
                     $"/support/time-report?from={day}&to={day}",
                 })
        {
            var response = await desk.BossApi.Get(path).Expect(HttpStatusCode.OK);
            Assert.DoesNotContain(Secret, await response.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task AiDraftsOnATicketDoNotSendTheConversation()
    {
        var desk = await SetUp();
        await Talk(desk);
        var outside = new FakeOutside
        {
            Handler = _ => FakeOutside.Answer(200, JsonNode.Parse(
                """{"choices": [{"message": {"content": "## Goal\nFix it."}, "finish_reason": "stop"}], "usage": {"prompt_tokens": 10, "completion_tokens": 5}}""")),
        };
        using var installed = outside.Install();
        await desk.BossApi.Put("/admin/integrations/ai", new { provider = "xai", model = "grok", api_key = FakeOutside.AiKey }).Ok();
        // The agent has no AI access until an admin gives it.
        await desk.AgentApi.Post("/issues/IT-1/ai/description").Expect(HttpStatusCode.Forbidden);
        await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { ai_access = true }).Ok();

        var drafted = await (await As(desk.Agent)).Post("/issues/IT-1/ai/description").Ok();
        Assert.Equal("""{"text":"## Goal\nFix it."}""", drafted.ToJsonString());
        var sent = Assert.Single(outside.Calls);
        Assert.Contains("Screen flickers", sent.Text); // the ticket's title is what the draft is about
        Assert.DoesNotContain(Secret, sent.Text);
        Assert.DoesNotContain(Public, sent.Text);
    }

    [Fact]
    public async Task RequesterAccountsCannotHaveAiAccess()
    {
        var desk = await SetUp();
        var refused = await desk.BossApi.Patch($"/admin/users/{desk.Requester.Id}", new { ai_access = true });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("ai_access", await FirstField(refused));
        var both = await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { account_type = "requester", ai_access = true });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, both.StatusCode);
        Assert.Equal("ai_access", await FirstField(both));
        await using (var db = Env.Db())
            Assert.Equal("staff", (await db.Users.SingleAsync(u => u.Id == desk.Agent.Id, Ct)).AccountType);

        // Staff with AI access who become requesters lose it, and the audit trail says so.
        await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { ai_access = true }).Ok();
        var changed = await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { account_type = "requester" }).Ok();
        Assert.Equal("requester", (string?)changed["account_type"]);
        Assert.False((bool)changed["ai_access"]!);
        await using (var db = Env.Db())
        {
            var actions = await db.AuditEvents.Where(e => e.TargetId == desk.Agent.Id).Select(e => e.Action).ToListAsync(Ct);
            Assert.Equal(1, actions.Count(a => a == "user.ai_access_granted"));
            Assert.Equal(1, actions.Count(a => a == "user.ai_access_removed"));
            Assert.Contains("user.account_type_changed", actions);
        }
        // Making them staff again does not bring it back.
        var again = await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { account_type = "staff" }).Ok();
        Assert.False((bool)again["ai_access"]!);
        await desk.BossApi.Patch($"/admin/users/{desk.Agent.Id}", new { ai_access = true }).Ok();
    }

    [Fact]
    public async Task RejectedTimeIsLeftOutOfTicketHoursAndTheSupportTimeReport()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        var day = Iso(Env.Settings.Today());
        var kept = await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 1.5, log_date = day }).Ok(HttpStatusCode.Created);
        var wrong = await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 4, log_date = day }).Ok(HttpStatusCode.Created);
        var report = $"/support/time-report?from={day}&to={day}";
        async Task<double> TicketHours() => (await desk.AgentApi.Get("/issues/IT-1").Ok())["ticket"]!["logged_hours"]!.GetValue<double>();
        Assert.Equal(5.5, await TicketHours());
        Assert.Equal(5.5, (await desk.BossApi.Get(report).Ok())["totals"]!["support_hours"]!.GetValue<double>());

        await desk.AdminApi.Post($"/projects/IT/time-logs/{Id(wrong)}/reject").Ok();
        Assert.Equal(1.5, await TicketHours());
        var queue = await desk.AgentApi.Get("/projects/IT/queue").Ok();
        Assert.Equal(1.5, queue["items"]![0]!["ticket"]!["logged_hours"]!.GetValue<double>());
        var totals = (await desk.BossApi.Get(report).Ok())["totals"]!;
        Assert.Equal(1.5, totals["support_hours"]!.GetValue<double>());
        Assert.Equal(0.0, totals["implementation_hours"]!.GetValue<double>());
        Assert.Equal(1.5, totals["total_hours"]!.GetValue<double>());
        // Approved time counts like time nobody has looked at yet.
        await desk.AdminApi.Post($"/projects/IT/time-logs/{Id(kept)}/approve").Ok();
        Assert.Equal(1.5, await TicketHours());
        Assert.Equal(1.5, (await desk.BossApi.Get(report).Ok())["totals"]!["support_hours"]!.GetValue<double>());
    }

    [Fact]
    public async Task TimeLoggedWithATimeOfDayCountsOnTheTicketAndInBothTimeReports()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id }).Ok();
        var day = Iso(Env.Settings.Today());
        // Hours worked out from the times, as the ticket panel's quick form sends them.
        var log = await desk.AgentApi.Post("/issues/IT-1/time-logs", new JsonObject
        {
            ["hours"] = null, ["log_date"] = day, ["start_time"] = "09:15", ["end_time"] = "10:45", ["note"] = "On the phone with Asha",
        }).Ok(HttpStatusCode.Created);
        Assert.Equal(1.5, log["hours"]!.GetValue<double>());
        Assert.Equal("09:15", (string?)log["start_time"]);
        await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 0.5, log_date = day }).Ok(HttpStatusCode.Created);

        Assert.Equal(2.0, (await desk.AgentApi.Get("/issues/IT-1").Ok())["ticket"]!["logged_hours"]!.GetValue<double>());
        var support = await desk.BossApi.Get($"/support/time-report?from={day}&to={day}").Ok();
        Assert.Equal(2.0, support["totals"]!["support_hours"]!.GetValue<double>());
        Assert.Equal(0.0, support["totals"]!["implementation_hours"]!.GetValue<double>());
        Assert.Equal(2.0, support["totals"]!["total_hours"]!.GetValue<double>());
        var row = Assert.Single(support["rows"]!.AsArray())!;
        Assert.Equal("Acme", (string?)row["client"]!["name"]);
        Assert.Equal("support", (string?)row["kind"]);
        Assert.Equal(2.0, row["hours"]!.GetValue<double>());

        // The Reports area's time report is its own page at its own address, and agrees.
        var reports = (JsonObject)await desk.BossApi.Get($"/reports/time?start_date={day}&end_date={day}").Ok();
        Assert.True(reports.ContainsKey("tables"));
        Assert.False(reports.ContainsKey("totals"));
        var people = reports["tables"]!.AsArray().Single(t => (string?)t!["id"] == "people")!["rows"]!.AsArray();
        Assert.Equal([("Agent Smith", 2.0)], people.Select(r => ((string)r!["person"]!, r["logged"]!.GetValue<double>())));
        var entries = reports["tables"]!.AsArray().Single(t => (string?)t!["id"] == "entries")!["rows"]!.AsArray();
        Assert.Equal([0.5, 1.5], entries.Select(r => r!["hours"]!.GetValue<double>()).Order());
        Assert.Contains(entries, r => ((string?)r!["work_time"] ?? "").Contains("09:15"));
    }

    [Fact]
    public async Task TheActivityLogNamesTicketChanges()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id, level = "L2" }).Ok();
        await desk.RequesterApi.Post("/portal/tickets/IT-1/resolve").Ok();
        await desk.RequesterApi.Put("/portal/tickets/IT-1/rating", new { satisfaction = 4 }).Ok();

        var entries = (await desk.BossApi.Get("/admin/activity?project=IT").Ok())["entries"]!.AsArray();
        var whats = entries.Select(e => (string?)e!["what"]).ToList();
        Assert.Contains("Changed the client from none to Acme", whats);
        Assert.Contains("Changed the support level from L1 to L2", whats);
        Assert.Contains("Changed the satisfaction rating from none to 4", whats);
        // What the requester did in the portal is in the log under their name.
        var byRequester = entries.Where(e => (string?)e!["actor"]?["id"] == desk.Requester.Id.ToString()).Select(e => (string?)e!["what"]);
        Assert.Contains("Created the item", byRequester);
        var history = (await desk.AgentApi.Get("/issues/IT-1/history").Ok()).AsArray();
        Assert.Superset(new HashSet<string?> { "client", "level", "satisfaction" }, history.Select(e => (string?)e!["field"]).ToHashSet());
    }

    [Fact]
    public async Task CalendarRemindersGoToTheTeamAndNeverToRequesters()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        // A requester can't be put on the project, so nothing on its calendar reaches them.
        var added = await desk.AdminApi.Put($"/projects/IT/members/{desk.Requester.Id}", new { role = "member" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, added.StatusCode);
        var reminder = await desk.AgentApi.Post("/projects/IT/events", new
        {
            kind = "reminder",
            title = "Patch the print server",
            on_date = Iso(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)),
        }).Ok(HttpStatusCode.Created);
        await using (var db = Env.Db())
        {
            var row = await db.CalendarEvents.SingleAsync(e => e.Id == Guid.Parse(Id(reminder)), Ct);
            row.RemindAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync(Ct);
            var members = (await db.ProjectMembers.Where(m => m.ProjectId == desk.Project.Id).Select(m => m.UserId).ToListAsync(Ct)).ToHashSet();
            var sent = await CalendarEvents.SendRemindersAsync(db, Env.Settings);
            Assert.Equal(1, (int)sent["reminders"]!);
            Assert.Equal(members.Count, (int)sent["notifications"]!);
            var reminded = (await db.Notifications.Where(n => n.Kind == "calendar_reminder").Select(n => n.UserId).ToListAsync(Ct)).ToHashSet();
            Assert.Equal(members, reminded);
            Assert.DoesNotContain(desk.Requester.Id, reminded);
        }
        var bell = await desk.RequesterApi.Get("/notifications").Ok();
        Assert.DoesNotContain("calendar_reminder", bell["items"]!.AsArray().Select(n => (string?)n!["kind"]));
    }

    [Fact]
    public async Task RequestersStayOutOfStaffPickers()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        // The requester raised IT-1, so they are its reporter, but no picker lists them as one of the team.
        var members = await desk.AgentApi.Get("/projects/IT/members").Ok();
        Assert.DoesNotContain(desk.Requester.Id.ToString(), members.ToJsonString());
        Assert.DoesNotContain("Asha Asker", (await desk.BossApi.Get("/projects/IT/stats").Ok()).ToJsonString());
    }
}
