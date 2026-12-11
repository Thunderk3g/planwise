using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Services;

namespace Planwise.Cli;

/// <summary>
/// Demo data for development and pilots: <c>cli seed-demo</c> (refused in production).
///
/// Creates a few people, two team projects plus the feedback project, labels, a sprint and a
/// spread of items in English, Nepali and Nepali written in Latin letters, then the planning
/// demo (<see cref="DemoPlan"/>): groups, teams, a flagship project with phases, task lists,
/// time logs and the rest, and two projects built from the template gallery. Operations also
/// gets a service desk with request types and a few tickets from a portal-only requester.
/// Support operations add clients, SLA levels, an escalation contact and time logged on
/// tickets (<see cref="SupportOperationsAsync"/>).
/// Safe to run twice: existing people and projects are kept. Port of app/demo.py.
/// </summary>
public static class Demo
{
    public const string DefaultPassword = "demo password 1";
    public const string AdminEmail = "demo-admin@example.com";
    public const string RequesterEmail = "demo-requester@example.com";
    public const string SecondRequesterEmail = "hari@example.com";
    public const string DeskKey = "OPS";

    public static readonly (string Email, string Name, bool Admin)[] People =
    [
        (AdminEmail, "Sita Admin", true),
        ("asha@example.com", "Asha Gurung", false),
        ("bikash@example.com", "Bikash Shrestha", false),
        ("chandra@example.com", "Chandra Rai", false),
        ("deepa@example.com", "Deepa Thapa", false),
        ("esha@example.com", "Esha Karki", false),
        ("firoz@example.com", "Firoz Ansari", false),
    ];

    public static readonly (string Key, string Name, string Description, (string Email, string Role)[] Members)[] TeamProjects =
    [
        ("MKT", "Marketing", "Campaigns, social media and events.",
            [("asha@example.com", "admin"), ("bikash@example.com", "member"), ("deepa@example.com", "viewer")]),
        ("OPS", "Operations", "Office, purchasing and IT requests.",
            [("chandra@example.com", "admin"), ("asha@example.com", "member")]),
    ];

    public static readonly Dictionary<string, (string Name, string Color)[]> Labels = new()
    {
        ["MKT"] = [("Social", "blue"), ("Event", "purple"), ("Print", "orange")],
        ["OPS"] = [("IT", "teal"), ("Purchase", "green")],
    };

    public sealed record DemoIssue(string Title, string Type, string Status, string? Assignee, int Priority, int DueIn, string[] Labels);

    public static readonly Dictionary<string, DemoIssue[]> Items = new()
    {
        ["MKT"] =
        [
            new("Dashain campaign plan", "epic", "In Progress", "asha@example.com", 2, 10, ["Social"]),
            new("दशैं शुभकामना पोस्ट तयार गर्नुहोस्", "task", "To Do", "bikash@example.com", 2, 3, ["Social"]),
            new("Print flyers for the Pokhara event", "task", "In Progress", "bikash@example.com", 3, 6, ["Print", "Event"]),
            new("Karyakram ko budget banaune", "task", "To Do", "asha@example.com", 2, -1, ["Event"]),
            new("Website banner shows the old logo", "bug", "To Do", null, 1, 1, []),
            new("Customer story video", "story", "Done", "asha@example.com", 3, -5, ["Social"]),
            new("Book the hall for the launch", "task", "Done", "bikash@example.com", 4, -10, ["Event"]),
        ],
        ["OPS"] =
        [
            new("Order new printer toner", "task", "To Do", "chandra@example.com", 3, 2, ["Purchase"]),
            new("Wi-Fi drops in the meeting room", "bug", "In Progress", "chandra@example.com", 1, 0, ["IT"]),
            new("नयाँ कर्मचारीको ल्यापटप सेटअप", "task", "To Do", "asha@example.com", 2, 4, ["IT"]),
        ],
    };

    // --- service desk (docs/ticketing.md) -----------------------------------------------------

    public const string PortalIntro =
        "Ask the Operations team for help with **IT problems**, **purchases** and **new starters**.\n\n" +
        "We answer IT problems within 4 hours on working days. For anything urgent, call extension 200.";

    public sealed record DemoRequestType(string Name, string Description, string FormHint, int Priority, int FirstResponseHours, int ResolutionHours, string? Assignee, string Level);

