using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1: sprints, project stats, CSV exports, adoption (routers/reports.py).</summary>
public static class ReportsEndpoints
{
    /// <summary>Audits the export, then streams it once the request's transaction has committed.</summary>
    private static IResult Csv(Ctx ctx, Guid? projectId, string name)
    {
        Common.Audit(ctx.Db, ctx.Actor.UserId, "export.csv", projectId is null ? null : "project", projectId, ctx.Ip);
        var filename = $"planwise-{name}-{DateTime.UtcNow:yyyyMMdd}.csv";
        ctx.Http.Response.Headers.ContentDisposition = $"attachment; filename=\"{filename}\"";
        var scopes = ctx.Services.GetRequiredService<IServiceScopeFactory>();
        return Results.Stream(async stream =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PlanwiseDb>();
            await Reports.WriteExportAsync(db, projectId, stream, ctx.Http.RequestAborted);
        }, "text/csv; charset=utf-8");
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects/{key}/sprints", async (Ctx ctx) =>
            Respond.Ok(await Sprints.ListSprintsAsync(ctx.Db, ctx.P.Id))).Action("sprints.list");

        api.MapPost("/projects/{key}/sprints", async (Ctx ctx) =>
            Respond.Created(await Sprints.CreateSprintAsync(ctx, await ctx.Body<Sprints.SprintIn>()))).Action("sprints.create");

        api.MapPatch("/projects/{key}/sprints/{sprint_id}", async (Ctx ctx) =>
            Respond.Ok(await Sprints.UpdateSprintAsync(ctx, await ctx.Patch<Sprints.SprintPatch>()))).Action("sprints.update");

        api.MapPost("/projects/{key}/sprints/{sprint_id}/start", async (Ctx ctx) =>
            Respond.Ok(await Sprints.StartSprintAsync(ctx))).Action("sprints.start");

        api.MapPost("/projects/{key}/sprints/{sprint_id}/complete", async (Ctx ctx) =>
        {
            var body = await ctx.Body<Sprints.CompleteIn>();
            return Respond.Ok(await Sprints.CompleteSprintAsync(ctx, body.CarryTo));
        }).Action("sprints.complete");

        api.MapDelete("/projects/{key}/sprints/{sprint_id}", async (Ctx ctx) =>
        {
            await Sprints.DeleteSprintAsync(ctx);
            return Respond.NoContent();
        }).Action("sprints.delete");

        api.MapGet("/projects/{key}/stats", async (Ctx ctx) =>
            Respond.Ok(await Reports.ProjectStatsAsync(ctx.Db, ctx.P, ctx.Settings))).Action("stats.read");

        api.MapGet("/projects/{key}/export.csv", (Ctx ctx) =>
            Csv(ctx, ctx.P.Id, ctx.P.Key.ToLowerInvariant())).Action("project.export");

        api.MapGet("/admin/export.csv", (Ctx ctx) => Csv(ctx, null, "all")).Action("admin.export");

        api.MapGet("/admin/adoption", async (Ctx ctx) =>
            Respond.Ok(await Reports.AdoptionAsync(ctx.Db))).Action("admin.adoption");
    }
}
