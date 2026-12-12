using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

public class SlaStateTests
{
    private static readonly DateTime Created = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void NoTargetIsNone() => Assert.Equal("none", Tickets.SlaState(Created, null, null, Created.AddHours(1)));

    [Fact]
    public void StatesFollowTheClock()
    {
        var due = Created.AddHours(8);
        Assert.Equal("on_track", Tickets.SlaState(Created, due, null, Created.AddHours(5)));
        Assert.Equal("at_risk", Tickets.SlaState(Created, due, null, Created.AddHours(7)));
        Assert.Equal("breached", Tickets.SlaState(Created, due, null, Created.AddHours(9)));
        Assert.Equal("met", Tickets.SlaState(Created, due, Created.AddHours(2), Created.AddHours(9)));
        Assert.Equal("missed", Tickets.SlaState(Created, due, Created.AddHours(10), Created.AddHours(11)));
    }
}

public partial class TicketingTests(TestEnv env) : ApiTest(env)
{
    private sealed record Desk(User Admin, User Agent, User Requester, Project Project, Guid TypeId, Api AdminApi, Api AgentApi, Api RequesterApi);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The API of these tests notes its SQL statements for the tests that are about them.
    private readonly SqlLog _sql = new();
    private Microsoft.AspNetCore.Builder.WebApplication? _api;

    private Microsoft.AspNetCore.Builder.WebApplication RecordedApp => _api ??= _sql.App(Env);

    public override async ValueTask DisposeAsync()
    {
        if (_api is not null) await _api.DisposeAsync();
        await base.DisposeAsync();
    }

    private async Task<Api> As(User user) => await Env.SignInDirect(Client(RecordedApp), user);

    private async Task<Desk> SetUp(int? firstResponseHours = 4, int? resolutionHours = 24)
    {
        var admin = await MakeUser("lead@example.com", "Desk Lead");
        var agent = await MakeUser("agent@example.com", "Agent Smith");
        var requester = await MakeUser("asker@example.com", "Asha Asker", accountType: "requester");
        var project = await MakeProject("IT", new Dictionary<User, string> { [admin] = "admin", [agent] = "member" }, "IT help");
        var adminApi = await As(admin);
        await adminApi.Patch("/projects/IT/service-desk", new { enabled = true, portal_intro = "We fix **laptops**." }).Ok();
        var type = await adminApi.Post("/projects/IT/request-types", new
        {
            name = "Laptop problem",
            description = "Hardware or software",
            form_hint = "Tell us the **asset tag**.",
            default_priority = 2,
            first_response_hours = firstResponseHours,
            resolution_hours = resolutionHours,
        }).Ok(HttpStatusCode.Created);
        return new Desk(admin, agent, requester, project, Guid.Parse(type["id"]!.GetValue<string>()), adminApi, await As(agent), await As(requester));
    }

    private static async Task<JsonNode> Raise(Desk desk, string title = "Screen flickers", string description = "Since Monday")
        => await desk.RequesterApi.Post("/portal/desks/IT/tickets", new { request_type_id = desk.TypeId, title, description }).Ok(HttpStatusCode.Created);

    [Fact]
    public async Task DesksListOnlyEnabledDesksWithActiveTypes()
    {
        var desk = await SetUp();
        await MakeProject("HR");
        var desks = await desk.RequesterApi.Get("/portal/desks").Ok();
        var only = Assert.Single(desks.AsArray());
        Assert.Equal("IT", only!["key"]!.GetValue<string>());
        Assert.Contains("<strong>laptops</strong>", only["portal_intro_html"]!.GetValue<string>());
        Assert.Equal("Laptop problem", only["request_types"]![0]!["name"]!.GetValue<string>());

        await desk.AdminApi.Delete($"/projects/IT/request-types/{desk.TypeId}").Expect(HttpStatusCode.NoContent);
        Assert.Empty((await desk.RequesterApi.Get("/portal/desks").Ok()).AsArray());
    }

