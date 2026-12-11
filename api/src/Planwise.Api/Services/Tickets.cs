using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Service desk tickets (docs/ticketing.md): one row per ticket next to its issue, SLA states,
/// and the hooks the issue and comment paths call.
/// </summary>
public static partial class Tickets
{
    public const double AtRiskShare = 0.25;

    /// <summary>The state of one SLA target.</summary>
    public static string SlaState(DateTime createdAt, DateTime? dueAt, DateTime? metAt, DateTime now)
    {
        if (dueAt is null) return "none";
        if (metAt is not null) return metAt <= dueAt ? "met" : "missed";
        if (now > dueAt) return "breached";
        var window = (dueAt.Value - createdAt).TotalSeconds;
        var left = (dueAt.Value - now).TotalSeconds;
        return window > 0 && left <= window * AtRiskShare ? "at_risk" : "on_track";
    }

    /// <summary>Hours from the ticket's creation to its resolution (or now), to one decimal place.</summary>
    public static double ElapsedHours(Ticket ticket, Issue issue, DateTime now) =>
        Math.Round(((issue.ResolvedAt ?? now) - ticket.CreatedAt).TotalHours, 1, MidpointRounding.ToEven);

    public static Dictionary<string, object?> TicketOut(Ticket ticket, Issue issue, User? requester, RequestType? requestType,
        Client? client = null, decimal loggedHours = 0, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        return new Dictionary<string, object?>
        {
            ["requester"] = requester is null ? null : new { id = requester.Id, display_name = requester.DisplayName, email = requester.Email },
            ["request_type"] = requestType is null ? null : new { id = requestType.Id, name = requestType.Name },
            ["client"] = Clients.Brief(client),
            ["level"] = ticket.Level,
            ["waiting_on"] = ticket.WaitingOn,
            ["first_responded_at"] = ticket.FirstRespondedAt,
            ["first_response"] = new
            {
                due_at = ticket.FirstResponseDueAt,
                state = SlaState(ticket.CreatedAt, ticket.FirstResponseDueAt, ticket.FirstRespondedAt, at),
            },
            ["resolution"] = new
            {
                due_at = ticket.ResolutionDueAt,
                state = SlaState(ticket.CreatedAt, ticket.ResolutionDueAt, issue.ResolvedAt, at),
            },
            ["elapsed_hours"] = ElapsedHours(ticket, issue, at),
            ["logged_hours"] = (double)Math.Round(loggedHours, 2, MidpointRounding.ToEven),
            ["satisfaction"] = ticket.Satisfaction,
            ["satisfaction_comment"] = ticket.SatisfactionComment,
            ["rated_at"] = ticket.RatedAt,
            ["created_at"] = ticket.CreatedAt,
        };
    }

    /// <summary>The ticket block of an issue's detail, or null when the issue is not a ticket.</summary>
    public static async Task<Dictionary<string, object?>?> TicketOutAsync(PlanwiseDb db, Issue issue)
    {
        var ticket = await db.Tickets.FindAsync(issue.Id);
        if (ticket is null) return null;
        return (await TicketsOutAsync(db, [(ticket, issue)]))[issue.Id];
    }

    /// <summary>Called from Issues.ApplyStatusAsync: tell the requester when the category changes.</summary>
    public static async Task OnStatusChangedAsync(PlanwiseDb db, Settings settings, Project project, Issue issue, Status oldStatus, Status newStatus, Guid? actorId)
    {
        if (oldStatus.Category == newStatus.Category) return;
        var ticket = await db.Tickets.FindAsync(issue.Id);
        if (ticket is null) return;
        ticket.UpdatedAt = DateTime.UtcNow;
        ticket.LastPublicActivityAt = DateTime.UtcNow;
        if (newStatus.Category == "done") ticket.WaitingOn = "requester";
        else if (oldStatus.Category == "done") ticket.WaitingOn = "agent";
        await Notify.SendAsync(db, settings, "ticket_status", [ticket.RequesterId], actorId, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["title"] = issue.Title,
                ["issue_title"] = issue.Title,
                ["status"] = newStatus.Name,
                ["category"] = newStatus.Category,
            },
            ticketIssueId: issue.Id);
    }

    /// <summary>A short plain-text excerpt of markdown for notification payloads.</summary>
    public static string Excerpt(string markdown, int max = 140)
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(markdown, @"\s+", " ").Trim();
        return Text.CodePoints(plain) <= max ? plain : string.Concat(plain.EnumerateRunes().Take(max - 1).Select(r => r.ToString())) + "…";
    }

    /// <summary>
    /// Called after a comment is added to an issue (staff app and portal alike). On a ticket, a
    /// public reply from anyone but the requester is an agent reply: it meets the first-response
    /// target, waits on the requester and notifies them. A reply from the requester waits on the
    /// agents and reopens a resolved ticket. Internal notes change nothing here.
    /// </summary>
    public static async Task OnCommentAddedAsync(Ctx ctx, Project project, Issue issue, Comment comment)
    {
        if (comment.IsInternal) return;
        var ticket = await ctx.Db.Tickets.FindAsync(issue.Id);
        if (ticket is null) return;
        var now = DateTime.UtcNow;
        ticket.LastPublicActivityAt = now;
        ticket.UpdatedAt = now;
        if (comment.AuthorId == ticket.RequesterId)
        {
            ticket.WaitingOn = "agent";
            var status = await ctx.Db.Statuses.FindAsync(issue.StatusId);
            if (status?.Category == "done")
            {
                var reopen = await ctx.Db.Statuses.Where(s => s.ProjectId == project.Id && s.Category == "todo")
                    .OrderBy(s => s.Position).FirstAsync();
                await Issues.ApplyStatusAsync(ctx.Db, ctx.Settings, project, issue, reopen, ctx.Actor.UserId, ctx.Actor.DisplayName);
                issue.UpdatedAt = now;
            }
            return;
        }
        ticket.FirstRespondedAt ??= comment.CreatedAt;
        ticket.WaitingOn = "requester";
        await Notify.SendAsync(ctx.Db, ctx.Settings, "ticket_reply", [ticket.RequesterId], comment.AuthorId, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["title"] = issue.Title,
                ["issue_title"] = issue.Title,
                ["author_name"] = ctx.Actor.DisplayName,
                ["actor_name"] = ctx.Actor.DisplayName,
                ["excerpt"] = Excerpt(comment.BodyMd),
            },
            ticketIssueId: issue.Id);
    }
}
