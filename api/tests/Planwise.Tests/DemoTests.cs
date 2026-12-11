using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Cli;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The demo seed (tests/test_cli.py demo tests), plus its service desk.</summary>
public class DemoTests(TestEnv env) : ApiTest(env)
{
    private sealed record Counts(int Users, int Projects, int Issues, int Tickets, int Comments, int TimeLogs, int RequestTypes, int Teams, int Groups);

    private async Task<Counts> CountAll()
    {
        await using var db = Env.Db();
        return new Counts(
            await db.Users.CountAsync(), await db.Projects.CountAsync(), await db.Issues.CountAsync(),
            await db.Tickets.CountAsync(), await db.Comments.CountAsync(), await db.TimeLogs.CountAsync(),
            await db.RequestTypes.CountAsync(), await db.Teams.CountAsync(), await db.ProjectGroups.CountAsync());
    }

    private async Task<string> Seed()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Commands.RunAsync(["seed-demo"], Env.Settings, output, error));
        Assert.Equal("", error.ToString());
        return output.ToString();
    }

    private async Task<Api> SignIn(string email, string password = Demo.DefaultPassword)
    {
        var api = Client();
        var response = await api.Login(email, password);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return api;
    }

    [Fact]
    public async Task SeedDemoIsRepeatable()
    {
        var first = await Seed();
        Assert.Contains("Demo data ready", first);
        var counts = await CountAll();
        Assert.Equal(Demo.People.Length + 2, counts.Users); // the people and the two requesters
        Assert.Equal(6, counts.Tickets);
        Assert.Equal(3, counts.RequestTypes);
        Assert.Equal(2, counts.Teams);
        Assert.Equal(3, counts.Groups);
        Assert.True(counts.TimeLogs > 0);

        // Again: existing people and projects are kept, nothing new is added.
        Assert.Contains("(0 new items)", await Seed());
        await Commands.SeedE2EAsync(Env.Settings);
        await Commands.SeedE2EAsync(Env.Settings);
        var again = await CountAll();
        // seed-e2e adds its people, the E2E project and a help desk with one old ticket.
        Assert.Equal(counts with
        {
            Users = counts.Users + Commands.E2EPeople.Length + 2,
            Projects = counts.Projects + 2,
            Issues = counts.Issues + 1,
            Tickets = counts.Tickets + 1,
            RequestTypes = counts.RequestTypes + 1,
        }, again);
        await using var db = Env.Db();
        var keys = await db.Projects.Select(p => p.Key).ToListAsync();
        Assert.Superset(new HashSet<string> { "MKT", "OPS", "FEED", "E2E", "DESK", "APP", "WEB", "EVT" }, keys.ToHashSet());
    }

    /// <summary>What e2e/tests/helpdesk.spec.ts relies on; the Python seed-e2e makes the same things.</summary>
    [Fact]
    public async Task SeedE2ESetsUpAHelpDesk()
    {
        await Commands.SeedE2EAsync(Env.Settings);
        await Commands.SeedE2EAsync(Env.Settings);
        await using (var db = Env.Db())
        {
            var desk = await db.Projects.SingleAsync(p => p.Key == "DESK");
            Assert.Equal("E2E Help desk", desk.Name);
            Assert.True(desk.ServiceDeskEnabled);
            Assert.Equal("Ask the E2E help desk about **IT problems**.", desk.PortalIntro);
            var type = await db.RequestTypes.SingleAsync(t => t.ProjectId == desk.Id);
            Assert.Equal(("IT problem", "L1"), (type.Name, type.DefaultLevel));
            Assert.Equal((4, 24), (type.FirstResponseHours, type.ResolutionHours));
            Assert.Null(type.DefaultAssigneeId);
            Assert.Equal(1, await db.Tickets.CountAsync());
        }

        var requester = await SignIn("e2e-requester@example.com", Commands.E2EPassword);
        Assert.Equal("requester", (string?)(await requester.Get("/auth/me").Ok())["user"]!["account_type"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await requester.Get("/projects")).StatusCode);
        Assert.Equal(["DESK"], (await requester.Get("/portal/desks").Ok()).AsArray().Select(d => (string?)d!["key"]));
        var mine = (await requester.Get("/portal/tickets").Ok()).AsArray();
        Assert.Equal(["Printer on the second floor is offline"], mine.Select(t => (string?)t!["title"]));

        var agent = await SignIn("e2e-agent@example.com", Commands.E2EPassword);
        Assert.Equal(["DESK"], (await agent.Get("/projects").Ok()).AsArray().Select(p => (string?)p!["key"]));
        var queue = await agent.Get("/projects/DESK/queue?view=breached").Ok();
        Assert.Equal(["Printer on the second floor is offline"], queue["items"]!.AsArray().Select(i => (string?)i!["issue"]!["title"]));
        Assert.Equal("breached", (string?)queue["items"]![0]!["ticket"]!["first_response"]!["state"]);
        var overview = await agent.Get("/support/overview").Ok();
        Assert.Equal("""{"open":1,"closed":0,"breached":1}""", overview["totals"]!.ToJsonString());
        var report = await agent.Get("/support/sla-report").Ok();
        Assert.Equal(new HashSet<string?> { "first_response", "resolution" }, report["items"]!.AsArray().Select(i => (string?)i!["target"]).ToHashSet());
        Assert.Equal("""{"L1":2,"L2":0,"L3":0}""", report["summary"]!.ToJsonString());
    }

    [Fact]
    public async Task TheDemoFlagshipProjectIsPartWayThrough()
    {
        await Seed();
        var api = await SignIn(Demo.AdminEmail);
        var outline = await api.Get("/projects/APP/outline").Ok();
        Assert.Equal(["Discovery and design", "Build", "Test and launch"],
            outline["phases"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()));
        Assert.Equal(6, outline["task_lists"]!.AsArray().Count);
        Assert.InRange(outline["tasks"]!.AsArray().Count, 40, 60);
        Assert.True(outline["dependencies"]!.AsArray().Count >= 10);
        var percent = outline["phases"]!.AsArray().Select(p => p!["rollup"]!["percent_complete"]!.GetValue<int>()).ToList();
        Assert.True(percent[0] > 80 && percent[1] is > 0 and < 100 && percent[2] == 0, string.Join(",", percent));
        Assert.True(outline["project"]!["rollup"]!["logged_hours"]!.GetValue<double>() > 100);
        var stats = await api.Get("/projects/APP/stats").Ok();
        Assert.NotEmpty(stats["overdue"]!.AsArray());
        Assert.True(stats["hours_by_person"]!.AsArray().Count >= 5);
        var home = await api.Get("/home").Ok();
        Assert.True(home["counts"]!["open"]!.GetValue<int>() > 0);
        Assert.True(home["counts"]!["pending_approvals"]!.GetValue<int>() > 0);
        Assert.Equal(3, (await api.Get("/projects/APP/pages").Ok()).AsArray().Count);
        Assert.Equal(3, (await api.Get("/projects/APP/documents").Ok()).AsArray().Count);
        Assert.Equal(2, (await api.Get("/projects/APP/fields").Ok()).AsArray().Count);
        Assert.Equal(2, (await api.Get("/teams").Ok()).AsArray().Count);
        var projects = (await api.Get("/projects").Ok()).AsArray().ToDictionary(p => p!["key"]!.GetValue<string>());
        Assert.Equal("Product", projects["WEB"]!["group"]!["name"]!.GetValue<string>());
        Assert.Equal(0, projects["EVT"]!["percent_complete"]!.GetValue<int>());
        Assert.Equal("Asha Gurung", projects["MKT"]!["owner"]!["display_name"]!.GetValue<string>());
        // A finished demo meeting with proposed tasks waiting, and one person named for Meetings and AI.
        await using var db = Env.Db();
        var meeting = await db.Meetings.SingleAsync();
        Assert.Equal(("Launch readiness review", "ready", "deleted", "ne-IN"), (meeting.Title, meeting.Status, meeting.AudioState, meeting.Language));
        Assert.Equal(6, meeting.Transcript.Split('\n').Length);
        Assert.Equal(2, meeting.Decisions.Count);
        Assert.StartsWith("## Discussed\n\n- **Testing.**", meeting.MinutesMd);
        var proposals = await db.MeetingProposals.Where(p => p.MeetingId == meeting.Id).OrderBy(p => p.Position).ToListAsync();
        Assert.Equal(5, proposals.Count);
        Assert.All(proposals, p => Assert.Equal("proposed", p.Status));
        Assert.All(proposals, p => Assert.NotNull(p.TaskListId));
        Assert.Null(proposals[4].AssigneeId);
        Assert.Equal(["asha@example.com"], await db.Users.Where(u => u.AiAccess).Select(u => u.Email).ToListAsync());
    }

    [Fact]
    public async Task TheRequesterSeesTheirTicketsInThePortal()
    {
        await Seed();
        var requester = await SignIn(Demo.RequesterEmail);
        Assert.Equal("requester", requester.User!["account_type"]!.GetValue<string>());
        await requester.Get("/projects").Expect(HttpStatusCode.Forbidden);

        var desks = (await requester.Get("/portal/desks").Ok()).AsArray();
        var desk = Assert.Single(desks);
        Assert.Equal("OPS", desk!["key"]!.GetValue<string>());
        Assert.Equal(3, desk["request_types"]!.AsArray().Count);

        var tickets = (await requester.Get("/portal/tickets?state=all").Ok()).AsArray()
            .ToDictionary(t => t!["title"]!.GetValue<string>());
        Assert.Equal(4, tickets.Count);
        Assert.Equal(3, (await requester.Get("/portal/tickets").Ok()).AsArray().Count); // open only

        var fresh = tickets["Printer on the second floor jams every morning"]!;
        Assert.Equal("todo", fresh["status"]!["category"]!.GetValue<string>());
        Assert.Equal("agent", fresh["waiting_on"]!.GetValue<string>());

        var mail = tickets["Email on my phone stopped syncing"]!;
        Assert.Equal("requester", mail["waiting_on"]!.GetValue<string>());
        var mailKey = mail["key"]!.GetValue<string>();
        var detail = await requester.Get($"/portal/tickets/{mailKey}").Ok();
        var comment = Assert.Single(detail["comments"]!.AsArray()); // the internal note is hidden
        Assert.True(comment!["is_agent"]!.GetValue<bool>());

        var headset = tickets["Order a headset for calls"]!;
        Assert.True(headset["resolved"]!.GetValue<bool>());
        var rated = await requester.Get($"/portal/tickets/{headset["key"]!.GetValue<string>()}").Ok();
        Assert.Equal(5, rated["satisfaction"]!.GetValue<int>());

        // The agent sees the internal note and the SLA states in the queue.
        var agent = await SignIn("chandra@example.com");
        var comments = (await agent.Get($"/issues/{mailKey}/comments").Ok()).AsArray();
        Assert.Equal([false, true], comments.Select(c => c!["is_internal"]!.GetValue<bool>()));
        // Gita's four tickets and two from a second client.
        var queue = await agent.Get("/projects/OPS/queue?view=open").Ok();
        Assert.Equal(4, queue["items"]!.AsArray().Count);
        Assert.Equal(2, queue["counts"]!["breached"]!.GetValue<int>());
        Assert.Equal(2, queue["counts"]!["waiting_on_requester"]!.GetValue<int>());
        var resolved = (await agent.Get("/projects/OPS/queue?view=resolved").Ok())["items"]!.AsArray();
        Assert.Equal(2, resolved.Count);
        var ticket = resolved.Single(i => i!["issue"]!["title"]!.GetValue<string>() == "Order a headset for calls")!["ticket"]!;
        Assert.Equal("met", ticket["first_response"]!["state"]!.GetValue<string>());
        Assert.Equal("met", ticket["resolution"]!["state"]!.GetValue<string>());

        // Not a member of the desk project.
        await using var db = Env.Db();
        var requesterId = await db.Users.Where(u => u.Email == Demo.RequesterEmail).Select(u => u.Id).SingleAsync();
        Assert.False(await db.ProjectMembers.AnyAsync(m => m.UserId == requesterId));
    }

    [Fact]
    public async Task TheSupportReportsHaveData()
    {
        await Seed();
        var admin = await SignIn(Demo.AdminEmail);
        var clients = (await admin.Get("/admin/clients").Ok()).AsArray().ToDictionary(c => c!["name"]!.GetValue<string>());
        Assert.Equal(Demo.DemoClients.Select(c => c.Name).Order(), clients.Keys.Order());
        Assert.Equal(1, clients["Everest Insurance"]!["user_count"]!.GetValue<int>());
        Assert.Equal(1, clients["Everest Insurance"]!["project_count"]!.GetValue<int>());
        Assert.Equal(3, clients["Everest Insurance"]!["open_tickets"]!.GetValue<int>());
        Assert.Equal(1, clients["Himalayan Bank"]!["open_tickets"]!.GetValue<int>());

        var desk = await admin.Get("/projects/OPS/service-desk").Ok();
        Assert.Equal(24, desk["levels"]![0]!["resolution_hours"]!.GetValue<int>());
        Assert.Equal("Sita Admin", Assert.Single(desk["escalation_contacts"]!.AsArray())!["display_name"]!.GetValue<string>());
        Assert.Equal("L2", desk["request_types"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == "New starter setup")!["default_level"]!.GetValue<string>());

        var overview = await admin.Get("/support/overview").Ok();
        Assert.Equal(4, overview["totals"]!["open"]!.GetValue<int>());
        Assert.Equal(2, overview["totals"]!["closed"]!.GetValue<int>());
        Assert.Equal(3, overview["totals"]!["breached"]!.GetValue<int>());
        Assert.Equal(["Everest Insurance", "Himalayan Bank"],
            overview["by_client"]!.AsArray().Select(c => c!["client"]!["name"]!.GetValue<string>()));

        var sla = await admin.Get("/support/sla-report").Ok();
        var items = sla["items"]!.AsArray();
        Assert.Equal(3, items.Count);
        Assert.Contains(items, i => i!["state"]!.GetValue<string>() == "missed" && i["overdue_hours"]!.GetValue<double>() == 2.0);
        Assert.Equal(1, sla["summary"]!["L1"]!.GetValue<int>());
        Assert.Equal(2, sla["summary"]!["L2"]!.GetValue<int>());
        Assert.Equal(0, sla["summary"]!["L3"]!.GetValue<int>());

        var today = Env.Settings.Today();
        var report = await admin.Get($"/support/time-report?from={today.AddDays(-30):yyyy-MM-dd}&to={today:yyyy-MM-dd}").Ok();
        Assert.Equal(8.5, report["totals"]!["support_hours"]!.GetValue<double>());
        Assert.True(report["totals"]!["implementation_hours"]!.GetValue<double>() > 0);
        var byClient = report["by_client"]!.AsArray().Where(c => c!["client"] is not null)
            .ToDictionary(c => c!["client"]!["name"]!.GetValue<string>());
        Assert.True(byClient["Everest Insurance"]!["implementation_hours"]!.GetValue<double>() > 0);
        Assert.Equal(7.0, byClient["Himalayan Bank"]!["support_hours"]!.GetValue<double>());
        Assert.Equal(1.5, byClient["Everest Insurance"]!["support_hours"]!.GetValue<double>());
    }
}
