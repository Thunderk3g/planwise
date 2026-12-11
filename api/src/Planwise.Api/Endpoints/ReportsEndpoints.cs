using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1: sprints, project stats, CSV exports, adoption and the Reports area (routers/reports.py).</summary>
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

        // --- the Reports area ---------------------------------------------------------------------
        // Each report has a page form (JSON) and a CSV form. The CSV is for project admins and
        // every download is written to the audit log with the report and the period.
        api.MapGet("/projects/{key}/reports/status", async (Ctx ctx) =>
            Respond.Ok(await StatusReportAsync(ctx))).Action("reports.status");

        api.MapGet("/projects/{key}/reports/status.csv", async (Ctx ctx) =>
            ReportCsv(ctx, await StatusReportAsync(ctx), ctx.P.Id)).Action("reports.status_export");

        api.MapGet("/reports/projects", async (Ctx ctx) =>
            Respond.Ok(await ProjectsReportAsync(ctx, administeredOnly: false))).Action("reports.projects");

        api.MapGet("/reports/projects.csv", async (Ctx ctx) =>
        {
            var report = await ProjectsReportAsync(ctx, administeredOnly: true);
            MustAdminister(ctx, report);
            return ReportCsv(ctx, report);
        }).Action("reports.projects_export");

        api.MapGet("/reports/time", async (Ctx ctx) =>
            Respond.Ok(await TimeReportAsync(ctx, administeredOnly: false))).Action("reports.time");

        api.MapGet("/reports/time.csv", async (Ctx ctx) =>
        {
            var report = await TimeReportAsync(ctx, administeredOnly: true);
            MustAdminister(ctx, report);
            return ReportCsv(ctx, report);
        }).Action("reports.time_export");
    }

    private static ILogger ReportLog(Ctx ctx) =>
        ctx.Services.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.reports");

    private static (DateOnly? Start, DateOnly? End) ReportPeriod(Query q)
    {
        DateOnly? start = null, end = null;
        Query.All(() => start = q.Date("start_date"), () => end = q.Date("end_date"));
        return (start, end);
    }

    private static Task<Dictionary<string, object?>> StatusReportAsync(Ctx ctx)
    {
        var (start, end) = ReportPeriod(new Query(ctx.Http));
        return ReportPages.ProjectStatusAsync(ctx.Db, ctx.Actor, ctx.Settings, ctx.P, ctx.Role, start, end, ReportLog(ctx));
    }

    private static Task<Dictionary<string, object?>> ProjectsReportAsync(Ctx ctx, bool administeredOnly)
    {
        var (start, end) = ReportPeriod(new Query(ctx.Http));
        return ReportPages.AllProjectsAsync(ctx.Db, ctx.Actor, ctx.Settings, start, end, administeredOnly, ReportLog(ctx));
    }

    private static Task<Dictionary<string, object?>> TimeReportAsync(Ctx ctx, bool administeredOnly)
    {
        var q = new Query(ctx.Http);
        DateOnly? start = null, end = null;
        Guid? person = null;
        Query.All(() => start = q.Date("start_date"), () => end = q.Date("end_date"), () => person = q.Guid("person"));
        var project = q.Str("project");
        return ReportPages.TimeByPersonAsync(ctx.Db, ctx.Actor, ctx.Settings, start, end, project, person, administeredOnly, ReportLog(ctx));
    }

    /// <summary>Cross-project CSV files hold only projects the person administers; with none, no file.</summary>
    private static void MustAdminister(Ctx ctx, Dictionary<string, object?> report)
    {
        if (report["can_export"] is not true) throw ctx.Deny(403, "administers_no_project");
    }

    private static IResult ReportCsv(Ctx ctx, Dictionary<string, object?> report, Guid? projectId = null)
    {
        var details = new Dictionary<string, object?> { ["report"] = report["report"] };
        foreach (var (name, value) in (Dictionary<string, object?>)report["period"]!) details[name] = ReportPages.Cell(value);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "report.csv", projectId is null ? null : "project", projectId, ctx.Ip, details);
        ctx.Http.Response.Headers.ContentDisposition = $"attachment; filename=\"{ReportPages.CsvName(report)}\"";
        return Results.Bytes(System.Text.Encoding.UTF8.GetBytes(ReportPages.ToCsv(report)), "text/csv; charset=utf-8");
    }
}
