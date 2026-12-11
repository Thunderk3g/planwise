using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Services;

namespace Planwise.Jobs;

/// <summary>
/// Worker tasks for notifications (architecture.md 6.1, 6.2, 9.6). Port of app/jobs/email.py.
///
/// - SweepEmail (every tick): sends <c>pending</c> notifications, claimed with
///   FOR UPDATE SKIP LOCKED, in batches of 50 until none are due (at most 500 a tick).
///   Retries after 1 min, 5 min, 30 min, 2 h and 12 h, then <c>failed</c>.
///   A login or connection error stops the sweep and records one health result.
/// - SendDigests (daily, 08:00 local): one email per person listing their <c>digest</c> rows.
///   Each person's rows are settled as soon as their email is sent or refused, so one bad
///   address or a retry after a lost connection never sends anyone the summary twice.
/// - DueSoon (daily): one reminder per issue per due date, for items due within 2 days.
/// - WatchStatus (hourly): a bell notification (and email) to global Admins when a status
///   check changes to warn or critical, at most once per check per day.
///
/// Every send re-checks that the recipient is active and can still see the project, or
/// raised the ticket the notification is about.
/// </summary>
public static class EmailJobs
{
    public static readonly int[] RetryDelays = [60, 300, 1800, 7200, 43200];
    public const int Batch = 50;
    // One tick sends batches until nothing is due, within these limits. One batch a minute
    // (3,000 emails an hour) falls behind when a reminder goes to a large project.
    public const int MaxBatches = 10;
    public const int SweepSeconds = 40;

    /// <summary>Where the periodic tasks here log (they are handed no logger). The worker sets it.</summary>
    public static ILogger Log { get; set; } = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>The batch size in force. Only tests set another value.</summary>
    internal static int BatchSize { get; set; } = Batch;
    public const int DueSoonDays = 2;

    private static string Cut(string value, int length) => value.Length > length ? value[..length] : value;

