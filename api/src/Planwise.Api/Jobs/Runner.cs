using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;

namespace Planwise.Jobs;

/// <summary>
/// Runs due periodic tasks (app/jobs/runner.py). Safe to call any number of times: job_runs
/// makes each (task, period) run once, retries failures a few times, and reclaims runs left
/// 'running' by a crashed worker.
/// </summary>
public static class Runner
{
    public const int MaxAttempts = 3;
    public const int RetryAfterSeconds = 300;
    public const int StaleAfterSeconds = 1800;

    public sealed record TaskResult(string Name, string PeriodKey, string Status, JsonObject Detail);

    public static async Task<Guid?> ClaimAsync(Settings settings, string job, string periodKey)
    {
        await using var db = JobsDb.Create(settings);
        var rows = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO job_runs (job, period_key, status, attempts, started_at)
            VALUES ({job}, {periodKey}, 'running', 1, now())
            ON CONFLICT (job, period_key) DO UPDATE
               SET status = 'running', attempts = job_runs.attempts + 1,
                   started_at = now(), finished_at = NULL, error = NULL
             WHERE (job_runs.status = 'failed'
                    AND job_runs.attempts < {MaxAttempts}
                    AND job_runs.finished_at < now() - make_interval(secs => {RetryAfterSeconds}))
                OR (job_runs.status = 'running'
                    AND job_runs.started_at < now() - make_interval(secs => {StaleAfterSeconds}))
            RETURNING id AS "Value"
            """).ToListAsync();
        return rows.Count > 0 ? rows[0] : null;
    }

    private static async Task FinishAsync(Settings settings, Guid runId, string status, JsonObject detail, string? error)
    {
        await using var db = JobsDb.Create(settings);
        var json = detail.ToJsonString();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE job_runs
               SET status = {status}, finished_at = now(), detail = CAST({json} AS jsonb), error = {error}
             WHERE id = {runId}
            """);
    }

    public static async Task<List<TaskResult>> RunDueTasksAsync(
        Settings settings, ILogger log, DateTime? now = null, IReadOnlyList<PeriodicTask>? tasks = null)
    {
        var nowLocal = settings.ToLocal(now ?? DateTime.UtcNow);
        var results = new List<TaskResult>();
        foreach (var task in tasks ?? Tasks.All)
        {
            var periodKey = task.Period(nowLocal);
            if (periodKey is null) continue;
            var runId = await ClaimAsync(settings, task.Name, periodKey);
            if (runId is null) continue;
            JsonObject detail;
            try
            {
                await using var db = JobsDb.Create(settings);
                await using var transaction = await db.Database.BeginTransactionAsync();
                detail = await task.Run(db, settings);
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                log.LogError(ex, "periodic task failed {Task} {Period}", task.Name, periodKey);
                var error = $"{ex.GetType().Name}: {ex.Message}";
                await FinishAsync(settings, runId.Value, "failed", [], error.Length > 2000 ? error[..2000] : error);
                results.Add(new TaskResult(task.Name, periodKey, "failed", []));
                continue;
            }
            await FinishAsync(settings, runId.Value, "ok", detail, null);
            log.LogInformation("periodic task done {Task} {Period} {Detail}", task.Name, periodKey, detail.ToJsonString());
            results.Add(new TaskResult(task.Name, periodKey, "ok", detail));
        }
        return results;
    }

    public static void WriteHeartbeat(string path) =>
        File.WriteAllText(path, DateTime.UtcNow.ToString("O"));

    /// <summary>Lets the API's status page see the worker (architecture.md 9.6).</summary>
    public static async Task RecordHeartbeatAsync(Settings settings)
    {
        await using var db = JobsDb.Create(settings);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO job_runs (job, period_key, status, finished_at)
            VALUES ('worker', 'heartbeat', 'ok', now())
            ON CONFLICT (job, period_key) DO UPDATE SET finished_at = now(), status = 'ok'
            """);
    }

    /// <summary>One worker tick: the email sweep, due periodic tasks and the heartbeat.</summary>
    public static async Task TickAsync(Settings settings, ILogger log)
    {
        try
        {
            // Every tick, outside job_runs: claiming rows makes it safe to run twice.
            await EmailJobs.SweepEmailAsync(settings, log);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "email sweep failed");
        }
        await RunDueTasksAsync(settings, log);
        await RecordHeartbeatAsync(settings);
        WriteHeartbeat(settings.WorkerHeartbeatFile);
    }

}
