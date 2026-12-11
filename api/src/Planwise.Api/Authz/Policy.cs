using System.Net;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Authz;

/// <summary>The signed-in person, put on the request by <see cref="SessionMiddleware"/>.</summary>
public sealed record Actor(
    Guid UserId,
    Guid SessionId,
    string Email,
    string DisplayName,
    bool IsAdmin,
    string AccountType,
    DateTime IdleDeadline,
    DateTime AbsoluteDeadline,
    bool AiAccess = false)
{
    // AiAccess: named by an admin to use Meetings and AI.

    /// <summary>A portal-only account: raises tickets, never sees the internal app.</summary>
    public bool IsRequester => AccountType == "requester";
}

/// <summary>Endpoint metadata: the policy action a route declares (<c>.Action("issue.update")</c>).</summary>
public sealed record ActionMetadata(ActionDef Action);

/// <summary>A comment resource: the comment and its issue.</summary>
public sealed record CommentRef(Comment Comment, Issue Issue);

/// <summary>A portal ticket resource: the ticket row and its issue.</summary>
public sealed record TicketRef(Ticket Ticket, Issue Issue);

/// <summary>
/// The one policy layer (architecture.md 4.1). A handler parameter of type <see cref="Ctx"/>
/// runs the route's declared action against the caller:
///   no membership              -> 404 (the same answer as "does not exist")
///   role too low               -> 403
///   capability missing         -> 403 (the optional Meetings and AI feature)
///   archived project + write   -> 409 project_archived
/// Every denial is logged with its real reason.
/// </summary>
public sealed class Ctx
{
    public required PlanwiseDb Db { get; init; }
    public required Actor Actor { get; init; }
    public required ActionDef Action { get; init; }
    public required HttpContext Http { get; init; }
    public Project? Project { get; set; }
    public string? Role { get; set; }
    public object? Resource { get; set; }

    public Settings Settings => Http.RequestServices.GetRequiredService<Settings>();
    public IServiceProvider Services => Http.RequestServices;
    public IPAddress? Ip => Http.Connection.RemoteIpAddress is { } ip ? Text.ValidIp(ip.ToString()) : null;
    public bool IsProjectAdmin => Role == "admin";

    /// <summary>The project, when the action has one (it always does for project resources).</summary>
    public Project P => Project ?? throw new InvalidOperationException($"{Action.Name} has no project");

    public T Res<T>() where T : class => Resource as T ?? throw new InvalidOperationException($"{Action.Name}: resource is not {typeof(T).Name}");

    /// <summary>The JSON body, validated (422 validation_failed when it isn't valid).</summary>
    public Task<T> Body<T>() where T : class => RequestBody.ReadAsync<T>(Http);

    /// <summary>A PATCH body: the values plus which fields were sent (Pydantic's exclude_unset).</summary>
    public Task<Patch<T>> Patch<T>() where T : class => RequestBody.ReadPatchAsync<T>(Http);

    public AppError Deny(int status, string reason) => Policy.Deny(Http, Actor, Action.Name, reason, status);

    /// <summary>Minimal API binding: authorise the route's declared action.</summary>
    public static async ValueTask<Ctx?> BindAsync(HttpContext http, ParameterInfo _)
    {
        var metadata = http.GetEndpoint()?.Metadata.GetMetadata<ActionMetadata>()
            ?? throw new InvalidOperationException("endpoint has no policy action");
        return await Policy.AuthorizeAsync(http, metadata.Action);
    }
}

public static class Policy
{
    public static AppError Deny(HttpContext http, Actor? actor, string action, string reason, int status)
    {
        var log = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.authz");
        log.LogInformation("policy denial {Action} {Reason} {UserId}", action, reason, actor?.UserId);
        var code = status switch { 403 => "forbidden", 404 => "not_found", 409 => "project_archived", _ => "forbidden" };
        return new AppError(code);
    }

    public static Actor? CurrentActor(HttpContext http) => http.Items["actor"] as Actor;

    /// <summary>The projects a person may see. Every read query starts from this.</summary>
    public static IQueryable<Guid> VisibleProjectIds(PlanwiseDb db, Actor actor)
    {
        if (actor.IsAdmin) return db.Projects.Select(p => p.Id);
        return db.ProjectMembers.Where(m => m.UserId == actor.UserId).Select(m => m.ProjectId);
    }

