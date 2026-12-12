using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>Agent side of the service desk: settings, request types and the queue.</summary>
public static partial class Tickets
{
    public const int MaxIntro = 5000;
    public static readonly string[] QueueViews = ["open", "unassigned", "mine", "breached", "waiting_on_requester", "resolved"];

    public sealed class ServiceDeskPatch
    {
        public bool? Enabled { get; set; }
        [MaxLength(20_000)] public string? PortalIntro { get; set; }
        [MaxLength(10)] public List<LevelIn>? Levels { get; set; }
        [MaxLength(200)] public List<Guid>? EscalationUserIds { get; set; }
    }

    /// <summary>One level's SLA targets on a desk.</summary>
    public sealed class LevelIn
    {
        [MaxLength(10)] public string? Level { get; set; }
        [Range(1, 8760)] public int? FirstResponseHours { get; set; }
        [Range(1, 8760)] public int? ResolutionHours { get; set; }
    }

    public sealed class RequestTypeIn
    {
        [MaxLength(200)] public string? Name { get; set; }
        [MaxLength(2000)] public string? Description { get; set; }
        [MaxLength(10_000)] public string? FormHint { get; set; }
        [Range(1, 5)] public int? DefaultPriority { get; set; }
        [Range(1, 8760)] public int? FirstResponseHours { get; set; }
        [Range(1, 8760)] public int? ResolutionHours { get; set; }
        public Guid? DefaultAssigneeId { get; set; }
        [Range(0, 10_000)] public int? Position { get; set; }
        public bool? IsActive { get; set; }
        [MaxLength(10)] public string? DefaultLevel { get; set; }
    }

    public static Dictionary<string, object?> RequestTypeOut(RequestType type, User? assignee, int openTickets) => new()
    {
        ["id"] = type.Id,
        ["name"] = type.Name,
        ["description"] = type.Description,
        ["form_hint"] = type.FormHint,
        ["default_priority"] = type.DefaultPriority,
        ["default_level"] = type.DefaultLevel,
        ["first_response_hours"] = type.FirstResponseHours,
        ["resolution_hours"] = type.ResolutionHours,
        ["default_assignee"] = Common.UserBrief(assignee),
        ["position"] = type.Position,
        ["is_active"] = type.IsActive,
        ["open_tickets"] = openTickets,
    };

    private static IQueryable<Ticket> OpenTickets(PlanwiseDb db, Guid projectId) =>
        from t in db.Tickets
        join i in db.Issues on t.IssueId equals i.Id
        join s in db.Statuses on i.StatusId equals s.Id
        where t.ProjectId == projectId && i.DeletedAt == null && s.Category != "done"
        select t;

