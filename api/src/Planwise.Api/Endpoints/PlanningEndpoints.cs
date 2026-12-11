using System.ComponentModel.DataAnnotations;
using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;
using static Planwise.Endpoints.ProjectsEndpoints;

namespace Planwise.Endpoints;

/// <summary>
/// Home, timesheet, approvals, the outline, phases, task lists, documents, dependencies and time
/// logs: the routers/planning.py routes not covered by <see cref="ExtrasEndpoints"/>.
/// </summary>
public static class PlanningEndpoints
{
    public sealed class DependencyIn
    {
        [MaxLength(40)] public required string PredecessorKey { get; set; }
    }

    public static void Map(RouteGroupBuilder api)
    {
        // --- home, timesheet, approvals -------------------------------------------------------
        api.MapGet("/home", async (Ctx ctx) => Respond.Ok(await Home.HomeAsync(ctx.Db, ctx.Actor, ctx.Settings)))
            .Action("home.read");

        api.MapGet("/timesheet", async (Ctx ctx) =>
        {
            var day = new Query(ctx.Http).Date("week") ?? ctx.Settings.Today();
            return Respond.Ok(await Timelogs.TimesheetAsync(ctx.Db, ctx.Actor, day));
        }).Action("timesheet.read");

        api.MapGet("/approvals", async (Ctx ctx) =>
        {
            var state = new Query(ctx.Http).Enum("state", "pending", "approved", "rejected") ?? "pending";
            return Respond.Ok(await Timelogs.ApprovalsAsync(ctx.Db, ctx.Actor, state));
        }).Action("approvals.read");

        // --- outline, phases, task lists ------------------------------------------------------
        api.MapGet("/projects/{key}/outline", async (Ctx ctx) => Respond.Ok(await Planning.OutlineAsync(ctx.Db, ctx.P)))
            .Action("outline.read");

        api.MapPost("/projects/{key}/phases", async (Ctx ctx) =>
            Respond.Created(await Planning.CreatePhaseAsync(ctx, await ctx.Body<Planning.PhaseIn>())))
            .Action("phases.create");

        api.MapPatch("/projects/{key}/phases/{phase_id}", async (Ctx ctx) =>
            Respond.Ok(await Planning.UpdatePhaseAsync(ctx, await ctx.Patch<Planning.PhasePatch>())))
            .Action("phases.update");

        api.MapDelete("/projects/{key}/phases/{phase_id}", async (Ctx ctx) =>
        {
            await Planning.DeletePhaseAsync(ctx);
            return Respond.NoContent();
        }).Action("phases.delete");

        api.MapPost("/projects/{key}/task-lists", async (Ctx ctx) =>
            Respond.Created(await Planning.CreateTaskListAsync(ctx, await ctx.Body<Planning.TaskListIn>())))
            .Action("task_lists.create");

        api.MapPatch("/projects/{key}/task-lists/{task_list_id}", async (Ctx ctx) =>
            Respond.Ok(await Planning.UpdateTaskListAsync(ctx, await ctx.Patch<Planning.TaskListPatch>())))
            .Action("task_lists.update");

        api.MapDelete("/projects/{key}/task-lists/{task_list_id}", async (Ctx ctx) =>
        {
            await Planning.DeleteTaskListAsync(ctx);
            return Respond.NoContent();
        }).Action("task_lists.delete");

        api.MapGet("/projects/{key}/documents", async (Ctx ctx) => Respond.Ok(await Planning.DocumentsAsync(ctx.Db, ctx.P)))
            .Action("documents.list");

        // --- dependencies ---------------------------------------------------------------------
        api.MapPost("/issues/{issue_key}/dependencies", async (Ctx ctx) =>
        {
            var body = await ctx.Body<DependencyIn>();
            var issue = await Planning.AddDependencyAsync(ctx, body.PredecessorKey);
            return Respond.Created(await Issues.IssueDetailAsync(ctx.Db, issue, ctx.Actor));
        }).Action("issue.dependencies.add");

        api.MapDelete("/issues/{issue_key}/dependencies/{predecessor_id}", async (Ctx ctx, string predecessor_id) =>
        {
            var issue = await Planning.RemoveDependencyAsync(ctx, Query.PathGuid(predecessor_id, "predecessor_id"));
            return Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, issue, ctx.Actor));
        }).Action("issue.dependencies.remove");

        // --- time logs ------------------------------------------------------------------------
        api.MapGet("/issues/{issue_key}/time-logs", async (Ctx ctx) =>
            Respond.Ok(await Timelogs.ListForIssueAsync(ctx.Db, ctx.Res<Issue>())))
            .Action("issue.time_logs.list");

        api.MapPost("/issues/{issue_key}/time-logs", async (Ctx ctx) =>
            Respond.Created(await Timelogs.AddLogAsync(ctx, await ctx.Body<Timelogs.TimeLogIn>())))
            .Action("issue.time_logs.add");

        api.MapPut("/issues/{issue_key}/time-logs/day", async (Ctx ctx) =>
        {
            var body = await ctx.Body<Timelogs.DayIn>();
            return Respond.Ok(await Timelogs.SetDayAsync(ctx, body.LogDate, body.Hours));
        }).Action("issue.time_logs.set_day");

        api.MapPatch("/projects/{key}/time-logs/{time_log_id}", async (Ctx ctx) =>
            Respond.Ok(await Timelogs.UpdateLogAsync(ctx, await ctx.Patch<Timelogs.TimeLogPatch>())))
            .Action("time_logs.update");

        api.MapDelete("/projects/{key}/time-logs/{time_log_id}", async (Ctx ctx) =>
        {
            await Timelogs.DeleteLogAsync(ctx);
            return Respond.NoContent();
        }).Action("time_logs.delete");

        api.MapPost("/projects/{key}/time-logs/{time_log_id}/approve", async (Ctx ctx) =>
            Respond.Ok(await Timelogs.DecideAsync(ctx, approve: true)))
            .Action("time_logs.approve");

        api.MapPost("/projects/{key}/time-logs/{time_log_id}/reject", async (Ctx ctx) =>
            Respond.Ok(await Timelogs.DecideAsync(ctx, approve: false)))
            .Action("time_logs.reject");
    }
}
