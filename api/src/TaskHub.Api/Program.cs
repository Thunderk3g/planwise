using TaskHub;
using TaskHub.Config;
using TaskHub.Core;
using TaskHub.Data;

// One executable for every TaskHub process (the compose services pick a mode):
//   TaskHub.Api                 the API (default)
//   TaskHub.Api migrate         collation check, then the SQL migrations; exits
//   TaskHub.Api worker          background jobs: email, digests, reminders, clean-up
//   TaskHub.Api cli <command>   admin commands (invite-admin, seed-demo, ...)
//   TaskHub.Api healthcheck api|worker   container health checks (no curl in the image)
var mode = args.Length > 0 ? args[0] : "api";
switch (mode)
{
    case "migrate":
        return await MigrateMain();
    case "worker":
        return await TaskHub.Jobs.WorkerHost.RunAsync(Settings.FromEnvironment());
    case "cli":
        return await TaskHub.Cli.Commands.RunAsync(args[1..]);
    case "healthcheck":
        return await HealthcheckMain(args.Length > 1 ? args[1] : "api");
    case "api":
        var settings = Settings.FromEnvironment();
        var app = ApiApp.Build(settings, args: args.Length > 0 && args[0] == "api" ? args[1..] : args);
        app.Logger.LogInformation("api starting {Version}", settings.Version);
        await app.RunAsync();
        return 0;
    default:
        Console.Error.WriteLine($"unknown mode {mode}; use api, migrate, worker, cli or healthcheck");
        return 2;
}

static async Task<int> MigrateMain()
{
    var settings = Settings.FromEnvironment();
    using var factory = Logging.CreateFactory(settings);
    var log = factory.CreateLogger("taskhub.migrate");
    try
    {
        var applied = await Migrator.MigrateAsync(settings.OwnerConnectionString, log);
        log.LogInformation("migrations up to date ({Count} applied)", applied.Count);
        return 0;
    }
    catch (Migrator.CollationMismatchException ex)
    {
        log.LogError("{Message}", ex.Message);
        return 2;
    }
    catch (Exception ex)
    {
        log.LogError(ex, "migration failed; the previous release keeps running");
        return 1;
    }
}

static async Task<int> HealthcheckMain(string target)
{
    if (target == "worker")
        return TaskHub.Jobs.WorkerHost.IsHealthy(Environment.GetEnvironmentVariable("WORKER_HEARTBEAT_FILE") ?? "/tmp/taskhub-worker-heartbeat") ? 0 : 1;
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        var response = await client.GetAsync("http://127.0.0.1:8000/api/v1/health");
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception)
    {
        return 1;
    }
}

namespace TaskHub
{
    /// <summary>Entry point type, for test hosts.</summary>
    public partial class Program;
}
