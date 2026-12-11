using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Notification rows (architecture.md 6.2). Only the worker's sweep sends email.
///
/// Recipients are filtered here and again when anything is shown or sent: a person must be
/// active and able to see the project (a member, or a global Admin) or, for a ticket, be
/// its requester. The person who made the change is never notified.
/// </summary>
public static class Notify
{
    public static readonly HashSet<string> Kinds =
    [
        "assigned", "mentioned", "commented", "status_changed", "due_soon", "admin_alert",
        "calendar_reminder",
        // Ticketing portal
        "ticket_created", "ticket_reply", "ticket_status", "sla_breached",
    ];

    public static string EmailState(Settings settings, string kind, string? mode, bool? mentionsNow)
    {
        if (!settings.SmtpConfigured) return "skipped";
        mode ??= "immediate";
        if (mode == "off") return "skipped";
        if (mode == "daily")
            return kind == "mentioned" && mentionsNow != false ? "pending" : "digest";
        return "pending";
    }

    /// <summary>Active people who can see the project, with their email preferences.</summary>
    public static async Task<Dictionary<Guid, (string? Mode, bool? MentionsNow)>> AllowedRecipientsAsync(
        PlanwiseDb db, Guid? projectId, ISet<Guid> userIds, Guid? ticketIssueId = null)
    {
        if (userIds.Count == 0) return [];
        var ids = userIds.ToList();
        var rows = await (from u in db.Users
                          join p in db.NotificationPrefs on u.Id equals p.UserId into prefs
                          from p in prefs.DefaultIfEmpty()
                          where ids.Contains(u.Id) && u.IsActive
                          select new { u.Id, u.IsAdmin, Mode = p == null ? null : p.EmailMode, Now = p == null ? (bool?)null : p.MentionsImmediately })
            .ToListAsync();
        var members = new HashSet<Guid>();
        if (projectId is not null)
        {
            members = (await db.ProjectMembers.Where(m => m.ProjectId == projectId && ids.Contains(m.UserId))
                .Select(m => m.UserId).ToListAsync()).ToHashSet();
        }
        Guid? requester = null;
        if (ticketIssueId is not null)
        {
            requester = await db.Tickets.Where(t => t.IssueId == ticketIssueId).Select(t => (Guid?)t.RequesterId).FirstOrDefaultAsync();
        }
        return rows
            .Where(r => projectId is null || r.IsAdmin || members.Contains(r.Id) || r.Id == requester)
            .ToDictionary(r => r.Id, r => ((string?)r.Mode, r.Now));
    }

    /// <summary>
    /// Create notifications. <paramref name="ticketIssueId"/>: also allow the requester of that
    /// ticket, who is usually not a project member.
    /// </summary>
    public static async Task<int> SendAsync(
        PlanwiseDb db,
        Settings settings,
        string kind,
        IEnumerable<Guid?> recipients,
        Guid? actorId,
        Guid? projectId,
        Guid? issueId,
        object payload,
        string? dedupeKey = null,
        Guid? ticketIssueId = null)
    {
        if (!Kinds.Contains(kind)) throw new ArgumentException($"unknown notification kind {kind}");
        await db.SaveChangesAsync(); // rows referenced below must exist first
        var wanted = recipients.Where(r => r is not null && r != actorId).Select(r => r!.Value).ToHashSet();
        var allowed = await AllowedRecipientsAsync(db, projectId, wanted, ticketIssueId);
        var now = DateTime.UtcNow;
        var payloadJson = (payload as JsonObject ?? Json.ToObject(payload)).ToJsonString();
        var created = 0;
        foreach (var (userId, (mode, mentionsNow)) in allowed)
        {
            var state = EmailState(settings, kind, mode, mentionsNow);
            DateTime? next = state is "pending" or "digest" ? now : null;
            var key = dedupeKey is null ? null : $"{dedupeKey}:{userId}";
            // ON CONFLICT on the partial unique index keeps reminders from repeating.
            var rows = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO notifications (id, user_id, project_id, issue_id, actor_id, kind, payload, email_state, next_attempt_at, dedupe_key)
                VALUES ({Guid.NewGuid()}, {userId}, {projectId}, {issueId}, {actorId}, {kind}, CAST({payloadJson} AS jsonb), {state}, {next}, {key})
                ON CONFLICT (dedupe_key) WHERE dedupe_key IS NOT NULL DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync();
            created += rows.Count;
        }
        return created;
    }
}
