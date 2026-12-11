using System.ComponentModel.DataAnnotations;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1/projects/{key}/issues, /api/v1/issues/{issue_key}, statuses, labels, templates (routers/issues.py).</summary>
public static class IssuesEndpoints
{
    public static readonly string[] IssueTypes = ["task", "bug", "story", "epic"];
    public static readonly string[] Categories = ["todo", "in_progress", "done"];

    public sealed class StatusIn
    {
        [MaxLength(80)] public required string Name { get; set; }
        [Required, RegularExpression("^(todo|in_progress|done)$")] public required string Category { get; set; }
    }

    public sealed class StatusPatch
    {
        [MaxLength(80)] public string? Name { get; set; }
        [RegularExpression("^(todo|in_progress|done)$")] public string? Category { get; set; }
    }

    public sealed class StatusOrder
    {
        [MaxLength(50)] public required List<Guid> StatusIds { get; set; }
    }

    public sealed class LabelIn
    {
        [MaxLength(80)] public required string Name { get; set; }
        [MaxLength(20)] public string? Color { get; set; }
    }

    public sealed class LabelPatch
    {
        [MaxLength(80)] public string? Name { get; set; }
        [MaxLength(20)] public string? Color { get; set; }
    }

    public sealed class PreviewIn
    {
        [MaxLength(200_000)] public required string Text { get; set; }
    }

