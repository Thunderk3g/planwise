using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>Requester side: desks, raising a ticket, the conversation, resolving and rating.</summary>
public static partial class Tickets
{
    public const int MaxPortalTitle = 200;
    public const int MaxPortalDescription = 50_000;

    public sealed class TicketIn
    {
        public required Guid RequestTypeId { get; set; }
        [MaxLength(1000)] public required string Title { get; set; }
        [MaxLength(200_000)] public string? Description { get; set; }
        /// <summary>Made up by the client, one per form it sends: the same id again gets the same ticket.</summary>
        [RequestId] public string? RequestId { get; set; }
    }

    /// <summary>
    /// 8 to 64 letters, digits, <c>-</c> or <c>_</c>. One rule instead of three, because only
    /// the first one a value breaks is named: its length, then its characters.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class RequestIdAttribute : ValidationAttribute
    {
        public const int Shortest = 8, Longest = 64;
        public const string Pattern = "^[A-Za-z0-9_-]+$";

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value is not string text) return ValidationResult.Success;
            var length = Text.CodePoints(text);
            if (length < Shortest) return new ValidationResult($"String should have at least {Shortest} characters");
            if (length > Longest) return new ValidationResult($"String should have at most {Longest} characters");
            return text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
                ? ValidationResult.Success
                : new ValidationResult($"String should match pattern '{Pattern}'");
        }
    }

    /// <summary>How long a request id sent with a new ticket is remembered.</summary>
    public const int RequestIdSeconds = 24 * 60 * 60;
    public const int MyTicketsMax = 500;

    public sealed class PortalCommentIn
    {
        [MaxLength(200_000)] public required string Body { get; set; }
    }

    public sealed class RatingIn
    {
        [Range(1, 5)] public required int Satisfaction { get; set; }
        [MaxLength(5000)] public string? Comment { get; set; }
    }

    public static async Task<List<Dictionary<string, object?>>> DesksAsync(PlanwiseDb db)
    {
        var desks = await db.Projects.Where(p => p.ServiceDeskEnabled && !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
        var ids = desks.Select(d => d.Id).ToList();
        var types = (await db.RequestTypes.Where(t => ids.Contains(t.ProjectId) && t.IsActive)
                .OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync())
            .GroupBy(t => t.ProjectId).ToDictionary(g => g.Key, g => g.ToList());
        return desks.Where(d => types.ContainsKey(d.Id)).Select(d => new Dictionary<string, object?>
        {
            ["key"] = d.Key,
            ["name"] = d.Name,
            ["portal_intro"] = d.PortalIntro,
            ["portal_intro_html"] = Markdown.Render(d.PortalIntro, portal: true),
            ["request_types"] = types[d.Id].Select(t => new { id = t.Id, name = t.Name, description = t.Description, form_hint = t.FormHint, default_level = t.DefaultLevel }).ToList(),
        }).ToList();
    }

    private static async Task<List<Guid>> DeskAdminsAsync(PlanwiseDb db, Guid projectId) =>
        await (from m in db.ProjectMembers
               join u in db.Users on m.UserId equals u.Id
               where m.ProjectId == projectId && m.Role == "admin" && u.IsActive
               select m.UserId).ToListAsync();

    private static string RequestKey(Ctx ctx, string requestId) => $"ticket:{ctx.Actor.UserId}:{requestId}";

    /// <summary>The ticket an earlier request with this id created, if it is still there.</summary>
    private static async Task<(Ticket Ticket, Issue Issue)?> RaisedBeforeAsync(Ctx ctx, Project project, string requestId)
    {
        var remembered = await ctx.Services.GetRequiredService<RateLimiter>().RecallAsync(RequestKey(ctx, requestId));
        if (Text.ParseGuid(remembered) is not { } issueId) return null;
        var requesterId = ctx.Actor.UserId;
        var row = await (from t in ctx.Db.Tickets
                         join i in ctx.Db.Issues on t.IssueId equals i.Id
                         where t.IssueId == issueId && t.ProjectId == project.Id && t.RequesterId == requesterId && i.DeletedAt == null
                         select new { Ticket = t, Issue = i }).FirstOrDefaultAsync();
        return row is null ? null : (row.Ticket, row.Issue);
    }

    /// <summary>
    /// The issue and its ticket row, from a requester's form (docs/ticketing.md, lifecycle 1).
    ///
    /// With a <c>request_id</c> the form can be sent again safely: when the answer to the first
    /// try was lost (a timeout), the second try gets the ticket the first one created instead
    /// of a second ticket. The last value says whether a ticket was created now.
    /// </summary>
    public static async Task<(Ticket Ticket, Issue Issue, bool Created)> CreateTicketAsync(Ctx ctx, TicketIn body)
    {
        var db = ctx.Db;
        var type = await db.RequestTypes.FirstOrDefaultAsync(t => t.Id == body.RequestTypeId && t.ProjectId == ctx.P.Id && t.IsActive)
            ?? throw AppError.Field("request_type_id", "Choose one of this desk's request types.");
        var title = Text.CleanLine(body.Title ?? "");
        if (title.Length == 0) throw AppError.Field("title", "Give it a short title.");
        if (Text.CodePoints(title) > MaxPortalTitle) throw AppError.Field("title", $"Use at most {MaxPortalTitle} characters.");
        var description = Text.Clean(body.Description ?? "").Trim();
        if (Text.CodePoints(description) > MaxPortalDescription)
            throw AppError.Field("description", $"Use at most {MaxPortalDescription} characters.");

        var project = await Workflow.LockProjectAsync(db, ctx.P.Id);
        // Under the project lock: a second try that arrives while the first is still being saved
        // waits here until that one is committed, and then finds its ticket.
        var requestId = body.RequestId;
        if (!string.IsNullOrEmpty(requestId) && await RaisedBeforeAsync(ctx, project, requestId) is { } earlier)
            return (earlier.Ticket, earlier.Issue, false);
        // The default assignee may have left the desk since the type was set up.
        Guid? assignee = type.DefaultAssigneeId is { } a && await Projects.IsMemberAsync(db, project.Id, a) ? a : null;
        var issue = await Issues.InsertIssueAsync(db, project, ctx.Actor.UserId, new IssueInput
        {
            Title = title,
            DescriptionMd = description,
            Type = "task",
            Priority = type.DefaultPriority,
            AssigneeId = assignee,
            ReporterId = ctx.Actor.UserId,
        });
        var ticket = await AddTicketAsync(db, project, issue, type, ctx.Actor.UserId, issue.CreatedAt);
        await Attachments.ClaimForTextAsync(ctx, issue, null, description);
        var recipients = assignee is not null ? [assignee] : (await DeskAdminsAsync(db, project.Id)).Select(id => (Guid?)id).ToList();
        await Notify.SendAsync(db, ctx.Settings, "ticket_created", recipients, ctx.Actor.UserId, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["title"] = issue.Title,
                ["issue_title"] = issue.Title,
                ["actor_name"] = ctx.Actor.DisplayName,
                ["requester_name"] = ctx.Actor.DisplayName,
                ["request_type"] = type.Name,
            });
        await Automation.RunRulesAsync(db, ctx.Settings, project, issue, "created", null, ctx.Actor.UserId, ctx.Actor.DisplayName);
        await db.SaveChangesAsync();
        if (!string.IsNullOrEmpty(requestId))
            await ctx.Services.GetRequiredService<RateLimiter>().RememberAsync(RequestKey(ctx, requestId), issue.Id.ToString(), RequestIdSeconds);
        return (ticket, issue, true);
    }

    /// <summary>
    /// The ticket row for a new issue raised at <paramref name="at"/>, with its level and SLA due
    /// times. The ticket's client is the requester's, else the desk project's
    /// (docs/support-operations.md, 1).
    /// </summary>
    public static async Task<Ticket> AddTicketAsync(PlanwiseDb db, Project project, Issue issue, RequestType type, Guid requesterId, DateTime at)
    {
        var requesterClient = await db.Users.Where(u => u.Id == requesterId).Select(u => u.ClientId).FirstOrDefaultAsync();
        var (firstResponseDue, resolutionDue) = await DueTimesAsync(db, project.Id, type, type.DefaultLevel, at);
        var ticket = new Ticket
        {
            IssueId = issue.Id,
            ProjectId = project.Id,
            RequestTypeId = type.Id,
            RequesterId = requesterId,
            ClientId = requesterClient ?? project.ClientId,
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
        return ticket;
    }

    /// <summary>
    /// One page of the signed-in person's tickets, newest public activity first, and how many
    /// there are in all: the list used to stop at 500 without saying so.
    /// </summary>
    public static async Task<(List<Dictionary<string, object?>> Tickets, int Total)> MyTicketsAsync(PlanwiseDb db, Guid userId, string state,
        int limit = MyTicketsMax, int offset = 0)
    {
        var query =
            from t in db.Tickets
            join i in db.Issues on t.IssueId equals i.Id
            join s in db.Statuses on i.StatusId equals s.Id
            join p in db.Projects on i.ProjectId equals p.Id
            where t.RequesterId == userId && i.DeletedAt == null
                  && (state == "all" || (state == "closed" ? s.Category == "done" : s.Category != "done"))
            select new { t, i, s, p };
        var total = await query.CountAsync();
        // The id breaks ties, so tickets keep one order from page to page.
        var rows = await query
            .OrderByDescending(r => r.t.LastPublicActivityAt).ThenByDescending(r => r.t.CreatedAt).ThenByDescending(r => r.i.Id)
            .Skip(offset).Take(limit).ToListAsync();
        var typeIds = rows.Where(r => r.t.RequestTypeId is not null).Select(r => r.t.RequestTypeId!.Value).ToHashSet();
        var types = await db.RequestTypes.Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id);
        return (rows.Select(r => new Dictionary<string, object?>
        {
            ["key"] = Issues.IssueKey(r.p, r.i),
            ["title"] = r.i.Title,
            ["desk"] = new { key = r.p.Key, name = r.p.Name },
            ["request_type"] = r.t.RequestTypeId is { } tid && types.TryGetValue(tid, out var type) ? new { id = type.Id, name = type.Name } : null,
            ["status"] = new { name = r.s.Name, category = r.s.Category },
            ["waiting_on"] = r.t.WaitingOn,
            ["created_at"] = r.t.CreatedAt,
            // Public activity only: the item's own time also moves with internal notes and
            // edits the requester must not learn about.
            ["updated_at"] = r.t.LastPublicActivityAt,
            ["resolved"] = r.s.Category == "done",
        }).ToList(), total);
    }

    private static Dictionary<string, object?> PortalCommentOut(Comment comment, User? author, Guid requesterId, IReadOnlyDictionary<Guid, string> names) => new()
    {
        ["id"] = comment.Id,
        ["author"] = author is null ? null : new { id = author.Id, display_name = author.DisplayName },
        ["is_agent"] = comment.AuthorId != requesterId,
        ["body"] = comment.BodyMd,
        ["body_html"] = Markdown.Render(comment.BodyMd, names, portal: true),
        ["created_at"] = comment.CreatedAt,
    };

    /// <summary>The requester's view of a ticket: public comments only, portal download links.</summary>
    public static async Task<Dictionary<string, object?>> PortalTicketOutAsync(PlanwiseDb db, Project project, Ticket ticket, Issue issue)
    {
        var status = await db.Statuses.FindAsync(issue.StatusId) ?? throw new InvalidOperationException("status missing");
        var type = ticket.RequestTypeId is { } tid ? await db.RequestTypes.FindAsync(tid) : null;
        var comments = await db.Comments.Where(c => c.IssueId == issue.Id && !c.IsInternal && c.DeletedAt == null)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync();
        var mentionIds = comments.SelectMany(c => Markdown.MentionedUserIds(c.BodyMd)).Concat(Markdown.MentionedUserIds(issue.DescriptionMd));
        var users = await Common.UsersByIdAsync(db, comments.Select(c => (Guid?)c.AuthorId)
            .Concat([ticket.RequesterId, issue.AssigneeId]).Concat(mentionIds.Select(id => (Guid?)id)));
        var names = users.Values.ToDictionary(u => u.Id, u => u.DisplayName);
        var requester = users.GetValueOrDefault(ticket.RequesterId);
        var assignee = issue.AssigneeId is { } aid ? users.GetValueOrDefault(aid) : null;
        return new Dictionary<string, object?>
        {
            ["key"] = Issues.IssueKey(project, issue),
            ["title"] = issue.Title,
            ["description"] = issue.DescriptionMd,
            ["description_html"] = Markdown.Render(issue.DescriptionMd, names, portal: true),
            ["desk"] = new { key = project.Key, name = project.Name },
            ["request_type"] = type is null ? null : new { id = type.Id, name = type.Name },
            ["status"] = new { name = status.Name, category = status.Category },
            ["assignee"] = assignee is null ? null : new { id = assignee.Id, display_name = assignee.DisplayName },
            ["requester"] = requester is null ? null : new { id = requester.Id, display_name = requester.DisplayName },
            ["waiting_on"] = ticket.WaitingOn,
            ["resolved"] = status.Category == "done",
            ["created_at"] = ticket.CreatedAt,
            ["updated_at"] = ticket.LastPublicActivityAt,
            ["resolved_at"] = issue.ResolvedAt,
            ["satisfaction"] = ticket.Satisfaction,
            ["satisfaction_comment"] = ticket.SatisfactionComment,
            ["attachments"] = await Attachments.ListForIssueAsync(db, issue, portal: true, excludeInternal: true),
            ["comments"] = comments.Select(c => PortalCommentOut(c, users.GetValueOrDefault(c.AuthorId), ticket.RequesterId, names)).ToList(),
        };
    }

    /// <summary>A requester's reply (lifecycle 3): notifies the agents and reopens a resolved ticket.</summary>
    public static async Task<Dictionary<string, object?>> AddPortalCommentAsync(Ctx ctx, PortalCommentIn body)
    {
        var db = ctx.Db;
        var (ticket, issue) = ctx.Res<TicketRef>();
        var project = ctx.P;
        Issues.RequireLive(issue);
        var text = Text.Clean(body.Body ?? "").Trim();
        if (text.Length == 0) throw AppError.Field("body", "Write something first.");
        if (Encoding.UTF8.GetByteCount(text) > Issues.MaxText) throw AppError.Field("body", "The comment is too long (100 KB at most).");
        issue = await Issues.LockIssueAsync(db, issue);
        var comment = new Comment { IssueId = issue.Id, AuthorId = ctx.Actor.UserId, BodyMd = text };
        db.Comments.Add(comment);
        await db.SaveChangesAsync();
        await Attachments.ClaimForTextAsync(ctx, issue, comment.Id, text);
        Issues.Event(db, issue, ctx.Actor.UserId, "comment_added", @new: new System.Text.Json.Nodes.JsonObject { ["comment_id"] = comment.Id.ToString() });
        issue.UpdatedAt = DateTime.UtcNow;
        var commenters = await db.Comments.Where(c => c.IssueId == issue.Id && c.DeletedAt == null).Select(c => (Guid?)c.AuthorId).ToListAsync();
        await Notify.SendAsync(db, ctx.Settings, "commented", [issue.AssigneeId, issue.ReporterId, .. commenters], ctx.Actor.UserId, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["issue_title"] = issue.Title,
                ["actor_name"] = ctx.Actor.DisplayName,
                ["comment_id"] = comment.Id.ToString(),
            });
        await OnCommentAddedAsync(ctx, project, issue, comment);
        await db.SaveChangesAsync();
        var users = await Common.UsersByIdAsync(db, Markdown.MentionedUserIds(text).Select(id => (Guid?)id).Append(comment.AuthorId));
        return PortalCommentOut(comment, users.GetValueOrDefault(comment.AuthorId), ticket.RequesterId, users.Values.ToDictionary(u => u.Id, u => u.DisplayName));
    }

    /// <summary>The requester marks the ticket resolved: it moves to the first done status.</summary>
    public static async Task<Dictionary<string, object?>> ResolveAsync(Ctx ctx)
    {
        var db = ctx.Db;
        var (ticket, issue) = ctx.Res<TicketRef>();
        Issues.RequireLive(issue);
        // The project first, then the item: the order a board move and a status change use.
        // The other way round, the two could wait on each other until the database stopped one.
        var project = await Workflow.LockProjectAsync(db, ctx.P.Id);
        issue = await Issues.LockIssueAsync(db, issue);
        var current = await db.Statuses.FindAsync(issue.StatusId);
        if (current?.Category == "done") throw new AppError("conflict", "This ticket is already resolved.");
        var done = await db.Statuses.Where(s => s.ProjectId == project.Id && s.Category == "done").OrderBy(s => s.Position).FirstAsync();
        await Issues.ApplyStatusAsync(db, ctx.Settings, project, issue, done, ctx.Actor.UserId, ctx.Actor.DisplayName);
        issue.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return await PortalTicketOutAsync(db, project, ticket, issue);
    }

    public static async Task<Dictionary<string, object?>> RateAsync(Ctx ctx, RatingIn body)
    {
        var db = ctx.Db;
        var (ticket, issue) = ctx.Res<TicketRef>();
        var status = await db.Statuses.FindAsync(issue.StatusId);
        if (status?.Category != "done") throw new AppError("conflict", "You can rate a ticket once it is resolved.");
        var comment = Text.Clean(body.Comment ?? "").Trim();
        if (Text.CodePoints(comment) > 1000) throw AppError.Field("comment", "Use at most 1000 characters.");
        ticket.Satisfaction = (short)body.Satisfaction;
        ticket.SatisfactionComment = comment;
        ticket.RatedAt = DateTime.UtcNow;
        ticket.UpdatedAt = DateTime.UtcNow;
        Issues.Event(db, issue, ctx.Actor.UserId, "field_changed", "satisfaction", null, System.Text.Json.Nodes.JsonValue.Create(body.Satisfaction));
        await db.SaveChangesAsync();
        return await PortalTicketOutAsync(db, ctx.P, ticket, issue);
    }
}
