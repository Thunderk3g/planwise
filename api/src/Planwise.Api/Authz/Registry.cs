namespace Planwise.Authz;

/// <summary>
/// The action registry: one entry per thing a person can do (architecture.md 4.1, D4).
///
/// Every /api/v1 endpoint declares exactly one action with <c>.Action("...")</c>, except the
/// public routes in <see cref="Http.SessionMiddleware.PublicPaths"/>. A route-walk test
/// enforces this, and the permission-matrix tests are generated from this registry.
///
/// Resources and the route values they read:
///   user            any signed-in person; no project involved
///   global_admin    global Admins only
///   project         {key}
///   issue           {issue_key} (for example MKT-42)
///   comment         {comment_id}
///   attachment      {attachment_id}
///   status, label, sprint, phase, task_list, time_log, page, field, rule, request_type, meeting
///                   {key} and the matching {&lt;name&gt;_id}
///   calendar_event  {key} and {event_id}
///   portal_desk     {key}: a service desk project open to every signed-in person
///   portal_ticket   {issue_key}: a ticket the signed-in person raised
///   portal_attachment {attachment_id}: a file the person uploaded, or one on their ticket
///                   that is not on an internal note
///
/// Capability:
///   "ai"            the optional Meetings and AI feature. On top of the role, the person must
///                   be a global Admin or have been named by one on the People screen.
/// </summary>
public static class Registry
{
    public static readonly IReadOnlyDictionary<string, int> RoleRank = new Dictionary<string, int>
    {
        ["viewer"] = 1, ["member"] = 2, ["admin"] = 3,
    };

    public static readonly HashSet<string> ProjectResources =
    [
        "project", "issue", "comment", "attachment", "status", "label", "sprint",
        "phase", "task_list", "time_log", "page", "field", "rule", "request_type", "meeting",
        "calendar_event",
    ];

    public static readonly HashSet<string> PortalResources = ["portal_desk", "portal_ticket", "portal_attachment"];

    private static ActionDef User(string name, bool write = false, bool requester = false) => new(name, "user", null, write, false, requester);
    private static ActionDef Admin(string name, bool write = false) => new(name, "global_admin", null, write);
    private static ActionDef Read(string name, string resource) => new(name, resource, "viewer", false);
    private static ActionDef Member(string name, string resource) => new(name, resource, "member", true);
    private static ActionDef ProjectAdmin(string name, string resource, bool write = true) => new(name, resource, "admin", write);
    /// <summary>A project member who may also use Meetings and AI.</summary>
    private static ActionDef Ai(string name, string resource, bool write = true) => new(name, resource, "member", write, Capability: "ai");
    private static ActionDef Portal(string name, string resource, bool write = false) => new(name, resource, null, write, false, true);