    private static Task RecordHealthAsync(PlanwiseDb db, bool ok, string? error, JsonObject detail)
    {
        var status = ok ? "ok" : "failed";
        var json = detail.ToJsonString();
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO job_runs (job, period_key, status, finished_at, detail, error)
            VALUES ('email_health', 'latest', {status}, now(), CAST({json} AS jsonb), {error})
            ON CONFLICT (job, period_key) DO UPDATE
               SET status = EXCLUDED.status, finished_at = now(),
                   detail = EXCLUDED.detail, error = EXCLUDED.error
            """);
    }

    /// <summary>Active, and a member of the project (or a global Admin), or the requester of the ticket.</summary>
    public static async Task<bool> CanSeeAsync(PlanwiseDb db, User user, Guid? projectId, Guid? issueId)
    {
        if (!user.IsActive) return false;
        if (projectId is null || user.IsAdmin) return true;
        if (await db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == user.Id)) return true;
        return issueId is not null && await db.Tickets.AnyAsync(t => t.IssueId == issueId && t.RequesterId == user.Id);
    }

    private static bool StillWanted(NotificationPref? pref) => pref is null || pref.EmailMode != "off";

    public static (string Subject, string Body) EmailFor(Settings settings, Notification item, bool recipientIsRequester)
    {
        var sentence = Notifications.Describe(item.Kind, item.Payload);
        var key = item.Payload["issue_key"]?.GetValue<string>();
        var title = item.Payload["issue_title"]?.GetValue<string>() ?? item.Payload["title"]?.GetValue<string>() ?? "";
        var subject = string.IsNullOrEmpty(key) ? $"[Planwise] {sentence}" : $"[Planwise] {key}: {title}";
        var url = settings.PublicUrl + Notifications.LinkFor(item.Kind, item.Payload, recipientIsRequester);
        return (Cut(subject, 200), $"{sentence}\n\nOpen it in Planwise:\n{url}");
    }

    public static async Task<JsonObject> SweepEmailAsync(Settings settings, ILogger log, DateTime? now = null)
    {
        if (!settings.SmtpConfigured) return new JsonObject { ["sent"] = 0, ["skipped"] = "smtp not configured" };
        var moment = now ?? DateTime.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var totals = new JsonObject { ["sent"] = 0 };
        for (var round = 0; round < MaxBatches; round++)
        {
            var (batch, more) = await SweepBatchAsync(settings, log, moment);
            foreach (var (name, value) in batch)
            {
                totals[name] = value is JsonValue number && number.TryGetValue<int>(out var count)
                    ? (totals[name]?.GetValue<int>() ?? 0) + count
                    : value?.DeepClone();
            }
            if (!more || clock.Elapsed.TotalSeconds >= SweepSeconds) break;
        }
        return totals;
    }

    /// <summary>
    /// One batch in one transaction. <c>More</c> says a full batch went through, so there may
    /// be further rows due.
    /// </summary>
    private static async Task<(JsonObject Result, bool More)> SweepBatchAsync(Settings settings, ILogger log, DateTime moment)
    {
        int sent = 0, failed = 0, retried = 0, dropped = 0;
        var size = BatchSize;
        var more = false;
        await using var db = JobsDb.Create(settings);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var rows = await db.Notifications.FromSql($"""
            SELECT * FROM notifications
             WHERE email_state = 'pending' AND next_attempt_at <= {moment}
             ORDER BY next_attempt_at
             LIMIT {size}
               FOR UPDATE SKIP LOCKED
            """).ToListAsync();
        if (rows.Count == 0)
        {
            await transaction.CommitAsync();
            return (new JsonObject { ["sent"] = 0 }, false);
        }
        IMailSender mailer;
        try
        {
            mailer = await MailTransport.Connect(settings, CancellationToken.None);
        }
        catch (Mail.MailConnectionException ex)
        {
            log.LogError("smtp unavailable {Error}", Cut(ex.Message, 300));
            await RecordHealthAsync(db, false, Cut(ex.Message, 500), new JsonObject { ["pending"] = rows.Count });
            await transaction.CommitAsync();
            return (new JsonObject { ["sent"] = 0, ["error"] = "connection" }, false);
        }
        await using (mailer)
        {
            var connectionLost = false;
            foreach (var item in rows)
            {
                var user = await db.Users.FindAsync(item.UserId);
                var pref = await db.NotificationPrefs.FindAsync(item.UserId);
                if (user is null || !await CanSeeAsync(db, user, item.ProjectId, item.IssueId) || !StillWanted(pref))
                {
                    item.EmailState = "skipped";
                    dropped++;
                    continue;
                }
                var (subject, body) = EmailFor(settings, item, user.AccountType == "requester");
                try
                {
                    await mailer.SendAsync(Mail.BuildMessage(settings, user.Email, subject, body, $"n-{item.Id}"));
                }
                catch (Exception ex) when (MailTransport.IsConnectionLost(ex))
                {
                    await RecordHealthAsync(db, false, Cut(ex.Message, 500), []);
                    log.LogError("smtp connection lost {Error}", Cut(ex.Message, 300));
                    connectionLost = true;
                    break;
                }
                catch (Exception ex)
                {
                    item.EmailAttempts++;
                    item.LastError = Cut(ex.Message, 500);
                    if (item.EmailAttempts > RetryDelays.Length)
                    {
                        item.EmailState = "failed";
                        failed++;
                    }
                    else
                    {
                        item.NextAttemptAt = moment.AddSeconds(RetryDelays[item.EmailAttempts - 1]);
                        retried++;
                    }
                    continue;
                }
                item.EmailState = "sent";
                item.SentAt = moment;
                item.LastError = null;
                sent++;
            }
            if (!connectionLost)
            {
                await RecordHealthAsync(db, true, null, new JsonObject { ["sent"] = sent });
                more = rows.Count == size;
            }
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return (new JsonObject { ["sent"] = sent, ["retried"] = retried, ["failed"] = failed, ["skipped"] = dropped }, more);
    }

    /// <summary>Once per local day (job_runs makes it run once even after downtime).</summary>
    public static async Task<JsonObject> SendDigestsAsync(PlanwiseDb db, Settings settings)
    {
        var log = Log;
        if (!settings.SmtpConfigured)
        {
            await db.Notifications.Where(n => n.EmailState == "digest")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EmailState, "skipped"));
            return new JsonObject { ["sent"] = 0, ["skipped"] = "smtp not configured" };
        }
        // Read only: every change to these rows is made by SettleAsync, in its own transaction.
        var rows = await db.Notifications.AsNoTracking().Where(n => n.EmailState == "digest").OrderBy(n => n.CreatedAt).ToListAsync();
        var byUser = rows.GroupBy(n => n.UserId).ToList();
        int sent = 0, refused = 0;
        var now = DateTime.UtcNow;

        // Recorded at once, in its own transaction: whatever happens to the rest of the run,
        // these rows are never sent again.
        async Task SettleAsync(IReadOnlyCollection<Notification> items, string state, string? error = null)
        {
            if (items.Count == 0) return;
            var ids = items.Select(i => i.Id).ToArray();
            DateTime? sentAt = state == "sent" ? now : null;
            await using var own = JobsDb.Create(settings);
            await own.Notifications.Where(n => ids.Contains(n.Id) && n.EmailState == "digest")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EmailState, state)
                    .SetProperty(x => x.SentAt, sentAt)
                    .SetProperty(x => x.LastError, error));
        }

        try
        {
            await using var mailer = await MailTransport.Connect(settings, CancellationToken.None);
            foreach (var group in byUser)
            {
                var items = group.ToList();
                var user = await db.Users.FindAsync(group.Key);
                var visible = new List<Notification>();
                if (user is not null)
                    foreach (var item in items)
                        if (await CanSeeAsync(db, user, item.ProjectId, item.IssueId)) visible.Add(item);
                if (user is null || visible.Count == 0 || !StillWanted(await db.NotificationPrefs.FindAsync(group.Key)))
                {
                    await SettleAsync(items, "skipped");
                    continue;
                }
                var requester = user.AccountType == "requester";
                var lines = visible.Select(i =>
                    $"- {Notifications.Describe(i.Kind, i.Payload)}\n  {settings.PublicUrl}{Notifications.LinkFor(i.Kind, i.Payload, requester)}");
                var body = $"Hello {user.DisplayName},\n\nHere is what happened in Planwise:\n\n" + string.Join("\n", lines);
                try
                {
                    await mailer.SendAsync(Mail.BuildMessage(settings, user.Email,
                        $"[Planwise] Your daily summary ({visible.Count})", body,
                        $"digest-{group.Key}-{now:yyyyMMdd}"));
                }
                catch (MailKit.Net.Smtp.SmtpCommandException ex)
                {
                    // This person's address or message was refused: go on with the others.
                    log.LogWarning("digest refused {UserId} {Error}", group.Key, Cut(ex.Message, 300));
                    await SettleAsync(items, "failed", Cut(ex.Message, 500));
                    refused++;
                    continue;
                }
                catch (Exception ex) when (ex is not Mail.MailConnectionException
                                           && (MailTransport.IsConnectionLost(ex) || ex is TimeoutException or OperationCanceledException))
                {
                    // The connection is gone (or timed out). The job is tried again in a few
                    // minutes; people already sent to are settled, so they are not sent to twice.
                    throw new Mail.MailConnectionException($"{ex.GetType().Name}: {ex.Message}", ex);
                }
                await SettleAsync(visible, "sent");
                await SettleAsync(items.Where(i => !visible.Contains(i)).ToList(), "skipped");
                sent++;
            }
        }
        catch (Mail.MailConnectionException ex)
        {
            // Kept although this run is rolled back.
            await using var own = JobsDb.Create(settings);
            await RecordHealthAsync(own, false, Cut(ex.Message, 500), []);
            throw;
        }
        return new JsonObject { ["sent"] = sent, ["refused"] = refused, ["notifications"] = rows.Count };
    }

    public static async Task<JsonObject> DueSoonAsync(PlanwiseDb db, Settings settings)
    {
        var today = settings.Today();
        var last = today.AddDays(DueSoonDays);
        var rows = await (from issue in db.Issues
                          join project in db.Projects on issue.ProjectId equals project.Id
                          join status in db.Statuses on new { Id = issue.StatusId, issue.ProjectId } equals new { status.Id, status.ProjectId }
                          where issue.DeletedAt == null && issue.AssigneeId != null
                                && issue.DueDate >= today && issue.DueDate <= last
                                && status.Category != "done" && !project.IsArchived
                          select new { issue, project }).ToListAsync();
        var created = 0;
        foreach (var row in rows)
        {
            var due = row.issue.DueDate!.Value;
            var label = due == today ? "today"
                : due == today.AddDays(1) ? "tomorrow"
                : "on " + due.ToString("dd MMM", CultureInfo.InvariantCulture);
            var iso = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            created += await Notify.SendAsync(db, settings, "due_soon", [row.issue.AssigneeId], null,
                row.project.Id, row.issue.Id,
                new JsonObject
                {
                    ["issue_key"] = $"{row.project.Key}-{row.issue.Number}",
                    ["issue_title"] = row.issue.Title,
                    ["due_label"] = label,
                    ["due_date"] = iso,
                },
                dedupeKey: $"due:{row.issue.Id}:{iso}");
        }
        return new JsonObject { ["reminders"] = created };
    }

    public static async Task<JsonObject> WatchStatusAsync(PlanwiseDb db, Settings settings)
    {
        var checks = await Admin.StatusChecksAsync(db, settings);
        var admins = await db.Users.Where(u => u.IsAdmin && u.IsActive).Select(u => (Guid?)u.Id).ToListAsync();
        var day = settings.Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var alerts = 0;
        foreach (var check in checks)
        {
            var level = (string)check["level"]!;
            if (level == "ok") continue;
            alerts += await Notify.SendAsync(db, settings, "admin_alert", admins, null, null, null,
                new JsonObject
                {
                    ["check"] = (string)check["key"]!,
                    ["title"] = (string)check["title"]!,
                    ["level"] = level,
                    ["summary"] = (string)check["summary"]!,
                },
                dedupeKey: $"alert:{check["key"]}:{level}:{day}");
        }
        return new JsonObject { ["alerts"] = alerts };
    }
}