    public static readonly DemoRequestType[] RequestTypes =
    [
        new("IT problem", "Laptop, printer, Wi-Fi or email not working.",
            "Tell us which device it is and what you see on the screen.", 2, 4, 24, "chandra@example.com", "L1"),
        new("Purchase request", "Office supplies, equipment and software.",
            "Add a link to the item and say who approved the cost.", 3, 8, 72, null, "L1"),
        new("New starter setup", "A laptop, email and access for someone joining.",
            "Give the person's name, start date and team.", 3, 24, 120, "asha@example.com", "L2"),
    ];

    // --- support operations (docs/support-operations.md) ----------------------------------------

    /// <summary>The clients, and the projects that are implementation work for them.</summary>
    public static readonly (string Name, string[] Projects)[] DemoClients =
    [
        ("Everest Insurance", ["APP"]),
        ("Himalayan Bank", ["WEB"]),
        ("Lumbini Traders", []),
    ];

    /// <summary>SLA targets per level on the Operations desk: (level, first response, resolution) in hours.</summary>
    public static readonly (string Level, int FirstResponse, int Resolution)[] Levels =
    [
        ("L1", 4, 24),
        ("L2", 8, 48),
        ("L3", 24, 120),
    ];

    private static async Task<User> UserAsync(PlanwiseDb db, string email, string name, string password, bool admin, string accountType = "staff") =>
        await Common.FindUserByEmailAsync(db, email) ?? await Commands.AddUserAsync(db, email, name, password, admin, accountType);

    /// <summary>Seeds the demo in one transaction and returns the message the command prints.</summary>
    public static async Task<string> SeedDemoAsync(Settings settings, string password)
    {
        var today = settings.Today();
        await using var db = JobsDb.Create(settings);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var users = new Dictionary<string, User>();
        foreach (var (email, name, admin) in People)
            users[email] = await UserAsync(db, email, name, password, admin);
        await db.SaveChangesAsync();
        var adminUser = users[AdminEmail];
        if (!await db.Projects.AnyAsync(p => p.Key == Commands.FeedbackKey))
            await Projects.CreateProjectAsync(db, adminUser.Id, Commands.FeedbackKey, "Planwise feedback",
                "Team leads file their use cases here before rollout.");
        var created = 0;
        foreach (var (key, name, description, members) in TeamProjects)
        {
            if (await db.Projects.AnyAsync(p => p.Key == key)) continue;
            created += await TeamProjectAsync(db, users, today, key, name, description, members);
        }
        created += await DemoPlan.SeedPlanAsync(db, settings, users, today);
        created += await ServiceDeskAsync(db, settings, users, password);
        created += await SupportOperationsAsync(db, settings, users, password, today);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return $"Demo data ready ({created} new items). " +
            $"Sign in as {AdminEmail} with the password you chose, or as {RequesterEmail} to see the portal.";
    }