    /// <summary>Issues of tickets the person raised (requesters see these without membership).</summary>
    public static IQueryable<Guid> RequestedIssueIds(PlanwiseDb db, Guid userId) =>
        db.Tickets.Where(t => t.RequesterId == userId).Select(t => t.IssueId);

    public static async Task<string?> EffectiveRoleAsync(PlanwiseDb db, Actor actor, Guid projectId)
    {
        if (actor.IsAdmin) return "admin";
        return await db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == actor.UserId)
            .Select(m => m.Role).FirstOrDefaultAsync();
    }

    private static string RouteValue(HttpContext http, string name) =>
        http.Request.RouteValues.TryGetValue(name, out var value) ? value?.ToString() ?? "" : "";

    private delegate Task<(Project Project, object? Resource)?> Lookup(PlanwiseDb db, HttpContext http, Actor actor);

    private static async Task<(Project, object?)?> ProjectLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        var key = RouteValue(http, "key").ToUpperInvariant();
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == key);
        return project is null ? null : (project, null);
    }

    private static async Task<(Project, object?)?> IssueLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        var parsed = Text.ParseIssueKey(RouteValue(http, "issue_key"));
        if (parsed is null) return null;
        var (key, number) = parsed.Value;
        var row = await (from p in db.Projects
                         join i in db.Issues on p.Id equals i.ProjectId
                         where p.Key == key && i.Number == number
                         select new { p, i }).FirstOrDefaultAsync();
        return row is null ? null : (row.p, row.i);
    }

    private static async Task<(Project, object?)?> CommentLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        if (Text.ParseGuid(RouteValue(http, "comment_id")) is not { } id) return null;
        var row = await (from p in db.Projects
                         join i in db.Issues on p.Id equals i.ProjectId
                         join c in db.Comments on i.Id equals c.IssueId
                         where c.Id == id
                         select new { p, i, c }).FirstOrDefaultAsync();
        return row is null ? null : (row.p, new CommentRef(row.c, row.i));
    }

    private static async Task<(Project, object?)?> AttachmentLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        if (Text.ParseGuid(RouteValue(http, "attachment_id")) is not { } id) return null;
        var row = await (from p in db.Projects
                         join a in db.Attachments on p.Id equals a.ProjectId
                         where a.Id == id
                         select new { p, a }).FirstOrDefaultAsync();
        return row is null ? null : (row.p, row.a);
    }

    private static Lookup Child<T>(Func<PlanwiseDb, DbSet<T>> set, string param) where T : class =>
        async (db, http, actor) =>
        {
            if (Text.ParseGuid(RouteValue(http, param)) is not { } id) return null;
            var key = RouteValue(http, "key").ToUpperInvariant();
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == key);
            if (project is null) return null;
            var child = await set(db).FindAsync(id);
            if (child is null) return null;
            var projectId = (Guid)db.Entry(child).Property("ProjectId").CurrentValue!;
            return projectId == project.Id ? (project, child) : null;
        };

    // --- portal (requester side) -----------------------------------------------------------
    private static async Task<(Project, object?)?> PortalDeskLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        var key = RouteValue(http, "key").ToUpperInvariant();
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == key && p.ServiceDeskEnabled);
        return project is null ? null : (project, null);
    }

    private static async Task<(Project, object?)?> PortalTicketLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        var parsed = Text.ParseIssueKey(RouteValue(http, "issue_key"));
        if (parsed is null) return null;
        var (key, number) = parsed.Value;
        var row = await (from p in db.Projects
                         join i in db.Issues on p.Id equals i.ProjectId
                         join t in db.Tickets on i.Id equals t.IssueId
                         where p.Key == key && i.Number == number && t.RequesterId == actor.UserId && i.DeletedAt == null
                         select new { p, i, t }).FirstOrDefaultAsync();
        return row is null ? null : (row.p, new TicketRef(row.t, row.i));
    }

    private static async Task<(Project, object?)?> PortalAttachmentLookup(PlanwiseDb db, HttpContext http, Actor actor)
    {
        if (Text.ParseGuid(RouteValue(http, "attachment_id")) is not { } id) return null;
        var row = await (from a in db.Attachments
                         join p in db.Projects on a.ProjectId equals p.Id
                         where a.Id == id && p.ServiceDeskEnabled
                         select new { p, a }).FirstOrDefaultAsync();
        if (row is null || row.a.State == "deleted") return null;
        var file = row.a;
        if (file.State == "staged") return file.UploadedBy == actor.UserId ? (row.p, file) : null;
        if (file.IssueId is null) return null;
        var mine = await db.Tickets.AnyAsync(t => t.IssueId == file.IssueId && t.RequesterId == actor.UserId);
        if (!mine) return null;
        if (file.CommentId is { } commentId)
        {
            var visible = await db.Comments.AnyAsync(c => c.Id == commentId && !c.IsInternal && c.DeletedAt == null);
            if (!visible) return null;
        }
        return (row.p, file);
    }

    private static readonly Dictionary<string, Lookup> Lookups = new()
    {
        ["project"] = ProjectLookup,
        ["issue"] = IssueLookup,
        ["comment"] = CommentLookup,
        ["attachment"] = AttachmentLookup,
        ["status"] = Child(db => db.Statuses, "status_id"),
        ["label"] = Child(db => db.Labels, "label_id"),
        ["sprint"] = Child(db => db.Sprints, "sprint_id"),
        ["phase"] = Child(db => db.Phases, "phase_id"),
        ["task_list"] = Child(db => db.TaskLists, "task_list_id"),
        ["time_log"] = Child(db => db.TimeLogs, "time_log_id"),
        ["page"] = Child(db => db.Pages, "page_id"),
        ["field"] = Child(db => db.CustomFields, "field_id"),
        ["rule"] = Child(db => db.WorkflowRules, "rule_id"),
        ["request_type"] = Child(db => db.RequestTypes, "request_type_id"),
        ["meeting"] = Child(db => db.Meetings, "meeting_id"),
        ["calendar_event"] = Child(db => db.CalendarEvents, "event_id"),
        ["portal_desk"] = PortalDeskLookup,
        ["portal_ticket"] = PortalTicketLookup,
        ["portal_attachment"] = PortalAttachmentLookup,
    };

    public static async Task<Ctx> AuthorizeAsync(HttpContext http, ActionDef action)
    {
        var actor = CurrentActor(http) ?? throw new AppError("unauthenticated");
        var db = http.RequestServices.GetRequiredService<PlanwiseDb>();
        var ctx = new Ctx { Db = db, Actor = actor, Action = action, Http = http };
        if (actor.IsRequester && !action.AllowRequester)
            throw ctx.Deny(403, "requester_account");
        if (action.Resource == "user") return ctx;
        if (action.Resource == "global_admin")
        {
            if (!actor.IsAdmin) throw ctx.Deny(403, "not_global_admin");
            return ctx;
        }
        var found = await Lookups[action.Resource](db, http, actor) ?? throw ctx.Deny(404, "missing");
        var (project, resource) = found;
        if (Registry.PortalResources.Contains(action.Resource))
        {
            // Portal resources are open to their requester; membership plays no part.
            if (action.Write && project.IsArchived && !action.AllowArchived) throw ctx.Deny(409, "archived");
            ctx.Project = project;
            ctx.Resource = resource;
            ctx.Role = await EffectiveRoleAsync(db, actor, project.Id);
            return ctx;
        }
        var role = await EffectiveRoleAsync(db, actor, project.Id) ?? throw ctx.Deny(404, "not_member");
        if (Registry.RoleRank[role] < Registry.RoleRank[action.MinRole!]) throw ctx.Deny(403, "role_too_low");
        if (action.Capability == "ai" && !(actor.IsAdmin || actor.AiAccess)) throw ctx.Deny(403, "no_ai_access");
        if (action.Write && project.IsArchived && !action.AllowArchived) throw ctx.Deny(409, "archived");
        ctx.Project = project;
        ctx.Role = role;
        ctx.Resource = resource;
        return ctx;
    }
}

public static class EndpointActionExtensions
{
    /// <summary>Declare the policy action for a route (architecture.md 4.1).</summary>
    public static RouteHandlerBuilder Action(this RouteHandlerBuilder builder, string name)
    {
        if (!Registry.Actions.TryGetValue(name, out var action))
            throw new InvalidOperationException($"unknown action {name}");
        return builder.WithMetadata(new ActionMetadata(action));
    }
}
