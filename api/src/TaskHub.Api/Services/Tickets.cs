using Microsoft.EntityFrameworkCore;
using TaskHub.Config;
using TaskHub.Data;

namespace TaskHub.Services;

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

    public static Dictionary<string, object?> TicketOut(Ticket ticket, Issue issue, User? requester, RequestType? requestType, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        return new Dictionary<string, object?>
        {
            ["requester"] = requester is null ? null : new { id = requester.Id, display_name = requester.DisplayName, email = requester.Email },
            ["request_type"] = requestType is null ? null : new { id = requestType.Id, name = requestType.Name },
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
            ["satisfaction"] = ticket.Satisfaction,
            ["satisfaction_comment"] = ticket.SatisfactionComment,
            ["rated_at"] = ticket.RatedAt,
            ["created_at"] = ticket.CreatedAt,
        };
    }

    /// <summary>The ticket block of an issue's detail, or null when the issue is not a ticket.</summary>
    public static async Task<Dictionary<string, object?>?> TicketOutAsync(TaskHubDb db, Issue issue)
    {
        var ticket = await db.Tickets.FindAsync(issue.Id);
        if (ticket is null) return null;
        var requester = await db.Users.FindAsync(ticket.RequesterId);
        var requestType = ticket.RequestTypeId is { } rt ? await db.RequestTypes.FindAsync(rt) : null;
        return TicketOut(ticket, issue, requester, requestType);
    }

    /// <summary>Called from Issues.ApplyStatusAsync: tell the requester when the category changes.</summary>
    public static async Task OnStatusChangedAsync(TaskHubDb db, Settings settings, Project project, Issue issue, Status oldStatus, Status newStatus, Guid? actorId)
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
}