    private static async Task<int> TeamProjectAsync(
        PlanwiseDb db, Dictionary<string, User> users, DateOnly today,
        string key, string name, string description, (string Email, string Role)[] members)
    {
        var admin = users[AdminEmail];
        var project = await Projects.CreateProjectAsync(db, admin.Id, key, name, description);
        project.SprintsEnabled = key == "MKT";
        foreach (var (email, role) in members)
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = users[email].Id, Role = role });
        var labels = new Dictionary<string, Label>();
        foreach (var (labelName, color) in Labels[key])
        {
            var label = new Label { ProjectId = project.Id, Name = labelName, Color = color };
            db.Labels.Add(label);
            labels[labelName] = label;
        }
        await db.SaveChangesAsync();
        var statuses = await db.Statuses.Where(s => s.ProjectId == project.Id).ToDictionaryAsync(s => s.Name);
        Sprint? sprint = null;
        if (key == "MKT")
        {
            sprint = new Sprint
            {
                ProjectId = project.Id,
                Name = "Sprint 1",
                Goal = "Ready for Dashain",
                State = "active",
                StartDate = today.AddDays(-3),
                EndDate = today.AddDays(11),
                StartedAt = DateTime.UtcNow,
            };
            db.Sprints.Add(sprint);
            await db.SaveChangesAsync();
        }
        var locked = await Workflow.LockProjectAsync(db, project.Id);
        Guid? epicId = null;
        var created = 0;
        foreach (var item in Items[key])
        {
            var issue = await Issues.InsertIssueAsync(db, locked, admin.Id, new IssueInput
            {
                Title = item.Title,
                Type = item.Type,
                DescriptionMd = "",
                StatusId = statuses[item.Status].Id,
                Priority = item.Priority,
                AssigneeId = item.Assignee is null ? null : users[item.Assignee].Id,
                DueDate = today.AddDays(item.DueIn),
                ParentId = item.Type != "epic" && key == "MKT" ? epicId : null,
                SprintId = sprint is not null && item.Type != "epic" && item.Status != "Done" ? sprint.Id : null,
                LabelIds = [.. item.Labels.Select(l => labels[l].Id)],
            });
            if (item.Type == "epic") epicId = issue.Id;
            created++;
        }
        var second = await db.Issues.FirstOrDefaultAsync(i => i.ProjectId == project.Id && i.Number == 2);
        if (second is not null)
            db.Comments.Add(new Comment
            {
                IssueId = second.Id,
                AuthorId = users["asha@example.com"].Id,
                BodyMd = $"@[Bikash](user:{users["bikash@example.com"].Id}) please use the new brand colours.",
            });
        await db.SaveChangesAsync();
        return created;
    }

    /// <summary>
    /// Turns Operations into a service desk with request types, a portal-only requester (not a
    /// member) and tickets in different states. Skipped when the desk is already set up.
    /// Returns the tickets created.
    /// </summary>
    private static async Task<int> ServiceDeskAsync(PlanwiseDb db, Settings settings, Dictionary<string, User> users, string password)
    {
        var requester = await UserAsync(db, RequesterEmail, "Gita Poudel", password, admin: false, accountType: "requester");
        await db.SaveChangesAsync();
        var found = await db.Projects.FirstOrDefaultAsync(p => p.Key == DeskKey);
        if (found is null || found.ServiceDeskEnabled || await db.RequestTypes.AnyAsync(t => t.ProjectId == found.Id)) return 0;
        var admin = users[AdminEmail];
        var chandra = users["chandra@example.com"];
        var asha = users["asha@example.com"];
        var project = await Workflow.LockProjectAsync(db, found.Id);
        project.ServiceDeskEnabled = true;
        project.PortalIntro = PortalIntro;
        Projects.Touch(project);
        Common.Audit(db, admin.Id, "project.service_desk_updated", "project", project.Id, null, new { enabled = true, portal_intro = true });

        var types = new Dictionary<string, RequestType>();
        for (var position = 0; position < RequestTypes.Length; position++)
        {
            var spec = RequestTypes[position];
            var type = new RequestType
            {
                ProjectId = project.Id,
                Name = spec.Name,
                Description = spec.Description,
                FormHint = spec.FormHint,
                DefaultPriority = (short)spec.Priority,
                FirstResponseHours = spec.FirstResponseHours,
                ResolutionHours = spec.ResolutionHours,
                DefaultAssigneeId = spec.Assignee is null ? null : users[spec.Assignee].Id,
                DefaultLevel = spec.Level,
                Position = position,
            };
            db.RequestTypes.Add(type);
            Common.Audit(db, admin.Id, "request_type.created", "request_type", type.Id, null, new { name = spec.Name });
            types[spec.Name] = type;
        }
        await db.SaveChangesAsync();

        var statuses = await db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).ToListAsync();
        var inProgress = statuses.First(s => s.Category == "in_progress");
        var done = statuses.First(s => s.Category == "done");
        var now = DateTime.UtcNow;

        // 1. New: raised a little while ago, nobody has answered yet.
        await RaiseAsync(db, settings, project, types["IT problem"], requester,
            "Printer on the second floor jams every morning",
            "The big printer near the stairs jams on the first job of the day. After clearing it twice it works.",
            now.AddMinutes(-90));

        // 2. Under way: a public reply from the agent and an internal note the requester never sees.
        var (mail, mailTicket) = await RaiseAsync(db, settings, project, types["IT problem"], requester,
            "Email on my phone stopped syncing",
            "Since yesterday my work email does not update on my phone. The laptop is fine.",
            now.AddHours(-5));
        await Issues.ApplyStatusAsync(db, settings, project, mail, inProgress, chandra.Id, chandra.DisplayName);
        await CommentAsync(db, settings, project, mail, mailTicket, chandra,
            "Thanks Gita. Please remove the account from the phone and add it again, then tell us if it syncs.",
            now.AddHours(-4), isInternal: false);
        await CommentAsync(db, settings, project, mail, mailTicket, chandra,
            "Third phone this week after the mail server update. If re-adding fails, reset the device token.",
            now.AddHours(-3.5), isInternal: true);

        // 3. Resolved in time and rated by the requester.
        var (headset, headsetTicket) = await RaiseAsync(db, settings, project, types["Purchase request"], requester,
            "Order a headset for calls",
            "I take customer calls all day and need a headset with a microphone. My manager approved it.",
            now.AddDays(-2));
        await CommentAsync(db, settings, project, headset, headsetTicket, asha,
            "Ordered today. It should arrive on Thursday and we will bring it to your desk.",
            headsetTicket.CreatedAt.AddHours(3), isInternal: false);
        await Issues.ApplyStatusAsync(db, settings, project, headset, done, asha.Id, asha.DisplayName);
        headset.ResolvedAt = headsetTicket.CreatedAt.AddHours(30);
        headsetTicket.Satisfaction = 5;
        headsetTicket.SatisfactionComment = "Quick and friendly, thank you!";
        headsetTicket.RatedAt = now.AddHours(-12);
        headsetTicket.UpdatedAt = now.AddHours(-12);
        Issues.Event(db, headset, requester.Id, "field_changed", "satisfaction", null, JsonValue.Create(5));

        // 4. Still waiting: the first-response target has passed.
        await RaiseAsync(db, settings, project, types["New starter setup"], requester,
            "Laptop and email for Sunita, who starts on Sunday",
            "Sunita Lama joins the call centre team on Sunday. She needs a laptop, an email account and the shared drive.",
            now.AddHours(-30));

        await db.SaveChangesAsync();
        return 4;
    }

    /// <summary>
    /// Clients for the requesters, the implementation projects and the tickets; SLA levels and
    /// an escalation contact on the Operations desk; two tickets from a second client; and time
    /// logged on tickets. Clients are matched by name; the rest is skipped once the desk has
    /// SLA levels. Returns the new items.
    /// </summary>
    private static async Task<int> SupportOperationsAsync(PlanwiseDb db, Settings settings, Dictionary<string, User> users, string password, DateOnly today)
    {
        var created = 0;
        var clients = new Dictionary<string, Client>();
        foreach (var (name, projectKeys) in DemoClients)
        {
            var lowered = name.ToLower();
            var client = await db.Clients.FirstOrDefaultAsync(c => c.Name.ToLower() == lowered);
            if (client is null)
            {
                client = new Client { Name = name };
                db.Clients.Add(client);
                await db.SaveChangesAsync();
                Common.Audit(db, users[AdminEmail].Id, "client.created", "client", client.Id, null, new { name });
                created++;
            }
            clients[name] = client;
            foreach (var key in projectKeys)
            {
                var implementation = await db.Projects.FirstOrDefaultAsync(p => p.Key == key);
                if (implementation is not null && implementation.ClientId is null) implementation.ClientId = client.Id;
            }
        }
        var gita = await UserAsync(db, RequesterEmail, "Gita Poudel", password, admin: false, accountType: "requester");
        gita.ClientId ??= clients["Everest Insurance"].Id;
        var hari = await UserAsync(db, SecondRequesterEmail, "Hari Bhandari", password, admin: false, accountType: "requester");
        hari.ClientId ??= clients["Himalayan Bank"].Id;
        await db.SaveChangesAsync();

        var desk = await db.Projects.FirstOrDefaultAsync(p => p.Key == DeskKey && p.ServiceDeskEnabled);
        if (desk is null || await db.SupportLevels.AnyAsync(l => l.ProjectId == desk.Id)) return created;
        var admin = users[AdminEmail];
        var chandra = users["chandra@example.com"];
        var asha = users["asha@example.com"];
        var project = await Workflow.LockProjectAsync(db, desk.Id);
        foreach (var (level, firstResponse, resolution) in Levels)
            db.SupportLevels.Add(new SupportLevel { ProjectId = project.Id, Level = level, FirstResponseHours = firstResponse, ResolutionHours = resolution });
        db.EscalationContacts.Add(new EscalationContact { ProjectId = project.Id, UserId = admin.Id });
        Common.Audit(db, admin.Id, "project.service_desk_updated", "project", project.Id, null,
            new { levels = Levels.Select(l => l.Level).ToList(), escalation_user_ids = 1 });
        var types = await db.RequestTypes.Where(t => t.ProjectId == project.Id).ToDictionaryAsync(t => t.Name);
        foreach (var spec in RequestTypes)
            if (types.TryGetValue(spec.Name, out var type)) type.DefaultLevel = spec.Level;
        await db.SaveChangesAsync();

        // Tickets raised before the levels existed take their client and level now. A target
        // that is already met keeps its due time, as when an agent changes the level.
        var requesters = await db.Users.Where(u => u.AccountType == "requester").ToDictionaryAsync(u => u.Id);
        var existing = await (from t in db.Tickets
                              join i in db.Issues on t.IssueId equals i.Id
                              where t.ProjectId == project.Id
                              select new { t, i }).ToListAsync();
        var byId = types.Values.ToDictionary(t => t.Id);
        foreach (var row in existing)
        {
            var type = row.t.RequestTypeId is { } tid ? byId.GetValueOrDefault(tid) : null;
            row.t.ClientId ??= requesters.GetValueOrDefault(row.t.RequesterId)?.ClientId ?? project.ClientId;
            row.t.Level = type?.DefaultLevel ?? "L1";
            var (firstResponseDue, resolutionDue) = await Tickets.DueTimesAsync(db, project.Id, type, row.t.Level, row.t.CreatedAt);
            if (row.t.FirstRespondedAt is null) row.t.FirstResponseDueAt = firstResponseDue;
            if (row.i.ResolvedAt is null) row.t.ResolutionDueAt = resolutionDue;
        }
        await db.SaveChangesAsync();

        var statuses = await db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).ToListAsync();
        var inProgress = statuses.First(s => s.Category == "in_progress");
        var done = statuses.First(s => s.Category == "done");
        var now = DateTime.UtcNow;

        // 5. From the bank: answered late (a missed first response), then resolved in time.
        var (drive, driveTicket) = await RaiseAsync(db, settings, project, types["IT problem"], hari,
            "Cannot open the shared drive from the branch office",
            "Since the network change on Sunday the shared drive asks for a password and then fails.",
            now.AddDays(-3));
        await CommentAsync(db, settings, project, drive, driveTicket, chandra,
            "Sorry for the wait, Hari. We have reset the drive permissions for the branch. Please try again.",
            driveTicket.CreatedAt.AddHours(6), isInternal: false);
        await Issues.ApplyStatusAsync(db, settings, project, drive, done, chandra.Id, chandra.DisplayName);
        drive.ResolvedAt = driveTicket.CreatedAt.AddHours(20);

        // 6. From the bank: escalated to L2 and past its resolution target.
        var (vpn, vpnTicket) = await RaiseAsync(db, settings, project, types["IT problem"], hari,
            "VPN disconnects every hour",
            "The VPN drops every hour on the dot and I lose my session in the core banking screen.",
            now.AddDays(-3).AddHours(2));
        await Issues.ApplyStatusAsync(db, settings, project, vpn, inProgress, chandra.Id, chandra.DisplayName);
        await CommentAsync(db, settings, project, vpn, vpnTicket, chandra,
            "We can see the drops in the firewall log. We are checking it with the internet provider.",
            vpnTicket.CreatedAt.AddHours(2), isInternal: false);
        vpnTicket.Level = "L2";
        vpnTicket.ResolutionDueAt = (await Tickets.DueTimesAsync(db, project.Id, types["IT problem"], "L2", vpnTicket.CreatedAt)).Resolution;
        Issues.Event(db, vpn, chandra.Id, "field_changed", "level", JsonValue.Create("L1"), JsonValue.Create("L2"));
        created += 2;

        // Hours spent on the tickets (support work).
        var keys = await db.Issues.Where(i => i.ProjectId == project.Id).ToDictionaryAsync(i => i.Title);
        foreach (var (title, email, daysAgo, hours, note) in new[]
                 {
                     ("Email on my phone stopped syncing", "chandra@example.com", 0, 0.5m, "Checked the mail server log"),
                     ("Order a headset for calls", "asha@example.com", 2, 1m, "Compared three headsets and ordered one"),
                     ("Cannot open the shared drive from the branch office", "chandra@example.com", 3, 2.5m, "Traced the permission change"),
                     ("Cannot open the shared drive from the branch office", "chandra@example.com", 2, 1m, "Reset branch permissions"),
                     ("VPN disconnects every hour", "chandra@example.com", 2, 1.5m, "Read the firewall log"),
                     ("VPN disconnects every hour", "asha@example.com", 1, 2m, "Call with the internet provider"),
                 })
        {
            if (!keys.TryGetValue(title, out var issue)) continue;
            db.TimeLogs.Add(new TimeLog
            {
                ProjectId = project.Id,
                IssueId = issue.Id,
                UserId = users[email].Id,
                LogDate = today.AddDays(-daysAgo),
                Hours = hours,
                Note = note,
            });
            created++;
        }
        await db.SaveChangesAsync();
        return created;
    }

    /// <summary>The issue and ticket row, as Tickets.CreateTicketAsync makes them, raised at <paramref name="at"/>.</summary>
    private static async Task<(Issue Issue, Ticket Ticket)> RaiseAsync(
        PlanwiseDb db, Settings settings, Project project, RequestType type, User requester, string title, string description, DateTime at)
    {
        // The default assignee may have left the desk since the type was set up.
        Guid? assignee = type.DefaultAssigneeId is { } a && await Projects.IsMemberAsync(db, project.Id, a) ? a : null;
        var issue = await Issues.InsertIssueAsync(db, project, requester.Id, new IssueInput
        {
            Title = title,
            DescriptionMd = description,
            Type = "task",
            Priority = type.DefaultPriority,
            AssigneeId = assignee,
            ReporterId = requester.Id,
        });
        issue.CreatedAt = at;
        issue.UpdatedAt = at;
        var (firstResponseDue, resolutionDue) = await Tickets.DueTimesAsync(db, project.Id, type, type.DefaultLevel, at);
        var ticket = new Ticket
        {
            IssueId = issue.Id,
            ProjectId = project.Id,
            RequestTypeId = type.Id,
            RequesterId = requester.Id,
            ClientId = requester.ClientId ?? project.ClientId,
            Level = type.DefaultLevel,
            FirstResponseDueAt = firstResponseDue,
            ResolutionDueAt = resolutionDue,
            WaitingOn = "agent",
            LastPublicActivityAt = at,
            CreatedAt = at,
            UpdatedAt = at,
        };
        db.Tickets.Add(ticket);
        await db.SaveChangesAsync();
        var recipients = assignee is not null
            ? [assignee]
            : await (from m in db.ProjectMembers
                     join u in db.Users on m.UserId equals u.Id
                     where m.ProjectId == project.Id && m.Role == "admin" && u.IsActive
                     select (Guid?)m.UserId).ToListAsync();
        await Notify.SendAsync(db, settings, "ticket_created", recipients, requester.Id, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["title"] = issue.Title,
                ["issue_title"] = issue.Title,
                ["actor_name"] = requester.DisplayName,
                ["requester_name"] = requester.DisplayName,
                ["request_type"] = type.Name,
            });
        return (issue, ticket);
    }

    /// <summary>
    /// An agent's comment on a ticket. A public reply meets the first-response target, waits on
    /// the requester and notifies them (Tickets.OnCommentAddedAsync); an internal note changes nothing.
    /// </summary>
    private static async Task CommentAsync(
        PlanwiseDb db, Settings settings, Project project, Issue issue, Ticket ticket, User agent, string body, DateTime at, bool isInternal)
    {
        var comment = new Comment { IssueId = issue.Id, AuthorId = agent.Id, BodyMd = body, IsInternal = isInternal, CreatedAt = at, UpdatedAt = at };
        db.Comments.Add(comment);
        await db.SaveChangesAsync();
        Issues.Event(db, issue, agent.Id, "comment_added", @new: new JsonObject { ["comment_id"] = comment.Id.ToString() });
        if (isInternal) return;
        ticket.FirstRespondedAt ??= at;
        ticket.WaitingOn = "requester";
        ticket.LastPublicActivityAt = at;
        ticket.UpdatedAt = at;
        await Notify.SendAsync(db, settings, "ticket_reply", [ticket.RequesterId], agent.Id, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["title"] = issue.Title,
                ["issue_title"] = issue.Title,
                ["author_name"] = agent.DisplayName,
                ["actor_name"] = agent.DisplayName,
                ["excerpt"] = Tickets.Excerpt(body),
            },
            ticketIssueId: issue.Id);
    }
}
