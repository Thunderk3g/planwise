using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Planwise.Authz;
using Planwise.Http;
using Planwise.Services;
using static Planwise.Endpoints.ProjectsEndpoints;

namespace Planwise.Endpoints;

/// <summary>/api/v1/search, /api/v1/my-work, /api/v1/calendar, /api/v1/saved-filters (routers/search.py).</summary>
public static class SearchEndpoints
{
    public sealed class SavedIn
    {
        [MaxLength(200)] public required string Name { get; set; }
        public required JsonObject Query { get; set; }
    }

    public sealed class SavedPatch
    {
        [MaxLength(200)] public string? Name { get; set; }
        public JsonObject? Query { get; set; }
    }

    private static async Task<IssueFilters> FiltersAsync(Ctx ctx, Query q, bool full)
    {
        var project = q.Str("project");
        var projectId = string.IsNullOrEmpty(project) ? (Guid?)null : (await Search.ProjectByKeyAsync(ctx.Db, ctx.Actor, project)).Id;
        return new IssueFilters
        {
            ProjectId = projectId,
            StatusIds = full ? q.GuidList("status") : [],
            Categories = full ? q.EnumList("category", IssuesEndpoints.Categories) : [],
            Assignee = q.Str("assignee"),
            LabelIds = full ? q.GuidList("label") : [],
            Types = full ? q.EnumList("type", IssuesEndpoints.IssueTypes) : [],
            Priorities = full ? q.IntList("priority") : [],
            DueFrom = full ? q.Date("due_from") : null,
            DueTo = full ? q.Date("due_to") : null,
            NotDone = q.Bool("open_only"),
        };
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/search", async (Ctx ctx) =>
        {
            var q = new Query(ctx.Http);
            var text = q.Str("q", "", maxLength: 500);
            var limit = q.Int("limit", 50, min: 1, max: 200);
            var filters = await FiltersAsync(ctx, q, full: true);
            return Respond.Ok(await Search.SearchAsync(ctx.Db, ctx.Actor, text, filters, q.Str("sort", "updated"), q.Str("cursor"), limit));
        }).Action("search.run");

        api.MapGet("/my-work", async (Ctx ctx) =>
            Respond.Ok(await Search.MyWorkAsync(ctx.Db, ctx.Actor))).Action("mywork.read");

        api.MapGet("/calendar", async (Ctx ctx) =>
        {
            var q = new Query(ctx.Http);
            var start = q.Date("from") ?? throw Query.Invalid("from", "Field required");
            var end = q.Date("to") ?? throw Query.Invalid("to", "Field required");
            var filters = await FiltersAsync(ctx, q, full: false);
            return Respond.Ok(await Search.CalendarAsync(ctx.Db, ctx.Actor, start, end, filters));
        }).Action("mywork.read");

        api.MapGet("/saved-filters", async (Ctx ctx) =>
            Respond.Ok(await Search.ListSavedAsync(ctx.Db, ctx.Actor))).Action("saved_filters.list");

        api.MapPost("/saved-filters", async (Ctx ctx) =>
        {
            var body = await ctx.Body<SavedIn>();
            return Respond.Created(await Search.CreateSavedAsync(ctx.Db, ctx.Actor, body.Name, body.Query));
        }).Action("saved_filters.create");

        api.MapPatch("/saved-filters/{filter_id}", async (Ctx ctx, string filter_id) =>
        {
            var id = PathGuid(filter_id, "filter_id");
            var body = await ctx.Body<SavedPatch>();
            return Respond.Ok(await Search.UpdateSavedAsync(ctx.Db, ctx.Actor, id, body.Name, body.Query));
        }).Action("saved_filters.update");

        api.MapDelete("/saved-filters/{filter_id}", async (Ctx ctx, string filter_id) =>
        {
            await Search.DeleteSavedAsync(ctx.Db, ctx.Actor, PathGuid(filter_id, "filter_id"));
            return Respond.NoContent();
        }).Action("saved_filters.delete");
    }
}
