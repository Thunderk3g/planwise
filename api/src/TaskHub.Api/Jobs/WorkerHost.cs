using TaskHub.Config;

namespace TaskHub.Jobs;

/// <summary>Worker entry point (app/jobs/worker.py). TODO: being ported.</summary>
public static class WorkerHost
{
    public static Task<int> RunAsync(Settings settings) => throw new NotImplementedException();

    /// <summary>Healthy if a tick finished in the last 5 minutes (app/jobs/healthcheck.py).</summary>
    public static bool IsHealthy(string path, double maxAgeSeconds = 300, DateTime? now = null)
    {
        if (!File.Exists(path)) return false;
        var modified = File.GetLastWriteTimeUtc(path);
        return ((now ?? DateTime.UtcNow) - modified).TotalSeconds <= maxAgeSeconds;
    }
}