    private static async Task<List<Dictionary<string, object?>>> RequestTypesOutAsync(PlanwiseDb db, Guid projectId, IReadOnlyList<RequestType> types)
    {
        var counts = await OpenTickets(db, projectId).Where(t => t.RequestTypeId != null)
            .GroupBy(t => t.RequestTypeId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(r => r.Key, r => r.Count);
        var users = await Common.UsersByIdAsync(db, types.Select(t => t.DefaultAssigneeId));
        return types.Select(t => RequestTypeOut(t,
            t.DefaultAssigneeId is { } a ? users.GetValueOrDefault(a) : null,
            counts.GetValueOrDefault(t.Id))).ToList();
    }

    public static async Task<Dictionary<string, object?>> ServiceDeskOutAsync(PlanwiseDb db, Project project)
    {
        var types = await db.RequestTypes.Where(t => t.ProjectId == project.Id)
            .OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync();
        return new Dictionary<string, object?>
        {
            ["enabled"] = project.ServiceDeskEnabled,
            ["portal_intro"] = project.PortalIntro,
            ["portal_intro_html"] = Markdown.Render(project.PortalIntro),
            ["request_types"] = await RequestTypesOutAsync(db, project.Id, types),
            ["levels"] = await LevelsOutAsync(db, project.Id),
            ["escalation_contacts"] = await EscalationContactsOutAsync(db, project.Id),
        };
    }

    public static async Task<Dictionary<string, object?>> UpdateServiceDeskAsync(Ctx ctx, Patch<ServiceDeskPatch> patch)
    {
        var project = await Workflow.LockProjectAsync(ctx.Db, ctx.P.Id);
        var changes = new Dictionary<string, object?>();
        if (patch.Has("enabled") && patch.Value.Enabled is { } enabled && enabled != project.ServiceDeskEnabled)
        {
            project.ServiceDeskEnabled = enabled;
            changes["enabled"] = enabled;
        }
        if (patch.Has("portal_intro"))
        {
            var intro = Text.Clean(patch.Value.PortalIntro ?? "").Trim();
            if (Text.CodePoints(intro) > MaxIntro) throw AppError.Field("portal_intro", $"Use at most {MaxIntro} characters.");
            if (intro != project.PortalIntro)
            {
                project.PortalIntro = intro;
                changes["portal_intro"] = true;
            }
        }
        if (patch.Has("levels") && patch.Value.Levels is { } levels)
        {
            await SetLevelsAsync(ctx.Db, project.Id, levels);
            changes["levels"] = levels.Select(l => l.Level).ToList();
        }
        if (patch.Has("escalation_user_ids"))
        {
            var ids = patch.Value.EscalationUserIds ?? throw AppError.Field("escalation_user_ids", "Give a list of people (it can be empty).");
            changes["escalation_user_ids"] = await SetEscalationContactsAsync(ctx.Db, project.Id, ids);
        }
        if (changes.Count > 0)
        {
            Projects.Touch(project);
            Common.Audit(ctx.Db, ctx.Actor.UserId, "project.service_desk_updated", "project", project.Id, ctx.Ip, changes);
        }
        await ctx.Db.SaveChangesAsync();
        return await ServiceDeskOutAsync(ctx.Db, project);
    }

    private static string CheckTypeName(string? value)
    {
        var name = Text.CleanLine(value ?? "");
        if (name.Length == 0) throw AppError.Field("name", "Give the request type a name.");
        if (Text.CodePoints(name) > 80) throw AppError.Field("name", "Use at most 80 characters.");
        return name;
    }

    private static string CheckText(string? value, string field, int max, bool singleLine = false)
    {
        var text = (singleLine ? Text.CleanLine(value ?? "") : Text.Clean(value ?? "")).Trim();
        if (Text.CodePoints(text) > max) throw AppError.Field(field, $"Use at most {max} characters.");
        return text;
    }

    private static async Task CheckUniqueTypeAsync(PlanwiseDb db, Guid projectId, string name, Guid? ownId)
    {
        var lowered = name.ToLowerInvariant();
        if (await db.RequestTypes.AnyAsync(t => t.ProjectId == projectId && t.Name.ToLower() == lowered && t.Id != ownId))
            throw new AppError("conflict", "A request type with this name already exists.");
    }

    /// <summary>The default assignee must be able to work tickets: a member or admin of the desk.</summary>
    private static async Task CheckAssigneeAsync(PlanwiseDb db, Guid projectId, Guid? userId)
    {
        if (userId is null) return;
        var ok = await (from m in db.ProjectMembers
                        join u in db.Users on m.UserId equals u.Id
                        where m.ProjectId == projectId && m.UserId == userId && u.IsActive && (m.Role == "member" || m.Role == "admin")
                        select m).AnyAsync();
        if (!ok) throw AppError.Field("default_assignee_id", "Choose a member of this project who can edit.");
    }

    public static async Task<Dictionary<string, object?>> CreateRequestTypeAsync(Ctx ctx, RequestTypeIn body)
    {
        var project = await Workflow.LockProjectAsync(ctx.Db, ctx.P.Id);
        var name = CheckTypeName(body.Name);
        await CheckUniqueTypeAsync(ctx.Db, project.Id, name, null);
        await CheckAssigneeAsync(ctx.Db, project.Id, body.DefaultAssigneeId);
        var highest = await ctx.Db.RequestTypes.Where(t => t.ProjectId == project.Id).MaxAsync(t => (int?)t.Position);
        var type = new RequestType
        {
            ProjectId = project.Id,
            Name = name,
            Description = CheckText(body.Description, "description", 500),
            FormHint = CheckText(body.FormHint, "form_hint", 2000),
            DefaultPriority = (short)(body.DefaultPriority ?? 3),
            DefaultLevel = body.DefaultLevel is null ? "L1" : CheckLevel(body.DefaultLevel, "default_level"),
            FirstResponseHours = body.FirstResponseHours,
            ResolutionHours = body.ResolutionHours,
            DefaultAssigneeId = body.DefaultAssigneeId,
            Position = body.Position ?? (highest is null ? 0 : highest.Value + 1),
            IsActive = body.IsActive ?? true,
        };
        ctx.Db.RequestTypes.Add(type);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "request_type.created", "request_type", type.Id, ctx.Ip, new { name });
        await ctx.Db.SaveChangesAsync();
        return (await RequestTypesOutAsync(ctx.Db, project.Id, [type]))[0];
    }