    /// <summary>The list filters shared by issue lists (also used by search and exports).</summary>
    public static async Task<IssueFilters> ListFiltersAsync(Ctx ctx, Query q, Action? alsoRead = null)
    {
        var filters = new IssueFilters
        {
            ProjectId = ctx.Project?.Id,
            StatusIds = q.GuidList("status"),
            Categories = q.EnumList("category", Categories),
            Assignee = q.Str("assignee"),
            LabelIds = q.GuidList("label"),
            Types = q.EnumList("type", IssueTypes),
            Priorities = q.IntList("priority"),
            DueFrom = q.Date("due_from"),
            DueTo = q.Date("due_to"),
            Sprint = q.Str("sprint"),
            NotDone = q.Bool("open_only"),
            TaskListId = q.Guid("task_list"),
            PhaseId = q.Guid("phase"),
        };
        // Every parameter is checked before anything is looked up.
        alsoRead?.Invoke();
        q.Check();
        var parent = q.Str("parent");
        if (!string.IsNullOrEmpty(parent)) filters.ParentId = (await Issues.IssueByKeyAsync(ctx.Db, ctx.Actor, parent)).Id;
        return filters;
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects/{key}/issues", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var limit = 50;
            var filters = await ListFiltersAsync(ctx, q, () => limit = q.Int("limit", 50, min: 1, max: 200));
            return Respond.Ok(await Issues.ListIssuesAsync(ctx.Db, ctx.Actor, filters, q.Str("sort", "updated"), q.Str("cursor"), limit));
        }).Action("issues.list");

        api.MapPost("/projects/{key}/issues", async (Ctx ctx) =>
        {
            var body = await ctx.Body<IssueInput>();
            body.ReporterId = null;
            var issue = await Issues.CreateIssueAsync(ctx, body);
            return Respond.Created(await Issues.IssueDetailAsync(ctx.Db, issue, ctx.Actor));
        }).Action("issues.create");

        api.MapGet("/issues/{issue_key}", async (Ctx ctx) =>
        {
            var output = await Issues.IssueDetailAsync(ctx.Db, ctx.Res<Data.Issue>(), ctx.Actor);
            output["role"] = ctx.Role;
            return Respond.Ok(output);
        }).Action("issue.read");

        api.MapPatch("/issues/{issue_key}", async (Ctx ctx) =>
        {
            var patch = await ctx.Patch<Issues.IssuePatch>();
            var (issue, conflicts) = await Issues.UpdateIssueAsync(ctx, patch);
            var detail = await Issues.IssueDetailAsync(ctx.Db, issue, ctx.Actor);
            if (conflicts.Count > 0)
            {
                // Everything else was saved; only the conflicting fields were not (architecture.md 8).
                return Respond.Error(
                    "edit_conflict", new Dictionary<string, object?> { ["conflicts"] = conflicts, ["issue"] = detail }, offsets: true);
            }
            return Respond.OkWithOffsets(detail);
        }).Action("issue.update");

        api.MapDelete("/issues/{issue_key}", async (Ctx ctx) =>
            Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, await Issues.SetDeletedAsync(ctx, true)))).Action("issue.delete");

        api.MapPost("/issues/{issue_key}/restore", async (Ctx ctx) =>
            Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, await Issues.SetDeletedAsync(ctx, false)))).Action("issue.restore");

        api.MapGet("/issues/{issue_key}/history", async (Ctx ctx) =>
            Respond.Ok(await Issues.HistoryAsync(ctx.Db, ctx.Res<Data.Issue>()))).Action("issue.history");

        // --- statuses ---------------------------------------------------------------------------
        api.MapGet("/projects/{key}/statuses", async (Ctx ctx) =>
            Respond.Ok(await Workflow.ListStatusesAsync(ctx.Db, ctx.P.Id, counts: true))).Action("statuses.list");

        api.MapPost("/projects/{key}/statuses", async (Ctx ctx) =>
        {
            var body = await ctx.Body<StatusIn>();
            return Respond.Created(await Workflow.CreateStatusAsync(ctx, body.Name, body.Category));
        }).Action("statuses.create");

        api.MapPut("/projects/{key}/statuses/order", async (Ctx ctx) =>
        {
            var body = await ctx.Body<StatusOrder>();
            return Respond.Ok(await Workflow.ReorderStatusesAsync(ctx, body.StatusIds));
        }).Action("statuses.reorder");

        api.MapPatch("/projects/{key}/statuses/{status_id}", async (Ctx ctx) =>
        {
            var patch = await ctx.Patch<StatusPatch>();
            return Respond.Ok(await Workflow.UpdateStatusAsync(ctx, patch.Value.Name, patch.Has("name"), patch.Has("category") ? patch.Value.Category : null));
        }).Action("statuses.update");

        api.MapDelete("/projects/{key}/statuses/{status_id}", async (Ctx ctx) =>
        {
            var moveTo = new Query(ctx.Http).Guid("move_to");
            await Workflow.DeleteStatusAsync(ctx, moveTo);
            return Respond.NoContent();
        }).Action("statuses.delete");

        // --- labels -----------------------------------------------------------------------------
        api.MapGet("/projects/{key}/labels", async (Ctx ctx) =>
            Respond.Ok(await Workflow.ListLabelsAsync(ctx.Db, ctx.P.Id))).Action("labels.list");

        api.MapPost("/projects/{key}/labels", async (Ctx ctx) =>
        {
            var body = await ctx.Body<LabelIn>();
            return Respond.Created(await Workflow.CreateLabelAsync(ctx, body.Name, body.Color));
        }).Action("labels.create");

        api.MapPatch("/projects/{key}/labels/{label_id}", async (Ctx ctx) =>
        {
            var patch = await ctx.Patch<LabelPatch>();
            return Respond.Ok(await Workflow.UpdateLabelAsync(ctx, patch.Has("name") ? patch.Value.Name : null, patch.Has("color") ? patch.Value.Color : null));
        }).Action("labels.update");

        api.MapDelete("/projects/{key}/labels/{label_id}", async (Ctx ctx) =>
        {
            await Workflow.DeleteLabelAsync(ctx);
            return Respond.NoContent();
        }).Action("labels.delete");

        // --- templates --------------------------------------------------------------------------
        api.MapGet("/templates", (Ctx ctx) =>
        {
            var project = new Query(ctx.Http).Str("project", "").ToUpperInvariant();
            return Respond.Ok(Templates.ForProject(project).Select(t => new { key = t.Key, name = t.Name, summary = t.Summary, type = t.Type, body = t.Body }));
        }).Action("templates.list");

        api.MapPost("/markdown/preview", async (Ctx ctx) =>
        {
            // The editor's Preview tab: the same rendering and sanitising as saved text.
            var body = await ctx.Body<PreviewIn>();
            var names = await Common.UsersByIdAsync(ctx.Db, Markdown.MentionedUserIds(body.Text));
            return Respond.Ok(new { html = Markdown.Render(body.Text, names.Values.ToDictionary(u => u.Id, u => u.DisplayName)) });
        }).Action("markdown.preview");
    }
}