    [Fact]
    public async Task RequesterAccountsOnlyReachThePortal()
    {
        var desk = await SetUp();
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.RequesterApi.Get("/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.RequesterApi.Get("/projects/IT/queue")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await desk.RequesterApi.Get("/portal/tickets")).StatusCode);
    }

    [Fact]
    public async Task RaisingATicketCreatesAnIssueWithSlaTargets()
    {
        var desk = await SetUp();
        var ticket = await Raise(desk);
        Assert.Equal("IT-1", ticket["key"]!.GetValue<string>());
        Assert.Equal("agent", ticket["waiting_on"]!.GetValue<string>());
        Assert.Equal("todo", ticket["status"]!["category"]!.GetValue<string>());
        Assert.Equal("Laptop problem", ticket["request_type"]!["name"]!.GetValue<string>());
        Assert.False(ticket["resolved"]!.GetValue<bool>());

        var issue = await desk.AgentApi.Get("/issues/IT-1").Ok();
        Assert.Equal(2, issue["priority"]!.GetValue<int>());
        Assert.Equal(desk.Requester.Id.ToString(), issue["reporter"]!["id"]!.GetValue<string>());
        var info = issue["ticket"]!;
        Assert.Equal("asker@example.com", info["requester"]!["email"]!.GetValue<string>());
        Assert.Equal("on_track", info["first_response"]!["state"]!.GetValue<string>());
        Assert.Equal("on_track", info["resolution"]!["state"]!.GetValue<string>());

        // Nobody is the default assignee, so the desk admin hears about it.
        await using var db = Env.Db();
        var note = await db.Notifications.SingleAsync(n => n.Kind == "ticket_created", Ct);
        Assert.Equal(desk.Admin.Id, note.UserId);
    }

    [Fact]
    public async Task TicketInputIsValidated()
    {
        var desk = await SetUp();
        var wrongType = await desk.RequesterApi.Post("/portal/desks/IT/tickets", new { request_type_id = Guid.NewGuid(), title = "x" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongType.StatusCode);
        var noTitle = await desk.RequesterApi.Post("/portal/desks/IT/tickets", new { request_type_id = desk.TypeId, title = "  " });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noTitle.StatusCode);
        var notADesk = await desk.RequesterApi.Post("/portal/desks/NOPE/tickets", new { request_type_id = desk.TypeId, title = "x" });
        Assert.Equal(HttpStatusCode.NotFound, notADesk.StatusCode);
    }

    [Fact]
    public async Task PeopleSeeOnlyTheirOwnTickets()
    {
        var desk = await SetUp();
        await Raise(desk);
        var other = await MakeUser("other@example.com", accountType: "requester");
        var otherApi = await As(other);
        Assert.Equal(HttpStatusCode.NotFound, (await otherApi.Get("/portal/tickets/IT-1")).StatusCode);
        Assert.Empty((await otherApi.Get("/portal/tickets?state=all").Ok()).AsArray());
        Assert.Single((await desk.RequesterApi.Get("/portal/tickets").Ok()).AsArray());
    }

    [Fact]
    public async Task InternalNotesStayOutOfThePortal()
    {
        var desk = await SetUp();
        await Raise(desk);
        await using (var db = Env.Db())
        {
            var issue = await db.Issues.SingleAsync(Ct);
            db.Comments.Add(new Comment { IssueId = issue.Id, AuthorId = desk.Agent.Id, BodyMd = "Secret: replace the panel", IsInternal = true });
            db.Comments.Add(new Comment { IssueId = issue.Id, AuthorId = desk.Agent.Id, BodyMd = "Can you send a photo?" });
            await db.SaveChangesAsync(Ct);
        }
        var ticket = await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok();
        var comment = Assert.Single(ticket["comments"]!.AsArray());
        Assert.Equal("Can you send a photo?", comment!["body"]!.GetValue<string>());
        Assert.True(comment["is_agent"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ARequesterReplyReopensAResolvedTicket()
    {
        var desk = await SetUp();
        await Raise(desk);
        var resolved = await desk.RequesterApi.Post("/portal/tickets/IT-1/resolve").Ok();
        Assert.True(resolved["resolved"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, (await desk.RequesterApi.Post("/portal/tickets/IT-1/resolve")).StatusCode);

        var reply = await desk.RequesterApi.Post("/portal/tickets/IT-1/comments", new { body = "It's back" }).Ok(HttpStatusCode.Created);
        Assert.False(reply["is_agent"]!.GetValue<bool>());
        var ticket = await desk.RequesterApi.Get("/portal/tickets/IT-1").Ok();
        Assert.False(ticket["resolved"]!.GetValue<bool>());
        Assert.Equal("agent", ticket["waiting_on"]!.GetValue<string>());
    }

    [Fact]
    public async Task RatingNeedsAResolvedTicketAndCanChange()
    {
        var desk = await SetUp();
        await Raise(desk);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.RequesterApi.Put("/portal/tickets/IT-1/rating", new { satisfaction = 5 })).StatusCode);
        await desk.RequesterApi.Post("/portal/tickets/IT-1/resolve").Ok();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await desk.RequesterApi.Put("/portal/tickets/IT-1/rating", new { satisfaction = 6 })).StatusCode);
        await desk.RequesterApi.Put("/portal/tickets/IT-1/rating", new { satisfaction = 3 }).Ok();
        var rated = await desk.RequesterApi.Put("/portal/tickets/IT-1/rating", new { satisfaction = 5, comment = "Quick, thanks" }).Ok();
        Assert.Equal(5, rated["satisfaction"]!.GetValue<int>());
        var info = (await desk.AgentApi.Get("/issues/IT-1").Ok())["ticket"]!;
        Assert.Equal("Quick, thanks", info["satisfaction_comment"]!.GetValue<string>());
        Assert.Equal("met", info["resolution"]!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task AgentStatusChangesNotifyTheRequester()
    {
        var desk = await SetUp();
        await Raise(desk);
        var statuses = await Factories.Statuses(Env, desk.Project);
        await desk.AgentApi.Patch("/issues/IT-1", new { status_id = statuses["In Progress"].Id }).Ok();
        await using var db = Env.Db();
        var note = await db.Notifications.SingleAsync(n => n.Kind == "ticket_status", Ct);
        Assert.Equal(desk.Requester.Id, note.UserId);
        Assert.Equal("in_progress", note.Payload["category"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheQueueSortsByUrgencyAndCountsViews()
    {
        var desk = await SetUp(firstResponseHours: 4, resolutionHours: 48);
        await Raise(desk, "First");
        await Raise(desk, "Second");
        await Raise(desk, "Third");
        await using (var db = Env.Db())
        {
            // IT-2 is overdue for its first response; IT-3 waits on the requester.
            var second = await db.Issues.SingleAsync(i => i.Number == 2, Ct);
            var ticket2 = await db.Tickets.SingleAsync(t => t.IssueId == second.Id, Ct);
            ticket2.FirstResponseDueAt = DateTime.UtcNow.AddHours(-1);
            var third = await db.Issues.SingleAsync(i => i.Number == 3, Ct);
            var ticket3 = await db.Tickets.SingleAsync(t => t.IssueId == third.Id, Ct);
            ticket3.WaitingOn = "requester";
            third.AssigneeId = desk.Agent.Id;
            await db.SaveChangesAsync(Ct);
        }
        var queue = await desk.AgentApi.Get("/projects/IT/queue").Ok();
        var keys = queue["items"]!.AsArray().Select(i => i!["issue"]!["key"]!.GetValue<string>()).ToList();
        Assert.Equal("IT-2", keys[0]);
        Assert.Equal("breached", queue["items"]![0]!["ticket"]!["first_response"]!["state"]!.GetValue<string>());
        var counts = queue["counts"]!;
        Assert.Equal(3, counts["open"]!.GetValue<int>());
        Assert.Equal(2, counts["unassigned"]!.GetValue<int>());
        Assert.Equal(1, counts["mine"]!.GetValue<int>());
        Assert.Equal(1, counts["breached"]!.GetValue<int>());
        Assert.Equal(1, counts["waiting_on_requester"]!.GetValue<int>());

        var mine = await desk.AgentApi.Get("/projects/IT/queue?view=mine").Ok();
        Assert.Equal("IT-3", mine["items"]![0]!["issue"]!["key"]!.GetValue<string>());
        var paged = await desk.AgentApi.Get("/projects/IT/queue?limit=2").Ok();
        Assert.Equal(2, paged["items"]!.AsArray().Count);
        var next = paged["next_cursor"]!.GetValue<string>();
        var rest = await desk.AgentApi.Get($"/projects/IT/queue?limit=2&cursor={next}").Ok();
        Assert.Single(rest["items"]!.AsArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await desk.AgentApi.Get("/projects/IT/queue?view=bogus")).StatusCode);
    }

    [Fact]
    public async Task OnlyDeskAdminsManageTheDesk()
    {
        var desk = await SetUp();
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.AgentApi.Patch("/projects/IT/service-desk", new { enabled = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.AgentApi.Post("/projects/IT/request-types", new { name = "Other" })).StatusCode);
        var settings = await desk.AgentApi.Get("/projects/IT/service-desk").Ok();
        Assert.True(settings["enabled"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, (await desk.AdminApi.Post("/projects/IT/request-types", new { name = "laptop PROBLEM" })).StatusCode);
        var badAssignee = await desk.AdminApi.Post("/projects/IT/request-types", new { name = "Access", default_assignee_id = desk.Requester.Id });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badAssignee.StatusCode);
        var updated = await desk.AdminApi.Patch($"/projects/IT/request-types/{desk.TypeId}", new { default_assignee_id = desk.Agent.Id, resolution_hours = (int?)null }).Ok();
        Assert.Equal("Agent Smith", updated["default_assignee"]!["display_name"]!.GetValue<string>());
        Assert.True(updated["resolution_hours"] is null);
    }

    [Fact]
    public async Task PortalUploadsAttachToTheTicketAndDownloadThroughThePortal()
    {
        var desk = await SetUp();
        var content = new ByteArrayContent("Asset tag 1234\n"u8.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        var upload = await desk.RequesterApi.Send(HttpMethod.Post, "/portal/desks/IT/uploads", content: content,
            headers: new Dictionary<string, string> { ["X-Filename"] = "tag.txt" }).Ok(HttpStatusCode.Created);
        var id = upload["id"]!.GetValue<string>();
        Assert.Equal($"/api/v1/portal/attachments/{id}/content", upload["url"]!.GetValue<string>());
        var ticket = await Raise(desk, description: $"See [the tag](attachment:{id})");
        var file = Assert.Single(ticket["attachments"]!.AsArray());
        Assert.Equal("tag.txt", file!["filename"]!.GetValue<string>());
        Assert.Contains($"/api/v1/portal/attachments/{id}/content", ticket["description_html"]!.GetValue<string>());
        var download = await desk.RequesterApi.Get($"/portal/attachments/{id}/content");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("Asset tag 1234\n", await download.Content.ReadAsStringAsync(Ct));

        var stranger = await As(await MakeUser("stranger@example.com", accountType: "requester"));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Get($"/portal/attachments/{id}/content")).StatusCode);
    }

    [Fact]
    public async Task OverdueTargetsAlertTheDeskOnce()
    {
        var desk = await SetUp();
        await Raise(desk);
        await using (var db = Env.Db())
        {
            var ticket = await db.Tickets.SingleAsync(Ct);
            ticket.FirstResponseDueAt = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync(Ct);
        }
        await using (var db = Env.Db())
        {
            var first = await Tickets.SlaBreachAlertsAsync(db, Env.Settings);
            Assert.Equal(1, first["notified"]!.GetValue<int>());
        }
        await using (var db = Env.Db())
        {
            var again = await Tickets.SlaBreachAlertsAsync(db, Env.Settings);
            Assert.Equal(0, again["notified"]!.GetValue<int>());
            var note = await db.Notifications.SingleAsync(n => n.Kind == "sla_breached", Ct);
            Assert.Equal(desk.Admin.Id, note.UserId);
            Assert.Equal("first_response", note.Payload["target"]!.GetValue<string>());
        }
        var bell = await desk.AdminApi.Get("/notifications").Ok();
        Assert.Contains(bell["items"]!.AsArray(), n => n!["text"]!.GetValue<string>() == "IT-1 (L1) missed its first response target: Screen flickers");
    }

    [Fact]
    public async Task RequestersSeeTicketNotificationsInThePortal()
    {
        var desk = await SetUp();
        await Raise(desk);
        var statuses = await Factories.Statuses(Env, desk.Project);
        await desk.AgentApi.Patch("/issues/IT-1", new { status_id = statuses["In Progress"].Id }).Ok();
        var count = await desk.RequesterApi.Get("/notifications/unread-count").Ok();
        Assert.Equal(1, count["unread"]!.GetValue<int>());
        var bell = await desk.RequesterApi.Get("/notifications").Ok();
        Assert.Equal("/portal/t/IT-1", bell["items"]![0]!["link"]!.GetValue<string>());
        var me = await desk.RequesterApi.Get("/auth/me").Ok();
        Assert.Equal("requester", me["user"]!["account_type"]!.GetValue<string>());
    }
}