    public static async Task<Dictionary<string, object?>> UpdateRequestTypeAsync(Ctx ctx, Patch<RequestTypeIn> patch)
    {
        var type = ctx.Res<RequestType>();
        var body = patch.Value;
        await Workflow.LockProjectAsync(ctx.Db, type.ProjectId);
        if (patch.Has("name"))
        {
            var name = CheckTypeName(body.Name);
            await CheckUniqueTypeAsync(ctx.Db, type.ProjectId, name, type.Id);
            type.Name = name;
        }
        if (patch.Has("description")) type.Description = CheckText(body.Description, "description", 500);
        if (patch.Has("form_hint")) type.FormHint = CheckText(body.FormHint, "form_hint", 2000);
        if (patch.Has("default_priority") && body.DefaultPriority is { } priority) type.DefaultPriority = (short)priority;
        if (patch.Has("default_level")) type.DefaultLevel = CheckLevel(body.DefaultLevel, "default_level");
        if (patch.Has("first_response_hours")) type.FirstResponseHours = body.FirstResponseHours;
        if (patch.Has("resolution_hours")) type.ResolutionHours = body.ResolutionHours;
        if (patch.Has("default_assignee_id"))
        {
            await CheckAssigneeAsync(ctx.Db, type.ProjectId, body.DefaultAssigneeId);
            type.DefaultAssigneeId = body.DefaultAssigneeId;
        }
        if (patch.Has("position") && body.Position is { } position) type.Position = position;
        if (patch.Has("is_active") && body.IsActive is { } active) type.IsActive = active;
        type.UpdatedAt = DateTime.UtcNow;
        Common.Audit(ctx.Db, ctx.Actor.UserId, "request_type.updated", "request_type", type.Id, ctx.Ip, new { fields = patch.Present.Order().ToList() });
        await ctx.Db.SaveChangesAsync();
        return (await RequestTypesOutAsync(ctx.Db, type.ProjectId, [type]))[0];
    }

    /// <summary>Request types are never deleted (tickets keep pointing at them); they are deactivated.</summary>
    public static async Task DeactivateRequestTypeAsync(Ctx ctx)
    {
        var type = ctx.Res<RequestType>();
        if (!type.IsActive) return;
        type.IsActive = false;
        type.UpdatedAt = DateTime.UtcNow;
        Common.Audit(ctx.Db, ctx.Actor.UserId, "request_type.deactivated", "request_type", type.Id, ctx.Ip, new { name = type.Name });
        await ctx.Db.SaveChangesAsync();
    }

    // --- the queue ------------------------------------------------------------------------
    public const int MaxQueueOffset = 1_000_000; // no real page is further in; larger numbers break the query

    /// <summary>A ticket with its item and the category of the item's status (and, for lists across desks, its desk).</summary>
    internal sealed class QueueRow
    {
        public required Ticket Ticket { get; init; }
        public required Issue Issue { get; init; }
        public required string Category { get; init; }
        public Project? Project { get; init; }
    }

    private static IQueryable<QueueRow> QueueBase(PlanwiseDb db, Guid projectId) =>
        from t in db.Tickets
        join i in db.Issues on t.IssueId equals i.Id
        join s in db.Statuses on i.StatusId equals s.Id
        where t.ProjectId == projectId && i.DeletedAt == null
        select new QueueRow { Ticket = t, Issue = i, Category = s.Category };

