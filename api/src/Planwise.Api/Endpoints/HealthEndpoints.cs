using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Endpoints;

/// <summary>Public health check: 200 or 503 only, no details (M8).</summary>
public static class HealthEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/health", async (PlanwiseDb db) =>
        {
            try
            {
                await db.Database.ExecuteSqlRawAsync("SELECT 1");
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
            {
                throw new AppError("service_unavailable");
            }
            return Respond.Ok(new { status = "ok" });
        }).NoTransaction().ExcludeFromDescription();
    }
}