    private static readonly ActionDef[] All =
    [
        // Signed-in person, no project. Requester (portal-only) accounts may use the ones
        // marked requester: true and the portal actions, nothing else.
        User("auth.me", requester: true),
        User("auth.session", requester: true),
        User("auth.activity", write: true, requester: true),
        User("auth.logout", write: true, requester: true),
        User("auth.change_password", write: true, requester: true),
        User("users.list"),
        User("prefs.read", requester: true),
        User("prefs.update", write: true, requester: true),
        User("projects.list"),
        User("templates.list"),
        User("markdown.preview", write: true, requester: true),
        User("search.run"),
        User("mywork.read"),
        User("saved_filters.list"),
        User("saved_filters.create", write: true),
        User("saved_filters.update", write: true),
        User("saved_filters.delete", write: true),
        User("notifications.list", requester: true),
        User("notifications.mark_read", write: true, requester: true),
        User("home.read"),
        User("timesheet.read"),
        User("approvals.read"),
        User("project_groups.list"),
        User("project_templates.list"),
        User("teams.list"),
        User("reports.projects"),
        User("reports.projects_export"),
        User("reports.time"),
        User("reports.time_export"),
        // Support operations (docs/support-operations.md): staff only, never requesters.
        User("clients.list"),
        User("support.overview"),
        User("support.desks"),
        User("support.client_tickets"),
        User("support.sla_report"),
        User("support.time_report"),
        // Global admin
        Admin("projects.create", write: true),
        Admin("admin.users.list"),
        Admin("admin.users.update", write: true),
        Admin("admin.users.reset_link", write: true),
        Admin("admin.users.clear_lock", write: true),
        Admin("admin.invites.list"),
        Admin("admin.invites.create", write: true),
        Admin("admin.invites.revoke", write: true),
        Admin("admin.status.read"),
        Admin("admin.status.test_email", write: true),
        Admin("admin.export"),
        Admin("admin.adoption"),
        Admin("admin.audit"),
        Admin("project_groups.create", write: true),
        Admin("teams.create", write: true),
        Admin("teams.update", write: true),
        Admin("teams.delete", write: true),
        Admin("admin.integrations.read"),
        Admin("admin.integrations.update", write: true),
        Admin("admin.integrations.limits", write: true),
        Admin("admin.integrations.remove", write: true),
        Admin("admin.integrations.test", write: true),
        Admin("admin.clients.list"),
        Admin("admin.clients.create", write: true),
        Admin("admin.clients.update", write: true),
        // Project
        Read("project.read", "project"),
        ProjectAdmin("project.update", "project"),
        ProjectAdmin("project.archive", "project"),
        new ActionDef("project.unarchive", "project", "admin", true, AllowArchived: true),
        Read("members.list", "project"),
        ProjectAdmin("members.update", "project"),
        ProjectAdmin("members.remove", "project"),
        Read("statuses.list", "project"),
        ProjectAdmin("statuses.create", "project"),
        ProjectAdmin("statuses.reorder", "project"),
        ProjectAdmin("statuses.update", "status"),
        ProjectAdmin("statuses.delete", "status"),
        Read("labels.list", "project"),
        ProjectAdmin("labels.create", "project"),
        ProjectAdmin("labels.update", "label"),
        ProjectAdmin("labels.delete", "label"),
        Read("issues.list", "project"),
        Member("issues.create", "project"),
        Read("board.read", "project"),
        Member("uploads.create", "project"),
        Read("stats.read", "project"),
        ProjectAdmin("project.export", "project", write: false),
        Read("reports.status", "project"),
        ProjectAdmin("reports.status_export", "project", write: false),
        Read("sprints.list", "project"),
        ProjectAdmin("sprints.create", "project"),
        ProjectAdmin("sprints.update", "sprint"),
        ProjectAdmin("sprints.start", "sprint"),
        ProjectAdmin("sprints.complete", "sprint"),
        ProjectAdmin("sprints.delete", "sprint"),
        Read("outline.read", "project"),
        // Shared calendar entries (F-03): members add them; the author or a project admin edits.
        Member("events.create", "project"),
        Member("events.update", "calendar_event"),
        Member("events.delete", "calendar_event"),
        ProjectAdmin("phases.create", "project"),
        ProjectAdmin("phases.update", "phase"),
        ProjectAdmin("phases.delete", "phase"),
        Member("task_lists.create", "project"),
        Member("task_lists.update", "task_list"),
        ProjectAdmin("task_lists.delete", "task_list"),
        Read("documents.list", "project"),
        Read("pages.list", "project"),
        Member("pages.create", "project"),
        Read("pages.read", "page"),
        Member("pages.update", "page"),
        ProjectAdmin("pages.delete", "page"),
        Read("fields.list", "project"),
        ProjectAdmin("fields.create", "project"),
        ProjectAdmin("fields.update", "field"),
        ProjectAdmin("fields.delete", "field"),
        Read("rules.list", "project"),
        ProjectAdmin("rules.create", "project"),
        ProjectAdmin("rules.update", "rule"),
        ProjectAdmin("rules.delete", "rule"),
        ProjectAdmin("members.add_team", "project"),
        // Meetings and AI (optional feature; every action needs the "ai" capability)
        Ai("meetings.list", "project", write: false),
        Ai("meetings.create", "project"),
        Ai("meeting.read", "meeting", write: false),
        Ai("meeting.audio", "meeting", write: false),
        Ai("meeting.upload", "meeting"),
        Ai("meeting.finish", "meeting"),
        Ai("meeting.retry", "meeting"),
        Ai("meeting.delete", "meeting"),
        Ai("meeting.proposal_update", "meeting"),
        Ai("meeting.proposal_accept", "meeting"),
        Ai("meeting.proposal_drop", "meeting"),
        Ai("meeting.proposal_restore", "meeting"),
        Ai("issue.ai_description", "issue"),
        Ai("issue.ai_subtasks", "issue"),
        // Service desk (ticketing portal), agent side
        Read("service_desk.read", "project"),
        ProjectAdmin("service_desk.update", "project"),
        ProjectAdmin("request_types.create", "project"),
        ProjectAdmin("request_types.update", "request_type"),
        ProjectAdmin("request_types.delete", "request_type"),
        Read("queue.read", "project"),
        // Time logs (owner rules in services: people change their own until approved)
        Member("time_logs.update", "time_log"),
        Member("time_logs.delete", "time_log"),
        ProjectAdmin("time_logs.approve", "time_log"),
        ProjectAdmin("time_logs.reject", "time_log"),
        // Issue
        Read("issue.read", "issue"),
        Read("issue.history", "issue"),
        Member("issue.update", "issue"),
        Member("issue.move", "issue"),
        ProjectAdmin("issue.delete", "issue"),
        ProjectAdmin("issue.restore", "issue"),
        Read("comments.list", "issue"),
        Member("comments.create", "issue"),
        Read("issue.attachments.list", "issue"),
        Member("issue.attachments.add", "issue"),
        Member("issue.dependencies.add", "issue"),
        Member("issue.dependencies.remove", "issue"),
        Read("issue.time_logs.list", "issue"),
        Member("issue.time_logs.add", "issue"),
        Member("issue.time_logs.set_day", "issue"),
        Member("issue.follow", "issue"),
        Member("issue.unfollow", "issue"),
        Member("ticket.update", "issue"),
        // Comment (owner rules in services: authors edit their own; admins may delete any)
        Member("comment.update", "comment"),
        Member("comment.delete", "comment"),
        // Attachment (staged files are visible only to the uploader)
        Read("attachment.read", "attachment"),
        Member("attachment.delete", "attachment"),
        // Ticketing portal, requester side: any signed-in person, staff or requester account.
        User("portal.desks.list", requester: true),
        User("portal.tickets.list", requester: true),
        Portal("portal.tickets.create", "portal_desk", write: true),
        Portal("portal.uploads.create", "portal_desk", write: true),
        Portal("portal.ticket.read", "portal_ticket"),
        Portal("portal.ticket.comment", "portal_ticket", write: true),
        Portal("portal.ticket.resolve", "portal_ticket", write: true),
        Portal("portal.ticket.rate", "portal_ticket", write: true),
        Portal("portal.attachment.read", "portal_attachment"),
    ];

    public static readonly IReadOnlyDictionary<string, ActionDef> Actions = All.ToDictionary(a => a.Name);

    static Registry()
    {
        if (Actions.Count != All.Length) throw new InvalidOperationException("duplicate action names");
    }
}

/// <param name="Name">Action name, e.g. issue.update.</param>
/// <param name="Resource">What the route points at (see <see cref="Registry"/>).</param>
/// <param name="MinRole">Lowest project role allowed (project resources only).</param>
/// <param name="Write">Changes data: refused in archived projects; counts as activity.</param>
/// <param name="AllowArchived">Only for "unarchive".</param>
/// <param name="AllowRequester">Portal-only requester accounts may use it.</param>
/// <param name="Capability">"ai" for the optional Meetings and AI feature, else none.</param>
public sealed record ActionDef(string Name, string Resource, string? MinRole, bool Write, bool AllowArchived = false, bool AllowRequester = false, string? Capability = null);
