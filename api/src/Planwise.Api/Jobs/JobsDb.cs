using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Jobs;

/// <summary>Database contexts for work outside a request (worker, CLI).</summary>
public static class JobsDb
{
    public static PlanwiseDb Create(Settings settings, string? connectionString = null)
    {
        var options = new DbContextOptionsBuilder<PlanwiseDb>();
        PlanwiseDb.Configure(options, connectionString ?? settings.AppConnectionString);
        return new PlanwiseDb(options.Options);
    }
}
