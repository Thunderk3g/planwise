using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// The bell: notifications a person can still see (architecture.md 6.2, M10). Port of
/// services/notifications.py.
///
/// Every read filters through VisibleProjectIds(recipient): someone removed from a project
/// or deactivated stops seeing notifications about it at once. Ticket notifications stay
/// visible to the ticket's requester, who is usually not a project member.
/// </summary>
public static class Notifications
{
    public const int Page = 30;

    /// <summary>Kinds that always go to the person who raised a ticket.</summary>
    public static readonly HashSet<string> RequesterKinds = ["ticket_reply", "ticket_status"];

    private static string? Get(JsonObject payload, string key) => payload[key] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        var other => other.ToJsonString(),
    };

    private static string Get(JsonObject payload, string key, string fallback) => Get(payload, key) ?? fallback;

    /// <summary>One plain sentence, used in the bell and in emails. Never description or comment text.</summary>
    public static string Describe(string kind, JsonObject payload)
    {
        var actor = Get(payload, "actor_name") is { Length: > 0 } a ? a : "Someone";
        var key = Get(payload, "issue_key", "");
        var title = Get(payload, "issue_title") ?? Get(payload, "title", "");
        switch (kind)
        {
            case "assigned": return $"{actor} assigned you {key}: {title}";
            case "mentioned": return $"{actor} mentioned you on {key}: {title}";
            case "commented": return $"{actor} commented on {key}: {title}";
            case "status_changed": return $"{actor} moved {key} to {Get(payload, "status", "a new status")}: {title}";
            case "due_soon": return $"{key} is due {Get(payload, "due_label", "soon")}: {title}";
            case "calendar_reminder":
            {
                var where = Get(payload, "project_name", "your project");
                return $"Reminder: {Get(payload, "title", "")} ({Get(payload, "when", "today")}) in {where}";
            }
            case "admin_alert":
                var check = Get(payload, "title", "a check");
                return $"Status page: {check} needs attention. {Get(payload, "summary", "")}".Trim();
            case "ticket_created":
            {
                var requester = Get(payload, "requester_name") is { Length: > 0 } r ? r : "Someone";
                var type = Get(payload, "request_type");
                return string.IsNullOrEmpty(type)
                    ? $"{requester} raised {key}: {title}"
                    : $"{requester} raised {key} ({type}): {title}";
            }
            case "ticket_reply":
            {
                var author = Get(payload, "author_name") is { Length: > 0 } n ? n : "The service desk";
                return $"{author} replied to your request {key}: {title}";
            }
            case "ticket_status":
                return $"Your request {key} is now {Get(payload, "status", "updated")}: {title}";
            case "sla_breached":
            {
                var target = Get(payload, "target") == "first_response" ? "first response" : "resolution";
                return Get(payload, "level") is { Length: > 0 } level
                    ? $"{key} ({level}) missed its {target} target: {title}"
                    : $"{key} missed its {target} target: {title}";
            }
            default: return $"{actor} updated {key}: {title}";
        }
    }

    /// <summary>
    /// Where the notification leads. Requesters follow their tickets in the portal, so a
    /// ticket notification to them (or any notification to a requester account) opens
    /// /portal/t/{key}.
    /// </summary>
    public static string LinkFor(string kind, JsonObject payload, bool recipientIsRequester = false)
    {
        if (kind == "admin_alert") return "/admin/status";
        if (kind == "calendar_reminder" && Get(payload, "project_key") is { Length: > 0 } projectKey)
            return $"/p/{projectKey}/calendar";
        var key = Get(payload, "issue_key");
        if (string.IsNullOrEmpty(key)) return recipientIsRequester ? "/portal" : "/";
        return RequesterKinds.Contains(kind) || recipientIsRequester ? $"/portal/t/{key}" : $"/i/{key}";
    }

    /// <summary>Notifications the person may still see.</summary>
    public static IQueryable<Notification> Visible(PlanwiseDb db, Actor actor)
    {
        var projects = Policy.VisibleProjectIds(db, actor);
        var requested = Policy.RequestedIssueIds(db, actor.UserId);
        return db.Notifications.Where(n => n.UserId == actor.UserId && (
            n.ProjectId == null
            || projects.Contains(n.ProjectId.Value)
            || (n.IssueId != null && requested.Contains(n.IssueId.Value))));
    }

    public static Dictionary<string, object?> NotificationOut(Notification item, bool recipientIsRequester = false) => new()
    {
        ["id"] = item.Id,
        ["kind"] = item.Kind,
        ["text"] = Describe(item.Kind, item.Payload),
        ["link"] = LinkFor(item.Kind, item.Payload, recipientIsRequester),
        ["issue_key"] = Get(item.Payload, "issue_key"),
        ["created_at"] = item.CreatedAt,
        ["read_at"] = item.ReadAt,
    };

    /// <summary>Python's datetime.isoformat() for a UTC value (used in list cursors).</summary>
    private static string IsoFormat(DateTime value)
    {
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        var fraction = utc.Ticks % TimeSpan.TicksPerSecond / 10;
        var format = fraction == 0 ? "yyyy-MM-dd'T'HH:mm:ss" : "yyyy-MM-dd'T'HH:mm:ss.ffffff";
        return utc.ToString(format, CultureInfo.InvariantCulture) + "+00:00";
    }

    public static async Task<Dictionary<string, object?>> ListAsync(
        PlanwiseDb db, Actor actor, bool unreadOnly, string? before, int limit = Page)
    {
        var query = Visible(db, actor);
        if (unreadOnly) query = query.Where(n => n.ReadAt == null);
        if (!string.IsNullOrEmpty(before))
        {
            var parts = before.Split('_', 2);
            if (parts.Length != 2
                || !DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)
                || !Guid.TryParse(parts[1], out var lastId))
                throw Common.FieldError("before", "This list changed. Reload the page.");
            var at = moment.UtcDateTime;
            // Row comparison in SQL: Postgres orders UUIDs differently from .NET.
            query = query.Where(n => EF.Functions.LessThan(ValueTuple.Create(n.CreatedAt, n.Id), ValueTuple.Create(at, lastId)));
        }
        var rows = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit + 1).ToListAsync();
        var page = rows.Take(limit).ToList();
        var next = rows.Count > limit && page.Count > 0 ? $"{IsoFormat(page[^1].CreatedAt)}_{page[^1].Id}" : null;
        return new Dictionary<string, object?>
        {
            ["items"] = page.Select(n => NotificationOut(n, actor.IsRequester)).ToList(),
            ["next_cursor"] = next,
        };
    }

    public static Task<int> UnreadCountAsync(PlanwiseDb db, Actor actor) =>
        Visible(db, actor).CountAsync(n => n.ReadAt == null);

    public static async Task<Dictionary<string, object?>> MarkReadAsync(PlanwiseDb db, Actor actor, Guid notificationId)
    {
        var item = await Visible(db, actor).FirstOrDefaultAsync(n => n.Id == notificationId)
            ?? throw new AppError("not_found", "We can't find that notification.");
        item.ReadAt ??= Common.UtcNow();
        await db.SaveChangesAsync();
        return NotificationOut(item, actor.IsRequester);
    }

    public static Task<int> MarkAllReadAsync(PlanwiseDb db, Actor actor)
    {
        var now = Common.UtcNow();
        return db.Notifications.Where(n => n.UserId == actor.UserId && n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAt, now));
    }
}
