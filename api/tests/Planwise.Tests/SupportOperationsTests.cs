using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Support operations (docs/support-operations.md): clients, levels, escalation and the support reports.</summary>
public partial class SupportOperationsTests(TestEnv env) : ApiTest(env)
{
    private sealed record Desk(User Admin, User Agent, User Requester, User Boss, Project Project, Guid TypeId,
        Api AdminApi, Api AgentApi, Api RequesterApi, Api BossApi);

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

    private static string Id(JsonNode node) => node["id"]!.GetValue<string>();

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    private async Task<Client> MakeClient(string name, bool active = true)
    {
        await using var db = Env.Db();
        var client = new Client { Name = name, IsActive = active };
        db.Clients.Add(client);
        await db.SaveChangesAsync(Ct);
        return client;
    }

    private async Task SetClient(User user, Client? client)
    {
        await using var db = Env.Db();
        var row = await db.Users.SingleAsync(u => u.Id == user.Id, Ct);
        row.ClientId = client?.Id;
        await db.SaveChangesAsync(Ct);
    }

    private async Task SetProjectClient(Project project, Client? client)
    {
        await using var db = Env.Db();
        var row = await db.Projects.SingleAsync(p => p.Id == project.Id, Ct);
        row.ClientId = client?.Id;
        await db.SaveChangesAsync(Ct);
    }

    private async Task<Desk> SetUp(int? firstResponseHours = 4, int? resolutionHours = 24, string key = "IT")
    {
        var admin = await MakeUser("lead@example.com", "Desk Lead");
        var agent = await MakeUser("agent@example.com", "Agent Smith");
        var requester = await MakeUser("asker@example.com", "Asha Asker", accountType: "requester");
        var boss = await MakeUser("boss@example.com", "Big Boss", isAdmin: true);
        var project = await MakeProject(key, new Dictionary<User, string> { [admin] = "admin", [agent] = "member" }, "IT help");
        var adminApi = await As(admin);
        await adminApi.Patch($"/projects/{key}/service-desk", new { enabled = true }).Ok();
        var type = await adminApi.Post($"/projects/{key}/request-types", new
        {
            name = "Laptop problem",
            first_response_hours = firstResponseHours,
            resolution_hours = resolutionHours,
        }).Ok(HttpStatusCode.Created);
        return new Desk(admin, agent, requester, boss, project, Guid.Parse(Id(type)), adminApi, await As(agent), await As(requester), await As(boss));
    }

    private static async Task<JsonNode> Raise(Api requester, Guid typeId, string title = "Screen flickers", string key = "IT")
        => await requester.Post($"/portal/desks/{key}/tickets", new { request_type_id = typeId, title }).Ok(HttpStatusCode.Created);

    private async Task<(Ticket Ticket, Issue Issue)> TicketRow(string key)
    {
        var number = int.Parse(key.Split('-')[1]);
        var prefix = key.Split('-')[0];
        await using var db = Env.Db();
        var issue = await (from i in db.Issues join p in db.Projects on i.ProjectId equals p.Id
                           where p.Key == prefix && i.Number == number select i).SingleAsync(Ct);
        var ticket = await db.Tickets.SingleAsync(t => t.IssueId == issue.Id, Ct);
        return (ticket, issue);
    }

