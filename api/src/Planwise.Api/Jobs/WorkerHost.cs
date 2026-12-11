using System.Runtime.InteropServices;
using Planwise.Config;
using Planwise.Core;

namespace Planwise.Jobs;

/// <summary>
/// Worker entry point (app/jobs/worker.py): one tick every 60 seconds, run in this process.
/// Postgres records what is due (job_runs) and the email sweep claims rows with
/// SKIP LOCKED, so a second worker can never send or run anything twice.
///
/// The Python worker also runs meeting work every 15 seconds (jobs/meetings.py, MEETINGS_INTERVAL_SECONDS).
/// That loop belongs here, next to <see cref="RunLoopAsync"/>, when meetings are ported.
/// </summary>
public static class WorkerHost
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);

    public static async Task<int> RunAsync(Settings settings)
    {
        using var factory = Logging.CreateFactory(settings);
        var log = factory.CreateLogger("planwise.worker");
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
        await RunLoopAsync(settings, log, TickInterval, stop.Token);
        log.LogInformation("worker stopped");
        return 0;
    }

    /// <summary>Ticks until cancelled. A failed tick is logged; the next one runs as usual.</summary>
    public static async Task RunLoopAsync(Settings settings, ILogger log, TimeSpan interval, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Runner.TickAsync(settings, log);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "tick failed");
            }
            try
            {
                await Task.Delay(interval, stop);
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
