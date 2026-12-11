using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Planwise.Cli;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Periodic tasks, job_runs, the tick and heartbeat (tests/test_jobs.py), and the CLI (tests/test_cli.py).</summary>
public class JobsTests(TestEnv env) : ApiTest(env)
{
    // 04:00 in Kathmandu (UTC+05:45), after the 03:30 daily slot.
    private static readonly DateTime AfterSlot = new(2026, 12, 1, 22, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime BeforeSlot = new(2026, 12, 1, 21, 0, 0, DateTimeKind.Utc); // 02:45 local, 2 Dec

    private readonly ILogger _log = NullLogger.Instance;

    private sealed record Row(string Job, string PeriodKey, string Status, short Attempts, string? Error);

    private async Task<List<Row>> Rows()
    {
        await using var db = Env.Db();
        return await db.JobRuns.OrderBy(r => r.Job).Select(r => new Row(r.Job, r.PeriodKey, r.Status, r.Attempts, r.Error)).ToListAsync();
    }

    private static PeriodicTask Counting(List<string> calls, bool fail = false) => new("test_task", Tasks.DailyAt(3, 30), (_, _) =>
    {
        calls.Add("run");
        if (fail) throw new InvalidOperationException("boom");
        return Task.FromResult(new JsonObject { ["done"] = true });
    });

    [Fact]
    public void DailyAtPeriod()
    {
        var period = Tasks.DailyAt(3, 30);
        Assert.Null(period(new DateTime(2026, 12, 2, 3, 29, 0)));
        Assert.Equal("2026-12-02", period(new DateTime(2026, 12, 2, 3, 30, 0)));
        Assert.Equal("2026-12-02", period(new DateTime(2026, 12, 2, 23, 59, 0)));
        Assert.Equal("2026-12-02T23", Tasks.Hourly(new DateTime(2026, 12, 2, 23, 59, 0)));
    }

    [Fact]
    public async Task TaskRunsOncePerPeriod()
    {
        var calls = new List<string>();
        var task = Counting(calls);
        var first = await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [task]);
        var second = await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [task]);
        Assert.Equal(["ok"], first.Select(r => r.Status));
        Assert.Empty(second);
        Assert.Single(calls);
        Assert.Equal([new Row("test_task", "2026-12-02", "ok", 1, null)], await Rows());
    }

    [Fact]
    public async Task TaskNotDueBeforeSlot()
    {
        var calls = new List<string>();
        Assert.Empty(await Runner.RunDueTasksAsync(Env.Settings, _log, BeforeSlot, [Counting(calls)]));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task FailedTaskIsRetriedLaterThenGivesUp()
    {
        var calls = new List<string>();
        var task = Counting(calls, fail: true);
        Assert.Equal("failed", (await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [task]))[0].Status);
        Assert.Empty(await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [task])); // too soon
        for (var i = 0; i < Runner.MaxAttempts + 1; i++)
        {
            await using (var db = Env.Db())
                await db.Database.ExecuteSqlRawAsync("UPDATE job_runs SET finished_at = now() - interval '1 hour'");
            await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [task]);
        }
        Assert.Equal(Runner.MaxAttempts, calls.Count);
        var row = (await Rows())[0];
        Assert.Equal("failed", row.Status);
        Assert.Equal(Runner.MaxAttempts, row.Attempts);
        Assert.Equal("InvalidOperationException: boom", row.Error);
    }

    [Fact]
    public async Task StaleRunningTaskIsReclaimed()
    {
        await using (var db = Env.Db())
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO job_runs (job, period_key, status, started_at) VALUES ('test_task', '2026-12-02', 'running', now() - interval '2 hours')");
        var results = await Runner.RunDueTasksAsync(Env.Settings, _log, AfterSlot, [Counting([])]);
        Assert.Equal(["ok"], results.Select(r => r.Status));
        Assert.Equal(2, (await Rows())[0].Attempts);
    }

    [Fact]
    public async Task PruneJobRuns()
    {
        await using (var db = Env.Db())
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO job_runs (job, period_key, status, finished_at) VALUES ('old', 'a', 'ok', now() - interval '91 days'), ('new', 'b', 'ok', now())");
        await using (var db = Env.Db())
            Assert.Equal(1, (int)(await Tasks.PruneJobRunsAsync(db, Env.Settings))["deleted"]!);
        Assert.Equal(["new"], (await Rows()).Select(r => r.Job));
    }

    [Fact]
    public async Task TickRunsTasksAndWritesHeartbeat()
    {
        var dir = Directory.CreateTempSubdirectory("planwise-heartbeat");
        try
        {
            var heartbeat = Path.Combine(dir.FullName, "heartbeat");
            var settings = Env.Settings with { WorkerHeartbeatFile = heartbeat };
            await Runner.TickAsync(settings, _log);
            Assert.True(WorkerHost.IsHealthy(heartbeat));
            Assert.False(WorkerHost.IsHealthy(heartbeat, now: File.GetLastWriteTimeUtc(heartbeat).AddSeconds(301)));
            Assert.False(WorkerHost.IsHealthy(Path.Combine(dir.FullName, "missing")));
            await using var db = Env.Db();
            Assert.True(await db.JobRuns.AnyAsync(r => r.Job == "worker" && r.PeriodKey == "heartbeat"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task WorkerLoopStopsWhenAsked()
    {
        var dir = Directory.CreateTempSubdirectory("planwise-heartbeat");
        try
        {
            var settings = Env.Settings with { WorkerHeartbeatFile = Path.Combine(dir.FullName, "hb") };
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await WorkerHost.RunLoopAsync(settings, _log, TimeSpan.FromMilliseconds(100), stop.Token);
            Assert.True(File.Exists(settings.WorkerHeartbeatFile));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    // --- CLI ----------------------------------------------------------------------------------
    [Fact]
    public async Task InviteAdminCreatesTheFeedbackProject()
    {
        var link = await Commands.InviteAdminAsync(Env.Settings, "first@example.com");
        Assert.Contains("/accept#token=", link);
        await using var db = Env.Db();
        Assert.Equal("Planwise feedback", (await db.Projects.FirstAsync(p => p.Key == "FEED")).Name);
        Assert.True((await db.Invites.FirstAsync()).MakeAdmin);
        // Again: no second feedback project.
        await Commands.InviteAdminAsync(Env.Settings, "second@example.com");
        Assert.Equal(1, await db.Projects.CountAsync(p => p.Key == "FEED"));
    }

    [Fact]
    public async Task CreateUserChecksThePassword()
    {
        var refused = await Assert.ThrowsAsync<Planwise.Core.AppError>(() =>
            Commands.CreateUserAsync(Env.Settings, "a@example.com", "A", "short", admin: false));
        Assert.Contains("at least", refused.Message);
        await Commands.CreateUserAsync(Env.Settings, "a@example.com", "A", "long enough password", admin: true);
        await using (var db = Env.Db())
            Assert.True((await db.Users.FirstAsync(u => u.Email == "a@example.com")).IsAdmin);
        await Assert.ThrowsAsync<Commands.CommandError>(() =>
            Commands.CreateUserAsync(Env.Settings, "A@example.com", "A", "long enough password", admin: false));
        await Commands.CreateUserAsync(Env.Settings, "r@example.com", "R", "long enough password", admin: false, requester: true);
        await using (var db = Env.Db())
            Assert.Equal("requester", (await db.Users.FirstAsync(u => u.Email == "r@example.com")).AccountType);
    }

    [Fact]
    public async Task SeedE2EAndLoadAreRepeatable()
    {
        await Commands.SeedE2EAsync(Env.Settings);
        await Commands.SeedE2EAsync(Env.Settings);
        await Commands.SeedLoadAsync(Env.Settings, 3);
        await Commands.SeedLoadAsync(Env.Settings, 3);
        await using var db = Env.Db();
        Assert.Equal(
            ["load-01@example.com", "load-02@example.com", "load-03@example.com"],
            await db.Users.Where(u => u.Email.StartsWith("load-")).OrderBy(u => u.Email).Select(u => u.Email).ToListAsync());
        Assert.Equal(1, await db.Projects.CountAsync(p => p.Key == "E2E"));
        var project = await db.Projects.FirstAsync(p => p.Key == "E2E");
        Assert.Equal(5, await db.ProjectMembers.CountAsync(m => m.ProjectId == project.Id));
    }

    [Fact]
    public async Task MainRefusesDemoDataInProduction()
    {
        var production = Env.Settings with { Env = "production" };
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, await Commands.RunAsync(["seed-demo"], production, output, error));
        Assert.Equal(2, await Commands.RunAsync(["seed-e2e"], production, output, error));
        Assert.Equal(2, await Commands.RunAsync(["seed-load"], production, output, error));
        Assert.Equal(2, await Commands.RunAsync(["no-such-command"], Env.Settings, output, error));
    }
}