    /// <summary>Change a ticket (and its issue) directly, for times the API sets itself.</summary>
    private async Task Edit(string key, Action<Ticket, Issue> change)
    {
        var (ticket, issue) = await TicketRow(key);
        await using var db = Env.Db();
        db.Attach(ticket);
        db.Attach(issue);
        change(ticket, issue);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<HttpStatusCode> Status(Task<HttpResponseMessage> pending) => (await pending).StatusCode;

    private static async Task<string> FirstField(HttpResponseMessage response) =>
        (await response.Json())["error"]!["details"]!["fields"]![0]!["field"]!.GetValue<string>();

    // --- 1. clients ------------------------------------------------------------------------------

    [Fact]
    public async Task AdminsManageClients()
    {
        var admin = await As(await MakeUser("admin@example.com", isAdmin: true));
        var staff = await As(await MakeUser("staff@example.com"));
        var requester = await As(await MakeUser("asker@example.com", accountType: "requester"));

        var acme = await admin.Post("/admin/clients", new { name = "  Acme Ltd  " }).Ok(HttpStatusCode.Created);
        Assert.Equal("Acme Ltd", acme["name"]!.GetValue<string>());
        Assert.True(acme["is_active"]!.GetValue<bool>());
        Assert.Equal(0, acme["user_count"]!.GetValue<int>());
        Assert.Equal(0, acme["project_count"]!.GetValue<int>());
        Assert.Equal(0, acme["open_tickets"]!.GetValue<int>());
        var beta = await admin.Post("/admin/clients", new { name = "beta bank" }).Ok(HttpStatusCode.Created);

        var duplicate = await admin.Post("/admin/clients", new { name = "ACME LTD" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("conflict", await duplicate.ErrorCode());
        var blank = await admin.Post("/admin/clients", new { name = "   " });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Equal("name", await FirstField(blank));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Status(admin.Post("/admin/clients", new { name = new string('x', 121) })));
        await admin.Post("/admin/clients", new { name = new string('y', 120) }).Ok(HttpStatusCode.Created);

        var renamed = await admin.Patch($"/admin/clients/{Id(acme)}", new { name = "Acme Group" }).Ok();
        Assert.Equal("Acme Group", renamed["name"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Conflict, await Status(admin.Patch($"/admin/clients/{Id(beta)}", new { name = "acme group" })));
        // Renaming to its own name in another case is not a clash.
        await admin.Patch($"/admin/clients/{Id(acme)}", new { name = "ACME Group" }).Ok();
        var inactive = await admin.Patch($"/admin/clients/{Id(beta)}", new { is_active = false }).Ok();
        Assert.False(inactive["is_active"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.NotFound, await Status(admin.Patch($"/admin/clients/{Guid.NewGuid()}", new { name = "Ghost" })));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Status(admin.Patch("/admin/clients/not-a-uuid", new { name = "Ghost" })));

        var all = (await admin.Get("/admin/clients").Ok()).AsArray();
        Assert.Equal(["ACME Group", "beta bank", new string('y', 120)], all.Select(c => c!["name"]!.GetValue<string>()));
        // Pickers list active clients only, as {id, name}.
        var picker = (await staff.Get("/clients").Ok()).AsArray();
        Assert.Equal(["ACME Group", new string('y', 120)], picker.Select(c => c!["name"]!.GetValue<string>()));
        Assert.Equal(["id", "name"], picker[0]!.AsObject().Select(kv => kv.Key).Order());

        Assert.Equal(HttpStatusCode.Forbidden, await Status(staff.Get("/admin/clients")));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(staff.Post("/admin/clients", new { name = "Nope" })));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(requester.Get("/clients")));

        await using var db = Env.Db();
        var audit = await db.AuditEvents.Where(e => e.Action.StartsWith("client.")).ToListAsync(Ct);
        Assert.Equal(3, audit.Count(e => e.Action == "client.created"));
        Assert.Equal(3, audit.Count(e => e.Action == "client.updated"));
        Assert.Contains(audit, e => e.Action == "client.updated" && e.TargetId == Guid.Parse(Id(beta)) && e.Details["is_active"]!.GetValue<bool>() == false);
    }

    [Fact]
    public async Task ClientCountsCoverUsersProjectsAndOpenTickets()
    {
        var desk = await SetUp();
        var client = await MakeClient("Acme");
        await SetClient(desk.Requester, client);
        await SetProjectClient(desk.Project, client);
        await Raise(desk.RequesterApi, desk.TypeId, "One");
        await Raise(desk.RequesterApi, desk.TypeId, "Two");
        await Edit("IT-2", (_, issue) => issue.ResolvedAt = DateTime.UtcNow);
        var row = Assert.Single((await desk.BossApi.Get("/admin/clients").Ok()).AsArray())!;
        Assert.Equal(1, row["user_count"]!.GetValue<int>());
        Assert.Equal(1, row["project_count"]!.GetValue<int>());
        Assert.Equal(1, row["open_tickets"]!.GetValue<int>());
    }

    [Fact]
    public async Task UsersInvitesAndMeCarryTheirClient()
    {
        var bossUser = await MakeUser("boss@example.com", "Big Boss", isAdmin: true);
        var boss = await As(bossUser);
        var person = await MakeUser("person@example.com");
        var client = await MakeClient("Acme");

        var updated = await boss.Patch($"/admin/users/{person.Id}", new { client_id = client.Id }).Ok();
        Assert.Equal("Acme", updated["client"]!["name"]!.GetValue<string>());
        var unknown = await boss.Patch($"/admin/users/{person.Id}", new { client_id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal("client_id", await FirstField(unknown));

        var people = await boss.Get("/admin/users").Ok();
        var listed = people["users"]!.AsArray().Single(u => u!["email"]!.GetValue<string>() == "person@example.com")!;
        Assert.Equal(client.Id.ToString(), listed["client"]!["id"]!.GetValue<string>());
        Assert.Null(people["users"]!.AsArray().Single(u => u!["email"]!.GetValue<string>() == "boss@example.com")!["client"]);

        var me = await (await As(person)).Get("/auth/me").Ok();
        Assert.Equal("Acme", me["user"]!["client"]!["name"]!.GetValue<string>());
        var cleared = await boss.Patch($"/admin/users/{person.Id}", new { client_id = (Guid?)null }).Ok();
        Assert.Null(cleared["client"]);
        Assert.Null((await (await As(person)).Get("/auth/me").Ok())["user"]!["client"]);

        var badInvite = await boss.Post("/admin/invites", new { email = "x@example.com", account_type = "requester", client_id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badInvite.StatusCode);
        Assert.Equal("client_id", await FirstField(badInvite));
        var invite = await boss.Post("/admin/invites", new { email = "asker@example.com", account_type = "requester", client_id = client.Id })
            .Ok(HttpStatusCode.Created);
        Assert.Equal("Acme", invite["invite"]!["client"]!["name"]!.GetValue<string>());
        var invites = (await boss.Get("/admin/invites").Ok()).AsArray();
        Assert.Equal("Acme", invites.Single()!["client"]!["name"]!.GetValue<string>());
        var token = invite["link"]!.GetValue<string>().Split("token=")[1];
        var accepted = await Client().Post("/auth/invites/accept", new { token, display_name = "Asha Asker", password = Factories.Password }).Ok();
        Assert.Equal("Acme", accepted["user"]!["client"]!["name"]!.GetValue<string>());
        await using var db = Env.Db();
        Assert.Equal(client.Id, (await db.Users.SingleAsync(u => u.Email == "asker@example.com", Ct)).ClientId);
        Assert.Contains(await db.AuditEvents.Select(e => e.Action).ToListAsync(Ct), a => a == "user.client_changed");
    }

    [Fact]
    public async Task ProjectsCarryTheirClient()
    {
        var lead = await MakeUser("lead@example.com");
        var member = await MakeUser("member@example.com");
        await MakeProject("APP", new Dictionary<User, string> { [lead] = "admin", [member] = "member" });
        var client = await MakeClient("Acme");
        var leadApi = await As(lead);
        Assert.Null((await leadApi.Get("/projects/APP").Ok())["client"]);
        var patched = await leadApi.Patch("/projects/APP", new { client_id = client.Id }).Ok();
        Assert.Equal("Acme", patched["client"]!["name"]!.GetValue<string>());
        var list = (await leadApi.Get("/projects").Ok()).AsArray();
        Assert.Equal(client.Id.ToString(), list.Single()!["client"]!["id"]!.GetValue<string>());
        var unknown = await leadApi.Patch("/projects/APP", new { client_id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal("client_id", await FirstField(unknown));
        Assert.Equal(HttpStatusCode.Forbidden, await Status((await As(member)).Patch("/projects/APP", new { client_id = (Guid?)null })));
        Assert.Null((await leadApi.Patch("/projects/APP", new { client_id = (Guid?)null }).Ok())["client"]);
    }

    // --- 2. levels and due times ------------------------------------------------------------------

    [Fact]
    public async Task RequestTypesHaveADefaultLevel()
    {
        var desk = await SetUp();
        var type = (await desk.AdminApi.Get("/projects/IT/service-desk").Ok())["request_types"]![0]!;
        Assert.Equal("L1", type["default_level"]!.GetValue<string>());
        var created = await desk.AdminApi.Post("/projects/IT/request-types", new { name = "Outage", default_level = "L3" }).Ok(HttpStatusCode.Created);
        Assert.Equal("L3", created["default_level"]!.GetValue<string>());
        var bad = await desk.AdminApi.Post("/projects/IT/request-types", new { name = "Other", default_level = "L4" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal("default_level", await FirstField(bad));
        var updated = await desk.AdminApi.Patch($"/projects/IT/request-types/{desk.TypeId}", new { default_level = "L2" }).Ok();
        Assert.Equal("L2", updated["default_level"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            await Status(desk.AdminApi.Patch($"/projects/IT/request-types/{desk.TypeId}", new { default_level = (string?)null })));
        var portal = (await desk.RequesterApi.Get("/portal/desks").Ok()).AsArray().Single()!;
        var types = portal["request_types"]!.AsArray().ToDictionary(t => t!["name"]!.GetValue<string>());
        Assert.Equal("L2", types["Laptop problem"]!["default_level"]!.GetValue<string>());
        Assert.Equal("L3", types["Outage"]!["default_level"]!.GetValue<string>());
    }

    [Fact]
    public async Task DeskSettingsHoldLevelTargetsAndEscalationContacts()
    {
        var desk = await SetUp();
        var settings = await desk.AgentApi.Get("/projects/IT/service-desk").Ok();
        Assert.Equal(["L1", "L2", "L3"], settings["levels"]!.AsArray().Select(l => l!["level"]!.GetValue<string>()));
        Assert.All(settings["levels"]!.AsArray(), l => Assert.Null(l!["first_response_hours"]));
        Assert.Empty(settings["escalation_contacts"]!.AsArray());

        var patched = await desk.AdminApi.Patch("/projects/IT/service-desk", new
        {
            levels = new object[] { new { level = "L2", first_response_hours = 2, resolution_hours = 8 }, new { level = "L1", resolution_hours = 48 } },
        }).Ok();
        var levels = patched["levels"]!.AsArray();
        Assert.Equal(2, levels[1]!["first_response_hours"]!.GetValue<int>());
        Assert.Equal(8, levels[1]!["resolution_hours"]!.GetValue<int>());
        Assert.Null(levels[0]!["first_response_hours"]);
        Assert.Equal(48, levels[0]!["resolution_hours"]!.GetValue<int>());
        Assert.Null(levels[2]!["resolution_hours"]);

        // A level given again replaces its row; the others are kept.
        var replaced = (await desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L2", resolution_hours = 10 } } }).Ok())["levels"]!;
        Assert.Null(replaced[1]!["first_response_hours"]);
        Assert.Equal(10, replaced[1]!["resolution_hours"]!.GetValue<int>());
        Assert.Equal(48, replaced[0]!["resolution_hours"]!.GetValue<int>());

        var badLevel = await desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L9" } } });
        Assert.Equal("levels.0.level", await FirstField(badLevel));
        var badHours = await desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L1", resolution_hours = 0 } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badHours.StatusCode);
        Assert.Equal("levels.0.resolution_hours", await FirstField(badHours));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            await Status(desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L1", resolution_hours = 8761 } } })));
        var twice = await desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L1" }, new { level = "L1" } } });
        Assert.Equal("levels.1.level", await FirstField(twice));

        // Escalation contacts: staff of the project, or global admins.
        var outsider = await MakeUser("outsider@example.com");
        var contacts = await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Agent.Id, desk.Boss.Id, desk.Agent.Id } }).Ok();
        Assert.Equal(["Agent Smith", "Big Boss"], contacts["escalation_contacts"]!.AsArray().Select(c => c!["display_name"]!.GetValue<string>()));
        foreach (var refused in new[] { outsider.Id, desk.Requester.Id, Guid.NewGuid() })
        {
            var response = await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Admin.Id, refused } });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("escalation_user_ids", await FirstField(response));
        }
        var replacedContacts = await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Admin.Id } }).Ok();
        Assert.Equal("Desk Lead", Assert.Single(replacedContacts["escalation_contacts"]!.AsArray())!["display_name"]!.GetValue<string>());
        Assert.Empty((await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = Array.Empty<Guid>() }).Ok())["escalation_contacts"]!.AsArray());
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.AgentApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Agent.Id } })));
    }

    [Fact]
    public async Task ANewTicketTakesItsClientAndLevelAndLevelTargets()
    {
        var desk = await SetUp(firstResponseHours: 4, resolutionHours: 24);
        var mine = await MakeClient("Requester Co");
        var deskClient = await MakeClient("Desk Co");

        // No client anywhere: none. Type hours, as there are no level targets.
        await Raise(desk.RequesterApi, desk.TypeId, "No client");
        var (plain, _) = await TicketRow("IT-1");
        Assert.Null(plain.ClientId);
        Assert.Equal("L1", plain.Level);
        Assert.Equal(plain.CreatedAt.AddHours(4), plain.FirstResponseDueAt);
        Assert.Equal(plain.CreatedAt.AddHours(24), plain.ResolutionDueAt);

        // The desk project's client, and level targets where set (the rest from the type).
        await SetProjectClient(desk.Project, deskClient);
        await desk.AdminApi.Patch($"/projects/IT/request-types/{desk.TypeId}", new { default_level = "L2" }).Ok();
        await desk.AdminApi.Patch("/projects/IT/service-desk", new { levels = new[] { new { level = "L2", resolution_hours = 8 } } }).Ok();
        await Raise(desk.RequesterApi, desk.TypeId, "Desk client");
        var (second, _) = await TicketRow("IT-2");
        Assert.Equal(deskClient.Id, second.ClientId);
        Assert.Equal("L2", second.Level);
        Assert.Equal(second.CreatedAt.AddHours(4), second.FirstResponseDueAt);
        Assert.Equal(second.CreatedAt.AddHours(8), second.ResolutionDueAt);

        // The requester's own client wins over the project's.
        await SetClient(desk.Requester, mine);
        await Raise(desk.RequesterApi, desk.TypeId, "Requester client");
        var info = (await desk.AgentApi.Get("/issues/IT-3").Ok())["ticket"]!;
        Assert.Equal("Requester Co", info["client"]!["name"]!.GetValue<string>());
        Assert.Equal("L2", info["level"]!.GetValue<string>());

        // No hours anywhere: no targets.
        var bare = await desk.AdminApi.Post("/projects/IT/request-types", new { name = "Question" }).Ok(HttpStatusCode.Created);
        await Raise(desk.RequesterApi, Guid.Parse(Id(bare)), "No targets");
        var (none, _) = await TicketRow("IT-4");
        Assert.Null(none.FirstResponseDueAt);
        Assert.Null(none.ResolutionDueAt);
        // The portal never shows the agent-side fields.
        var portal = await desk.RequesterApi.Get("/portal/tickets/IT-3").Ok();
        Assert.Null(portal["logged_hours"]);
        Assert.Null(portal["level"]);
    }

    // --- 3. tickets ---------------------------------------------------------------------------

    [Fact]
    public async Task TicketOutputShowsElapsedAndLoggedHours()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 1.25 }).Ok(HttpStatusCode.Created);
        await desk.AdminApi.Post("/issues/IT-1/time-logs", new { hours = 0.5 }).Ok(HttpStatusCode.Created);
        var created = DateTime.UtcNow.AddHours(-3).AddMinutes(-2);
        await Edit("IT-1", (ticket, issue) =>
        {
            ticket.CreatedAt = created;
            issue.CreatedAt = created;
        });
        var info = (await desk.AgentApi.Get("/issues/IT-1").Ok())["ticket"]!;
        Assert.Equal(1.75, info["logged_hours"]!.GetValue<double>());
        Assert.Equal(3.0, info["elapsed_hours"]!.GetValue<double>());
        Assert.Equal("L1", info["level"]!.GetValue<string>());
        Assert.Null(info["client"]);

        // Resolved: elapsed stops at resolved_at.
        await Edit("IT-1", (_, issue) => issue.ResolvedAt = created.AddHours(1.5));
        var item = (await desk.AgentApi.Get("/issues/IT-1").Ok())["ticket"]!;
        Assert.Equal(1.5, item["elapsed_hours"]!.GetValue<double>());
        Assert.Equal(1.75, item["logged_hours"]!.GetValue<double>());
    }

    [Fact]
    public async Task AgentsChangeATicketsClientAndLevel()
    {
        var desk = await SetUp(firstResponseHours: 4, resolutionHours: 24);
        var client = await MakeClient("Acme");
        await desk.AdminApi.Patch("/projects/IT/service-desk", new
        {
            levels = new object[] { new { level = "L3", first_response_hours = 1, resolution_hours = 6 }, new { level = "L2", resolution_hours = 12 } },
        }).Ok();
        await Raise(desk.RequesterApi, desk.TypeId);
        var (before, _) = await TicketRow("IT-1");

        var withClient = await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = client.Id }).Ok();
        Assert.Equal("Acme", withClient["client"]!["name"]!.GetValue<string>());
        Assert.Equal("L1", withClient["level"]!.GetValue<string>());

        var raised = await desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = "L3" }).Ok();
        Assert.Equal("L3", raised["level"]!.GetValue<string>());
        Assert.Equal("Acme", raised["client"]!["name"]!.GetValue<string>());
        var (l3, _) = await TicketRow("IT-1");
        Assert.Equal(before.CreatedAt.AddHours(1), l3.FirstResponseDueAt);
        Assert.Equal(before.CreatedAt.AddHours(6), l3.ResolutionDueAt);

        // The first response is met: it keeps its due time; resolution falls back per target.
        await desk.AgentApi.Post("/issues/IT-1/comments", new { body_md = "On it" }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = "L2" }).Ok();
        var (l2, _) = await TicketRow("IT-1");
        Assert.NotNull(l2.FirstRespondedAt);
        Assert.Equal(before.CreatedAt.AddHours(1), l2.FirstResponseDueAt);
        Assert.Equal(before.CreatedAt.AddHours(12), l2.ResolutionDueAt);

        // A met resolution keeps its due time too; L1 has no targets, so the type's hours apply.
        await Edit("IT-1", (_, issue) => issue.ResolvedAt = DateTime.UtcNow);
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = "L1" }).Ok();
        var (l1, _) = await TicketRow("IT-1");
        Assert.Equal(before.CreatedAt.AddHours(1), l1.FirstResponseDueAt);
        Assert.Equal(before.CreatedAt.AddHours(12), l1.ResolutionDueAt);

        var cleared = await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = (Guid?)null }).Ok();
        Assert.Null(cleared["client"]);

        var badClient = await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badClient.StatusCode);
        Assert.Equal("client_id", await FirstField(badClient));
        var badLevel = await desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = "L4" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badLevel.StatusCode);
        Assert.Equal("level", await FirstField(badLevel));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Status(desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = (string?)null })));

        // Not a ticket: 404. Viewers can't change it; requesters never reach it.
        await desk.AgentApi.Post("/projects/IT/issues", new { title = "Plain task" }).Ok(HttpStatusCode.Created);
        var plain = await desk.AgentApi.Patch("/issues/IT-2/ticket", new { level = "L2" });
        Assert.Equal(HttpStatusCode.NotFound, plain.StatusCode);
        var viewer = await MakeUser("viewer@example.com");
        await using (var db = Env.Db())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = desk.Project.Id, UserId = viewer.Id, Role = "viewer" });
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Status((await As(viewer)).Patch("/issues/IT-1/ticket", new { level = "L2" })));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.RequesterApi.Patch("/issues/IT-1/ticket", new { level = "L2" })));

        await using var check = Env.Db();
        var fields = await check.IssueEvents.Where(e => e.Field == "level" || e.Field == "client").Select(e => e.Field).ToListAsync(Ct);
        Assert.Equal(3, fields.Count(f => f == "level"));
        Assert.Equal(2, fields.Count(f => f == "client"));
    }

    [Fact]
    public async Task TheQueueFiltersByClientAndLevel()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        await Raise(desk.RequesterApi, desk.TypeId, "One");
        await Raise(desk.RequesterApi, desk.TypeId, "Two");
        await Raise(desk.RequesterApi, desk.TypeId, "Three");
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id, level = "L2" }).Ok();
        await desk.AgentApi.Patch("/issues/IT-2/ticket", new { client_id = acme.Id }).Ok();

        static List<string> Keys(JsonNode queue) => queue["items"]!.AsArray().Select(i => i!["issue"]!["key"]!.GetValue<string>()).Order().ToList();
        var byClient = await desk.AgentApi.Get($"/projects/IT/queue?client_id={acme.Id}").Ok();
        Assert.Equal(["IT-1", "IT-2"], Keys(byClient));
        Assert.Equal(2, byClient["counts"]!["open"]!.GetValue<int>());
        Assert.Equal("Acme", byClient["items"]![0]!["ticket"]!["client"]!["name"]!.GetValue<string>());
        Assert.Equal(["IT-3"], Keys(await desk.AgentApi.Get("/projects/IT/queue?client_id=none").Ok()));
        Assert.Equal(["IT-1"], Keys(await desk.AgentApi.Get("/projects/IT/queue?level=L2").Ok()));
        Assert.Equal(["IT-2"], Keys(await desk.AgentApi.Get($"/projects/IT/queue?client_id={acme.Id}&level=L1").Ok()));
        Assert.Empty(Keys(await desk.AgentApi.Get("/projects/IT/queue?level=L3").Ok()));
        var bad = await desk.AgentApi.Get("/projects/IT/queue?client_id=acme");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal("client_id", await FirstField(bad));
        Assert.Equal("level", await FirstField(await desk.AgentApi.Get("/projects/IT/queue?level=L5")));
    }

    // --- 4. escalation ------------------------------------------------------------------------

    [Fact]
    public async Task MissedTargetsReachEscalationContactsOnce()
    {
        var desk = await SetUp();
        var client = await MakeClient("Acme");
        await SetClient(desk.Requester, client);
        await Raise(desk.RequesterApi, desk.TypeId);
        // The desk admin is also an escalation contact: still one notification each.
        await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Boss.Id, desk.Admin.Id } }).Ok();
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { level = "L2" }).Ok();
        await Edit("IT-1", (ticket, _) =>
        {
            ticket.FirstResponseDueAt = DateTime.UtcNow.AddMinutes(-5);
            ticket.ResolutionDueAt = DateTime.UtcNow.AddMinutes(-1);
        });
        await using (var db = Env.Db())
            Assert.Equal(4, (await Tickets.SlaBreachAlertsAsync(db, Env.Settings))["notified"]!.GetValue<int>());
        await using (var db = Env.Db())
            Assert.Equal(0, (await Tickets.SlaBreachAlertsAsync(db, Env.Settings))["notified"]!.GetValue<int>());
        await using (var db = Env.Db())
        {
            var notes = await db.Notifications.Where(n => n.Kind == "sla_breached").ToListAsync(Ct);
            Assert.Equal(4, notes.Count);
            Assert.Equal(2, notes.Count(n => n.UserId == desk.Boss.Id));
            Assert.Equal(2, notes.Count(n => n.UserId == desk.Admin.Id));
            Assert.All(notes, n =>
            {
                Assert.Equal("L2", n.Payload["level"]!.GetValue<string>());
                Assert.Equal("Acme", n.Payload["client_name"]!.GetValue<string>());
            });
        }
        var bell = await desk.BossApi.Get("/notifications").Ok();
        var texts = bell["items"]!.AsArray().Select(n => n!["text"]!.GetValue<string>()).ToList();
        Assert.Contains("IT-1 (L2) missed its first response target: Screen flickers", texts);
        Assert.Contains("IT-1 (L2) missed its resolution target: Screen flickers", texts);
    }

    [Fact]
    public async Task WithAnAssigneeTheAlertGoesToThemAndTheContacts()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AdminApi.Patch("/projects/IT/service-desk", new { escalation_user_ids = new[] { desk.Boss.Id } }).Ok();
        await Edit("IT-1", (ticket, issue) =>
        {
            issue.AssigneeId = desk.Agent.Id;
            ticket.FirstResponseDueAt = DateTime.UtcNow.AddMinutes(-5);
        });
        await using (var db = Env.Db())
            Assert.Equal(2, (await Tickets.SlaBreachAlertsAsync(db, Env.Settings))["notified"]!.GetValue<int>());
        await using var check = Env.Db();
        var notes = await check.Notifications.Where(n => n.Kind == "sla_breached").ToListAsync(Ct);
        Assert.Equal(new[] { desk.Agent.Id, desk.Boss.Id }.Order(), notes.Select(n => n.UserId).Order());
        Assert.All(notes, n => Assert.Equal($"sla:{n.IssueId}:first_response:{n.UserId}", n.DedupeKey));
        Assert.All(notes, n => Assert.Null(n.Payload["client_name"]));
    }

    // --- 5. overview ------------------------------------------------------------------------------

    [Fact]
    public async Task TheOverviewCountsVisibleTicketsByClientLevelStatusAndDesk()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        var beta = await MakeClient("Beta");
        // A second desk the agent is not a member of.
        var hrLead = await MakeUser("hr@example.com", "Hari HR");
        await MakeProject("HR", new Dictionary<User, string> { [hrLead] = "admin" }, "People help");
        var hrApi = await As(hrLead);
        await hrApi.Patch("/projects/HR/service-desk", new { enabled = true }).Ok();
        var hrType = await hrApi.Post("/projects/HR/request-types", new { name = "Payslip", first_response_hours = 2 }).Ok(HttpStatusCode.Created);

        for (var n = 1; n <= 5; n++) await Raise(desk.RequesterApi, desk.TypeId, $"IT {n}");
        await Raise(desk.RequesterApi, Guid.Parse(Id(hrType)), "Payslip missing", "HR");
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id, level = "L2" }).Ok();
        await desk.AgentApi.Patch("/issues/IT-2/ticket", new { client_id = acme.Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-3/ticket", new { client_id = beta.Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-4/ticket", new { client_id = beta.Id }).Ok();
        var statuses = await Factories.Statuses(Env, desk.Project);
        await desk.AgentApi.Patch("/issues/IT-2", new { status_id = statuses["In Progress"].Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-3", new { status_id = statuses["Done"].Id }).Ok();
        await desk.AgentApi.Patch("/issues/IT-4", new { status_id = statuses["Done"].Id }).Ok();
        // IT-1 is past its first response; IT-3 was resolved late.
        await Edit("IT-1", (ticket, _) => ticket.FirstResponseDueAt = DateTime.UtcNow.AddHours(-1));
        await Edit("IT-3", (ticket, issue) => ticket.ResolutionDueAt = issue.ResolvedAt!.Value.AddHours(-2));
        // IT-5 is soft-deleted: it is left out.
        await Edit("IT-5", (_, issue) => issue.DeletedAt = DateTime.UtcNow);

        var overview = await desk.AgentApi.Get("/support/overview").Ok();
        Assert.Equal(2, overview["totals"]!["open"]!.GetValue<int>());
        Assert.Equal(2, overview["totals"]!["closed"]!.GetValue<int>());
        Assert.Equal(2, overview["totals"]!["breached"]!.GetValue<int>());
        var clients = overview["by_client"]!.AsArray();
        Assert.Equal(["Acme", "Beta"], clients.Select(c => c!["client"]!["name"]!.GetValue<string>()));
        var acmeRow = clients[0]!;
        Assert.Equal(2, acmeRow["open"]!.GetValue<int>());
        Assert.Equal(0, acmeRow["closed"]!.GetValue<int>());
        Assert.Equal(1, acmeRow["breached"]!.GetValue<int>());
        Assert.Equal(1, acmeRow["by_level"]!["L2"]!["open"]!.GetValue<int>());
        Assert.Equal(1, acmeRow["by_level"]!["L2"]!["breached"]!.GetValue<int>());
        Assert.Equal(1, acmeRow["by_level"]!["L1"]!["open"]!.GetValue<int>());
        Assert.Equal(0, acmeRow["by_level"]!["L3"]!["open"]!.GetValue<int>());
        Assert.Equal(2, clients[1]!["closed"]!.GetValue<int>());
        Assert.Equal(1, clients[1]!["breached"]!.GetValue<int>());
        var byStatus = overview["by_status"]!.AsArray().ToDictionary(s => s!["name"]!.GetValue<string>());
        Assert.Equal(1, byStatus["To Do"]!["count"]!.GetValue<int>());
        Assert.Equal("todo", byStatus["To Do"]!["category"]!.GetValue<string>());
        Assert.Equal(1, byStatus["In Progress"]!["count"]!.GetValue<int>());
        Assert.Equal(2, byStatus["Done"]!["count"]!.GetValue<int>());
        var desks = overview["by_desk"]!.AsArray();
        var itDesk = Assert.Single(desks)!;
        Assert.Equal("IT", itDesk["project"]!["key"]!.GetValue<string>());
        Assert.Equal("IT help", itDesk["project"]!["name"]!.GetValue<string>());
        Assert.Equal(2, itDesk["open"]!.GetValue<int>());

        // A global admin sees both desks, and the ticket without a client last among equals.
        var all = await desk.BossApi.Get("/support/overview").Ok();
        Assert.Equal(3, all["totals"]!["open"]!.GetValue<int>());
        Assert.Equal(["IT", "HR"], all["by_desk"]!.AsArray().Select(d => d!["project"]!["key"]!.GetValue<string>()));
        var allClients = all["by_client"]!.AsArray();
        Assert.Equal(3, allClients.Count);
        Assert.Null(allClients[1]!["client"]);
        Assert.Equal(1, allClients[1]!["open"]!.GetValue<int>());

        // Someone on neither desk sees nothing of them.
        var outsider = await As(await MakeUser("outsider@example.com"));
        var nothing = await outsider.Get("/support/overview").Ok();
        Assert.Equal(0, nothing["totals"]!["open"]!.GetValue<int>());
        Assert.Empty(nothing["by_client"]!.AsArray());
        Assert.Empty(nothing["by_status"]!.AsArray());
        Assert.Empty(nothing["by_desk"]!.AsArray());
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.RequesterApi.Get("/support/overview")));
    }

    [Fact]
    public async Task TheOverviewFiltersByLocalCreationDate()
    {
        var desk = await SetUp();
        await Raise(desk.RequesterApi, desk.TypeId, "Old");
        await Raise(desk.RequesterApi, desk.TypeId, "New");
        // Asia/Kathmandu is UTC+5:45: 2026-11-30 20:00 UTC is already 1 December there.
        await Edit("IT-1", (ticket, _) => ticket.CreatedAt = new DateTime(2026, 11, 30, 18, 0, 0, DateTimeKind.Utc));
        await Edit("IT-2", (ticket, _) => ticket.CreatedAt = new DateTime(2026, 11, 30, 20, 0, 0, DateTimeKind.Utc));
        int Open(JsonNode node) => node["totals"]!["open"]!.GetValue<int>();
        Assert.Equal(2, Open(await desk.AgentApi.Get("/support/overview").Ok()));
        Assert.Equal(1, Open(await desk.AgentApi.Get("/support/overview?from=2026-12-01").Ok()));
        Assert.Equal(1, Open(await desk.AgentApi.Get("/support/overview?to=2026-11-30").Ok()));
        Assert.Equal(1, Open(await desk.AgentApi.Get("/support/overview?from=2026-11-30&to=2026-11-30").Ok()));
        Assert.Equal(0, Open(await desk.AgentApi.Get("/support/overview?from=2026-12-02").Ok()));
        Assert.Equal("from", await FirstField(await desk.AgentApi.Get("/support/overview?from=yesterday")));
        Assert.Equal("to", await FirstField(await desk.AgentApi.Get("/support/overview?from=2026-12-02&to=2026-12-01")));
    }

    // --- 6. SLA report ------------------------------------------------------------------------------

    [Fact]
    public async Task TheSlaReportListsTargetsThatCrossedTheirSla()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        for (var n = 1; n <= 4; n++) await Raise(desk.RequesterApi, desk.TypeId, $"Ticket {n}");
        var now = DateTime.UtcNow;
        // IT-1 (L1, Acme): first response answered 3 hours late; resolution 10 hours overdue.
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id }).Ok();
        await Edit("IT-1", (ticket, _) =>
        {
            ticket.FirstResponseDueAt = now.AddHours(-20);
            ticket.FirstRespondedAt = now.AddHours(-17);
            ticket.ResolutionDueAt = now.AddHours(-10);
        });
        // IT-2 (L2): first response 5 hours overdue.
        await desk.AgentApi.Patch("/issues/IT-2/ticket", new { level = "L2" }).Ok();
        await Edit("IT-2", (ticket, _) => ticket.FirstResponseDueAt = now.AddHours(-5));
        // IT-3 (L1): resolved in time; IT-4: on track.
        await Edit("IT-3", (ticket, issue) =>
        {
            ticket.ResolutionDueAt = now.AddHours(-1);
            issue.ResolvedAt = now.AddHours(-2);
            ticket.FirstRespondedAt = ticket.CreatedAt;
        });

        var report = await desk.AgentApi.Get("/support/sla-report").Ok();
        var items = report["items"]!.AsArray();
        Assert.Equal(3, items.Count);
        Assert.Equal(["IT-1:resolution", "IT-1:first_response", "IT-2:first_response"],
            items.Select(i => $"{i!["issue"]!["key"]!.GetValue<string>()}:{i["target"]!.GetValue<string>()}"));
        var missed = items[1]!;
        Assert.Equal("missed", missed["state"]!.GetValue<string>());
        Assert.Equal(3.0, missed["overdue_hours"]!.GetValue<double>());
        Assert.NotNull(missed["met_at"]);
        Assert.Equal("Acme", missed["client"]!["name"]!.GetValue<string>());
        Assert.Equal("L1", missed["level"]!.GetValue<string>());
        Assert.Equal("Ticket 1", missed["issue"]!["title"]!.GetValue<string>());
        Assert.Equal("todo", missed["issue"]!["status"]!["category"]!.GetValue<string>());
        // The desk's name and the status's name are different columns of the same row.
        Assert.Equal("""{"key":"IT","name":"IT help"}""", missed["project"]!.ToJsonString());
        Assert.NotEqual("IT help", missed["issue"]!["status"]!["name"]!.GetValue<string>());
        var breached = items[0]!;
        Assert.Equal("breached", breached["state"]!.GetValue<string>());
        Assert.Equal(10.0, breached["overdue_hours"]!.GetValue<double>());
        Assert.Null(breached["met_at"]);
        Assert.Equal(5.0, items[2]!["overdue_hours"]!.GetValue<double>());
        Assert.Null(items[2]!["client"]);
        Assert.Equal(2, report["summary"]!["L1"]!.GetValue<int>());
        Assert.Equal(1, report["summary"]!["L2"]!.GetValue<int>());
        Assert.Equal(0, report["summary"]!["L3"]!.GetValue<int>());
        Assert.Equal(3, report["total"]!.GetValue<int>());

        // One page at a time: the total and the summary still count every item.
        static List<string> Keys(JsonNode node) => node["items"]!.AsArray().Select(i => i!["issue"]!["key"]!.GetValue<string>()).ToList();
        var page = await desk.AgentApi.Get("/support/sla-report?limit=2").Ok();
        Assert.Equal(["IT-1", "IT-1"], Keys(page));
        Assert.Equal(3, page["total"]!.GetValue<int>());
        Assert.Equal(report["summary"]!.ToJsonString(), page["summary"]!.ToJsonString());
        var rest = await desk.AgentApi.Get("/support/sla-report?limit=2&offset=2").Ok();
        Assert.Equal(["IT-2"], Keys(rest));
        Assert.Equal(3, rest["total"]!.GetValue<int>());
        Assert.Empty((await desk.AgentApi.Get("/support/sla-report?offset=3").Ok())["items"]!.AsArray());
        foreach (var bad in new[] { "limit=0", "limit=1001", "offset=-1", "offset=1000001" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await Status(desk.AgentApi.Get($"/support/sla-report?{bad}")));

        static int Count(JsonNode node) => node["items"]!.AsArray().Count;
        Assert.Equal(1, Count(await desk.AgentApi.Get("/support/sla-report?level=L2").Ok()));
        Assert.Equal(2, Count(await desk.AgentApi.Get($"/support/sla-report?client_id={acme.Id}").Ok()));
        Assert.Equal(1, Count(await desk.AgentApi.Get("/support/sla-report?client_id=none").Ok()));
        Assert.Equal(3, Count(await desk.AgentApi.Get("/support/sla-report?project_key=it").Ok()));
        Assert.Equal(0, Count(await desk.AgentApi.Get("/support/sla-report?project_key=HR").Ok()));
        var dueDay = Planwise.Services.Support.LocalDate(Env.Settings, now.AddHours(-20));
        var onDay = await desk.AgentApi.Get($"/support/sla-report?from={Iso(dueDay)}&to={Iso(dueDay)}").Ok();
        Assert.Contains(onDay["items"]!.AsArray(), i => i!["target"]!.GetValue<string>() == "first_response" && i["issue"]!["key"]!.GetValue<string>() == "IT-1");
        Assert.Equal(0, Count(await desk.AgentApi.Get($"/support/sla-report?from={Iso(Env.Settings.Today().AddDays(1))}").Ok()));
        Assert.Equal("level", await FirstField(await desk.AgentApi.Get("/support/sla-report?level=L0")));
        Assert.Equal("client_id", await FirstField(await desk.AgentApi.Get("/support/sla-report?client_id=x")));
        Assert.Equal("to", await FirstField(await desk.AgentApi.Get("/support/sla-report?from=2026-12-02&to=2026-12-01")));

        // Only desks the person can see.
        var outsider = await As(await MakeUser("outsider@example.com"));
        var hidden = await outsider.Get("/support/sla-report").Ok();
        Assert.Equal("""{"items":[],"summary":{"L1":0,"L2":0,"L3":0},"total":0}""", hidden.ToJsonString());
        Assert.Equal(3, Count(await desk.BossApi.Get("/support/sla-report").Ok()));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(desk.RequesterApi.Get("/support/sla-report")));
    }

    // --- 7. time report -----------------------------------------------------------------------------

    [Fact]
    public async Task TheTimeReportSplitsSupportAndImplementationByClient()
    {
        var desk = await SetUp();
        var acme = await MakeClient("Acme");
        var beta = await MakeClient("Beta");
        await Raise(desk.RequesterApi, desk.TypeId);
        await desk.AgentApi.Patch("/issues/IT-1/ticket", new { client_id = acme.Id }).Ok();
        // An implementation project for Beta, and a plain issue on the desk (no project client).
        var app = await MakeProject("APP", new Dictionary<User, string> { [desk.Agent] = "member", [desk.Admin] = "member" }, "Beta app");
        await SetProjectClient(app, beta);
        await desk.AgentApi.Post("/projects/APP/issues", new { title = "Build login" }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Post("/projects/IT/issues", new { title = "Desk housekeeping" }).Ok(HttpStatusCode.Created);

        var today = Env.Settings.Today();
        var yesterday = today.AddDays(-1);
        await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 1.25, log_date = Iso(yesterday) }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Post("/issues/IT-1/time-logs", new { hours = 0.33, log_date = Iso(yesterday) }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Post("/issues/APP-1/time-logs", new { hours = 3, log_date = Iso(yesterday) }).Ok(HttpStatusCode.Created);
        await desk.AgentApi.Post("/issues/IT-2/time-logs", new { hours = 0.5, log_date = Iso(today) }).Ok(HttpStatusCode.Created);
        await desk.AdminApi.Post("/issues/IT-1/time-logs", new { hours = 2, log_date = Iso(yesterday) }).Ok(HttpStatusCode.Created);
        await desk.AdminApi.Post("/issues/APP-1/time-logs", new { hours = 1.1, log_date = Iso(today.AddDays(-40)) }).Ok(HttpStatusCode.Created);

        var range = $"from={Iso(today.AddDays(-7))}&to={Iso(today)}";
        var report = await desk.BossApi.Get($"/support/time-report?{range}").Ok();
        var rows = report["rows"]!.AsArray();
        Assert.Equal(
            [$"{Iso(yesterday)}|Agent Smith|Acme|support|1.58", $"{Iso(yesterday)}|Agent Smith|Beta|implementation|3",
             $"{Iso(yesterday)}|Desk Lead|Acme|support|2", $"{Iso(today)}|Agent Smith|-|implementation|0.5"],
            rows.Select(r => string.Join('|', r!["date"]!.GetValue<string>(), r["user"]!["display_name"]!.GetValue<string>(),
                r["client"]?["name"]!.GetValue<string>() ?? "-", r["kind"]!.GetValue<string>(),
                r["hours"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture))));

        var days = report["by_user_day"]!.AsArray();
        Assert.Equal(3, days.Count);
        var agentYesterday = days[0]!;
        Assert.Equal("Agent Smith", agentYesterday["user"]!["display_name"]!.GetValue<string>());
        Assert.Equal(1.58, agentYesterday["support_hours"]!.GetValue<double>());
        Assert.Equal(3.0, agentYesterday["implementation_hours"]!.GetValue<double>());
        Assert.Equal(4.58, agentYesterday["total_hours"]!.GetValue<double>());
        Assert.Equal(["Acme", "Beta"], agentYesterday["clients"]!.AsArray().Select(c => c!["client"]!["name"]!.GetValue<string>()));
        Assert.Equal(3.0, agentYesterday["clients"]![1]!["implementation_hours"]!.GetValue<double>());

        var byClient = report["by_client"]!.AsArray();
        Assert.Equal(["Acme", "Beta", "-"], byClient.Select(c => c!["client"]?["name"]!.GetValue<string>() ?? "-"));
        Assert.Equal(3.58, byClient[0]!["support_hours"]!.GetValue<double>());
        Assert.Equal(3.58, byClient[0]!["total_hours"]!.GetValue<double>());
        Assert.Equal(3.0, byClient[1]!["implementation_hours"]!.GetValue<double>());
        Assert.Equal(3.58, report["totals"]!["support_hours"]!.GetValue<double>());
        Assert.Equal(3.5, report["totals"]!["implementation_hours"]!.GetValue<double>());
        Assert.Equal(7.08, report["totals"]!["total_hours"]!.GetValue<double>());

        // Without the detail rows the rest is the same.
        var brief = await desk.BossApi.Get($"/support/time-report?{range}&include_rows=false").Ok();
        Assert.False(brief.AsObject().ContainsKey("rows"));
        var withoutRows = report.DeepClone().AsObject();
        withoutRows.Remove("rows");
        Assert.Equal(withoutRows.ToJsonString(), brief.ToJsonString());
        Assert.Equal(report.ToJsonString(), (await desk.BossApi.Get($"/support/time-report?{range}&include_rows=true").Ok()).ToJsonString());
        Assert.Equal("include_rows", await FirstField(await desk.BossApi.Get($"/support/time-report?{range}&include_rows=maybe")));

        // Filters: a person (admins only), a client, or no client.
        var lead = await desk.BossApi.Get($"/support/time-report?{range}&user_id={desk.Admin.Id}").Ok();
        Assert.Equal(2.0, lead["totals"]!["total_hours"]!.GetValue<double>());
        var acmeOnly = await desk.BossApi.Get($"/support/time-report?{range}&client_id={acme.Id}").Ok();
        Assert.Equal(3.58, acmeOnly["totals"]!["total_hours"]!.GetValue<double>());
        var noClient = await desk.BossApi.Get($"/support/time-report?{range}&client_id=none").Ok();
        Assert.Equal(0.5, noClient["totals"]!["total_hours"]!.GetValue<double>());
        var older = await desk.BossApi.Get($"/support/time-report?from={Iso(today.AddDays(-92))}&to={Iso(today)}").Ok();
        Assert.Equal(8.18, older["totals"]!["total_hours"]!.GetValue<double>());

        // Everyone else sees only their own time, whatever user_id says.
        var own = await desk.AgentApi.Get($"/support/time-report?{range}&user_id={desk.Admin.Id}").Ok();
        Assert.Equal(5.08, own["totals"]!["total_hours"]!.GetValue<double>());
        Assert.All(own["rows"]!.AsArray(), r => Assert.Equal(desk.Agent.Id.ToString(), r!["user"]!["id"]!.GetValue<string>()));
        var empty = await (await As(await MakeUser("idle@example.com"))).Get($"/support/time-report?{range}").Ok();
        Assert.Empty(empty["rows"]!.AsArray());
        Assert.Equal(0.0, empty["totals"]!["total_hours"]!.GetValue<double>());
    }

    [Fact]
    public async Task TheTimeReportNeedsABoundedRange()
    {
        var api = await As(await MakeUser("staff@example.com"));
        Assert.Equal("from", await FirstField(await api.Get("/support/time-report?to=2026-12-01")));
        Assert.Equal("to", await FirstField(await api.Get("/support/time-report?from=2026-12-01")));
        Assert.Equal("to", await FirstField(await api.Get("/support/time-report?from=2026-12-02&to=2026-12-01")));
        // 2026-09-01 to 2026-12-02 is 92 days apart; one more is too many.
        await api.Get("/support/time-report?from=2026-09-01&to=2026-12-02").Ok();
        var tooLong = await api.Get("/support/time-report?from=2026-09-01&to=2026-12-03");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal("to", await FirstField(tooLong));
        Assert.Equal("client_id", await FirstField(await api.Get("/support/time-report?from=2026-12-01&to=2026-12-01&client_id=nobody")));
        Assert.Equal("user_id", await FirstField(await api.Get("/support/time-report?from=2026-12-01&to=2026-12-01&user_id=nobody")));
        var requester = await As(await MakeUser("asker@example.com", accountType: "requester"));
        Assert.Equal(HttpStatusCode.Forbidden, await Status(requester.Get("/support/time-report?from=2026-12-01&to=2026-12-01")));
    }
}
