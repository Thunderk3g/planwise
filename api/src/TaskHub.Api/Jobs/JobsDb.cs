using Microsoft.EntityFrameworkCore;
using TaskHub.Config;
using TaskHub.Data;

namespace TaskHub.Jobs;

/// <summary>Database contexts for work outside a request (worker, CLI).</summary>
public static class JobsDb
{
    public static TaskHubDb Create(Settings settings, string? connectionString = null)
    {
        var options = new DbContextOptionsBuilder<TaskHubDb>();
        TaskHubDb.Configure(options, connectionString ?? settings.AppConnectionString);
        return new TaskHubDb(options.Options);
    }
}
