using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TaskHub.Config;
using TaskHub.Data;
using TaskHub.Services;

namespace TaskHub.Jobs;

/// <summary>
/// A periodic task. <see cref="Period"/> maps local time to a period key when the task is due
/// (else null); job_runs makes each (task, period) run once.
/// </summary>
public sealed record PeriodicTask(string Name, Func<DateTime, string?> Period, Func<TaskHubDb, Settings, Task<JsonObject>> Run);

/// <summary>Periodic tasks (app/jobs/tasks.py). Each one runs at most once per period, recorded in job_runs.</summary>
public static class Tasks
{
    public const int JobRunsRetentionDays = 90;

    /// <summary>Due once per local day, any time after hour:minute (so missed runs catch up).</summary>
    public static Func<DateTime, string?> DailyAt(int hour, int minute = 0)
    {
        var start = new TimeSpan(hour, minute, 0);
        return nowLocal => nowLocal.TimeOfDay >= start ? nowLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    public static string? Hourly(DateTime nowLocal) => nowLocal.ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture);

    public static async Task<JsonObject> PruneJobRunsAsync(TaskHubDb db, Settings _)
    {
        var deleted = await db.Database.ExecuteSqlAsync(
            $"DELETE FROM job_runs WHERE finished_at < now() - make_interval(days => {JobRunsRetentionDays})");
        return new JsonObject { ["deleted"] = deleted };
    }

    /// <summary>Expired or used sessions and links (after 30 days) and old read notifications.</summary>
    public static async Task<JsonObject> CleanupAuthAsync(TaskHubDb db, Settings _)
    {
        var cutoff = DateTime.UtcNow - TimeSpan.FromDays(30);
        return new JsonObject
        {
            ["sessions"] = await db.Database.ExecuteSqlAsync(
                $"DELETE FROM sessions WHERE coalesce(revoked_at, expires_at) < {cutoff}"),
            ["invites"] = await db.Database.ExecuteSqlAsync(
                $"DELETE FROM invites WHERE coalesce(accepted_at, revoked_at, expires_at) < {cutoff}"),
            ["password_resets"] = await db.Database.ExecuteSqlAsync(
                $"DELETE FROM password_resets WHERE coalesce(used_at, expires_at) < {cutoff}"),
            ["notifications"] = await db.Database.ExecuteSqlAsync(
                $"DELETE FROM notifications WHERE read_at < now() - interval '180 days'"),
        };
    }

    /// <summary>Uploads never attached to an issue or comment within 24 hours (architecture.md 4.4).</summary>
    public static async Task<JsonObject> SweepUploadsAsync(TaskHubDb db, Settings settings) =>
        new() { ["deleted"] = await Attachments.SweepStagedAsync(db, settings) };

    public static readonly IReadOnlyList<PeriodicTask> All =
    [
        new("prune_job_runs", DailyAt(3, 30), PruneJobRunsAsync),
        new("cleanup_auth", DailyAt(3, 40), CleanupAuthAsync),
        new("sweep_uploads", DailyAt(3, 50), SweepUploadsAsync),
        new("due_soon", DailyAt(7, 0), EmailJobs.DueSoonAsync),
        new("email_digest", DailyAt(8, 0), EmailJobs.SendDigestsAsync),
        new("status_alerts", Hourly, EmailJobs.WatchStatusAsync),
        // Ticketing portal: the hourly `sla_breach_alerts` task (notify the assignee, or the
        // desk admins, once per breached SLA target) goes here:
        //   new("sla_breach_alerts", Hourly, <Tickets service>.SlaBreachAlertsAsync),
    ];
}
