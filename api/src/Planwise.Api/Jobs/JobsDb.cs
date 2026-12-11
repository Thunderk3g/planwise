using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Jobs;

/// <summary>
/// Database contexts for work outside a request (worker, CLI). They share a pool of their own
/// of at most <see cref="Settings.WorkerPoolSize"/> connections.
/// </summary>
public static class JobsDb
{
    public static PlanwiseDb Create(Settings settings, string? connectionString = null)
    {
        var options = new DbContextOptionsBuilder<PlanwiseDb>();
        PlanwiseDb.Configure(options, connectionString ?? settings.WorkerConnectionString);
        return new PlanwiseDb(options.Options);
    }
}