    /// <summary>Open tickets (status not done, item not deleted) on every desk.</summary>
    internal static IQueryable<QueueRow> OpenQueueRows(PlanwiseDb db) =>
        from t in db.Tickets
        join i in db.Issues on t.IssueId equals i.Id
        join s in db.Statuses on i.StatusId equals s.Id
        where i.DeletedAt == null && s.Category != "done"
        select new QueueRow { Ticket = t, Issue = i, Category = s.Category };

    private static IQueryable<QueueRow> View(IQueryable<QueueRow> rows, string view, Guid actorId, DateTime now) => view switch
    {
        "resolved" => rows.Where(r => r.Category == "done"),
        "unassigned" => rows.Where(r => r.Category != "done" && r.Issue.AssigneeId == null),
        "mine" => rows.Where(r => r.Category != "done" && r.Issue.AssigneeId == actorId),
        "breached" => rows.Where(r => r.Category != "done" &&
            ((r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt < now) || r.Ticket.ResolutionDueAt < now)),
        "waiting_on_requester" => rows.Where(r => r.Category != "done" && r.Ticket.WaitingOn == "requester"),
        _ => rows.Where(r => r.Category != "done"),
    };

    /// <summary>
    /// The open queue's order, used by the queue and by the support page's client tickets.
    /// Most urgent SLA first: the earliest unmet due time (none last), then priority, then the
    /// oldest ticket, then the item id.
    /// </summary>
    internal static readonly Expression<Func<QueueRow, DateTime?>> UrgentDue = r =>
        r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt != null
            && (r.Ticket.ResolutionDueAt == null || r.Ticket.FirstResponseDueAt < r.Ticket.ResolutionDueAt)
            ? r.Ticket.FirstResponseDueAt
            : r.Ticket.ResolutionDueAt;

    internal static readonly Expression<Func<QueueRow, bool>> NoUrgentDue = r =>
        (r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt != null
            && (r.Ticket.ResolutionDueAt == null || r.Ticket.FirstResponseDueAt < r.Ticket.ResolutionDueAt)
            ? r.Ticket.FirstResponseDueAt
            : r.Ticket.ResolutionDueAt) == null;

    internal static IOrderedQueryable<QueueRow> ByUrgency(IQueryable<QueueRow> rows) =>
        rows.OrderBy(NoUrgentDue).ThenBy(UrgentDue).ThenBy(r => r.Issue.Priority).ThenBy(r => r.Ticket.CreatedAt).ThenBy(r => r.Issue.Id);

    /// <summary>The queue's order after an order the caller chose (the desk, for example).</summary>
    internal static IOrderedQueryable<QueueRow> ThenByUrgency(IOrderedQueryable<QueueRow> rows) =>
        rows.ThenBy(NoUrgentDue).ThenBy(UrgentDue).ThenBy(r => r.Issue.Priority).ThenBy(r => r.Ticket.CreatedAt).ThenBy(r => r.Issue.Id);

