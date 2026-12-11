using System.Runtime.InteropServices;
using Planwise.Config;
using Planwise.Core;

namespace Planwise.Jobs;

/// <summary>
/// Worker entry point (app/jobs/worker.py): one tick every 60 seconds and a short run of
/// meeting work every 15 seconds, run in this process, one after the other as the Python
/// worker ran its queue. Postgres records what is due (job_runs); the email sweep and the
/// meeting claim use SKIP LOCKED, so a second worker can never send or run anything twice.
/// </summary>
public static class WorkerHost
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);
    /// <summary>How often the worker looks for a meeting to work on (with none waiting it is one query).</summary>
    public static readonly TimeSpan MeetingsInterval = TimeSpan.FromSeconds(15);

    public static async Task<int> RunAsync(Settings settings)
    {
        using var factory = Logging.CreateFactory(settings);
        var log = factory.CreateLogger("planwise.worker");
        EmailJobs.Log = factory.CreateLogger("planwise.email");
        Security.UseFastHashing(settings.FastPasswordHashing && settings.IsTest);
        using var stop = new CancellationTokenSource();
        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            stop.Cancel();
        }
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        log.LogInformation("worker starting {Version}", settings.Version);
        Outside.OutsideHttp.Log = factory.CreateLogger("planwise.outside");
        await RunLoopAsync(settings, log, TickInterval, stop.Token, MeetingsInterval);
        log.LogInformation("worker stopped");
        return 0;
    }

    /// <summary>
    /// Ticks until cancelled; with <paramref name="meetingsInterval"/> also does meeting work
    /// that often. A failed run is logged; the next one runs as usual.
    /// </summary>
    public static async Task RunLoopAsync(Settings settings, ILogger log, TimeSpan interval, CancellationToken stop,
        TimeSpan? meetingsInterval = null)
    {
        var wait = meetingsInterval is { } often && often < interval ? often : interval;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var nextTick = TimeSpan.Zero;
        while (!stop.IsCancellationRequested)
        {
            if (clock.Elapsed >= nextTick)
            {
                nextTick = clock.Elapsed + interval;
                try
                {
                    await Runner.TickAsync(settings, log);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "tick failed");
                }
            }
            if (meetingsInterval is not null)
            {
                try
                {
                    await MeetingJobs.WorkAsync(settings, log);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "meeting work failed");
                }
            }
            try
            {
                await Task.Delay(wait, stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Healthy if a tick finished in the last 5 minutes (app/jobs/healthcheck.py).</summary>
    public static bool IsHealthy(string path, double maxAgeSeconds = 300, DateTime? now = null)
    {
        if (!File.Exists(path)) return false;
        var modified = File.GetLastWriteTimeUtc(path);
        return ((now ?? DateTime.UtcNow) - modified).TotalSeconds <= maxAgeSeconds;
    }
}