    private static string EncodeOffset(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new object[] { "queue", offset }))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The offset in a queue cursor: a whole number from 0 to <see cref="MaxQueueOffset"/>, anything else is a 422 on cursor.</summary>
    private static int DecodeOffset(string cursor)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var array = JsonSerializer.Deserialize<JsonElement[]>(Convert.FromBase64String(padded))!;
            if (array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "queue"
                || array[1].ValueKind != JsonValueKind.Number || !array[1].TryGetInt32(out var offset)
                || offset < 0 || offset > MaxQueueOffset)
                throw new FormatException();
            return offset;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw AppError.Field("cursor", "This list changed. Reload the page.");
        }
    }

    /// <summary>Ticket outputs for a batch of (ticket, issue) pairs, loaded in a few queries.</summary>
    public static async Task<Dictionary<Guid, Dictionary<string, object?>>> TicketsOutAsync(PlanwiseDb db, IReadOnlyList<(Ticket Ticket, Issue Issue)> rows)
    {
        var users = await Common.UsersByIdAsync(db, rows.Select(r => (Guid?)r.Ticket.RequesterId));
        var typeIds = rows.Where(r => r.Ticket.RequestTypeId is not null).Select(r => r.Ticket.RequestTypeId!.Value).ToHashSet();
        var types = await db.RequestTypes.Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id);
        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.Ticket.ClientId));
        var issueIds = rows.Select(r => r.Issue.Id).ToList();
        var hours = await db.TimeLogs.Where(l => issueIds.Contains(l.IssueId) && l.Approval != "rejected")
            .GroupBy(l => l.IssueId).Select(g => new { g.Key, Hours = g.Sum(l => l.Hours) })
            .ToDictionaryAsync(g => g.Key, g => g.Hours);
        var now = DateTime.UtcNow;
        return rows.ToDictionary(r => r.Issue.Id, r => TicketOut(r.Ticket, r.Issue,
            users.GetValueOrDefault(r.Ticket.RequesterId),
            r.Ticket.RequestTypeId is { } t ? types.GetValueOrDefault(t) : null,
            r.Ticket.ClientId is { } c ? clients.GetValueOrDefault(c) : null,
            hours.GetValueOrDefault(r.Issue.Id), now));
    }

    public static async Task<Dictionary<string, object?>> QueueAsync(Ctx ctx, string view, Guid? requestTypeId, string? cursor, int limit,
        ClientFilter? client = null, string? level = null)
    {
        var db = ctx.Db;
        var now = DateTime.UtcNow;
        var rows = QueueBase(db, ctx.P.Id);
        if (requestTypeId is { } typeId) rows = rows.Where(r => r.Ticket.RequestTypeId == typeId);
        if (client is { NoClient: true }) rows = rows.Where(r => r.Ticket.ClientId == null);
        else if (client?.Id is { } clientId) rows = rows.Where(r => r.Ticket.ClientId == clientId);
        if (level is not null) rows = rows.Where(r => r.Ticket.Level == level);
        // The badge of every view but "resolved", counted in one pass over the desk's tickets.
        var actorId = ctx.Actor.UserId;
        var counted = await rows.GroupBy(r => 1).Select(g => new
        {
            Open = g.Count(r => r.Category != "done"),
            Unassigned = g.Count(r => r.Category != "done" && r.Issue.AssigneeId == null),
            Mine = g.Count(r => r.Category != "done" && r.Issue.AssigneeId == actorId),
            Breached = g.Count(r => r.Category != "done" &&
                ((r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt < now) || r.Ticket.ResolutionDueAt < now)),
            WaitingOnRequester = g.Count(r => r.Category != "done" && r.Ticket.WaitingOn == "requester"),
        }).FirstOrDefaultAsync();
        var counts = new Dictionary<string, object?>
        {
            ["open"] = counted?.Open ?? 0,
            ["unassigned"] = counted?.Unassigned ?? 0,
            ["mine"] = counted?.Mine ?? 0,
            ["breached"] = counted?.Breached ?? 0,
            ["waiting_on_requester"] = counted?.WaitingOnRequester ?? 0,
        };

        var selected = View(rows, view, ctx.Actor.UserId, now);
        var ordered = view == "resolved"
            ? selected.OrderByDescending(r => r.Issue.ResolvedAt).ThenByDescending(r => r.Issue.Id)
            : ByUrgency(selected);
        var offset = string.IsNullOrEmpty(cursor) ? 0 : DecodeOffset(cursor);
        var page = await ordered.Skip(offset).Take(limit + 1).ToListAsync();
        var shown = page.Take(limit).ToList();
        var issuesOut = await Issues.IssuesOutAsync(db, shown.Select(r => r.Issue).ToList());
        var ticketsOut = await TicketsOutAsync(db, shown.Select(r => (r.Ticket, r.Issue)).ToList());
        return new Dictionary<string, object?>
        {
            ["items"] = shown.Select((r, index) => new { issue = issuesOut[index], ticket = ticketsOut[r.Issue.Id] }).ToList(),
            ["counts"] = counts,
            ["next_cursor"] = page.Count > limit ? EncodeOffset(offset + limit) : null,
        };
    }
}
