using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;
using static Planwise.Endpoints.ProjectsEndpoints;

namespace Planwise.Endpoints;

/// <summary>
/// Pages, teams, custom fields, workflow rules and following: the routers/planning.py routes
/// backed by services/extras.py.
/// </summary>
public static class ExtrasEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        // --- pages ------------------------------------------------------------------------------
        api.MapGet("/projects/{key}/pages", async (Ctx ctx) => Respond.Ok(await Extras.ListPagesAsync(ctx.Db, ctx.P.Id)))
            .Action("pages.list");

        api.MapPost("/projects/{key}/pages", async (Ctx ctx) =>
        {
            var body = await ctx.Body<PageIn>();
            return Respond.Created(await Extras.CreatePageAsync(ctx, body.Title, body.BodyMd));
        }).Action("pages.create");

        api.MapGet("/projects/{key}/pages/{page_id}", async (Ctx ctx) => Respond.Ok(await Extras.GetPageAsync(ctx)))
            .Action("pages.read");

        api.MapPatch("/projects/{key}/pages/{page_id}", async (Ctx ctx) =>
            Respond.Ok(await Extras.UpdatePageAsync(ctx, await ctx.Body<PagePatchIn>())))
            .Action("pages.update");

        api.MapDelete("/projects/{key}/pages/{page_id}", async (Ctx ctx) =>
        {
            await Extras.DeletePageAsync(ctx);
            return Respond.NoContent();
        }).Action("pages.delete");

        // --- teams ------------------------------------------------------------------------------
        api.MapGet("/teams", async (Ctx ctx) => Respond.Ok(await Extras.ListTeamsAsync(ctx.Db)))
            .Action("teams.list");

        api.MapPost("/teams", async (Ctx ctx) =>
            Respond.Created(await Extras.CreateTeamAsync(ctx, await ctx.Body<TeamIn>())))
            .Action("teams.create");

        api.MapPatch("/teams/{team_id}", async (Ctx ctx, string team_id) =>
        {
            var id = Query.PathGuid(team_id, "team_id");
            return Respond.Ok(await Extras.UpdateTeamAsync(ctx, id, await ctx.Body<TeamPatchIn>()));
        }).Action("teams.update");

        api.MapDelete("/teams/{team_id}", async (Ctx ctx, string team_id) =>
        {
            await Extras.DeleteTeamAsync(ctx, Query.PathGuid(team_id, "team_id"));
            return Respond.NoContent();
        }).Action("teams.delete");

        api.MapPost("/projects/{key}/teams/{team_id}/add", async (Ctx ctx, string team_id) =>
        {
            var id = Query.PathGuid(team_id, "team_id");
            var body = await ctx.Body<AddTeamIn>();
            return Respond.Ok(await Extras.AddTeamToProjectAsync(ctx, id, body.Role));
        }).Action("members.add_team");

        // --- custom fields ------------------------------------------------------------------------
        api.MapGet("/projects/{key}/fields", async (Ctx ctx) => Respond.Ok(await Extras.ListFieldsAsync(ctx.Db, ctx.P.Id)))
            .Action("fields.list");

        api.MapPost("/projects/{key}/fields", async (Ctx ctx) =>
            Respond.Created(await Extras.CreateFieldAsync(ctx, await ctx.Body<FieldIn>())))
            .Action("fields.create");

        api.MapPatch("/projects/{key}/fields/{field_id}", async (Ctx ctx) =>
            Respond.Ok(await Extras.UpdateFieldAsync(ctx, await ctx.Body<FieldPatchIn>())))
            .Action("fields.update");

        api.MapDelete("/projects/{key}/fields/{field_id}", async (Ctx ctx) =>
        {
            await Extras.DeleteFieldAsync(ctx);
            return Respond.NoContent();
        }).Action("fields.delete");

        // --- workflow rules -----------------------------------------------------------------------
        api.MapGet("/projects/{key}/rules", async (Ctx ctx) => Respond.Ok(await Extras.ListRulesAsync(ctx.Db, ctx.P.Id)))
            .Action("rules.list");

        api.MapPost("/projects/{key}/rules", async (Ctx ctx) =>
            Respond.Created(await Extras.CreateRuleAsync(ctx, await ctx.Body<RuleIn>())))
            .Action("rules.create");

        api.MapPatch("/projects/{key}/rules/{rule_id}", async (Ctx ctx) =>
            Respond.Ok(await Extras.UpdateRuleAsync(ctx, await ctx.Patch<RulePatchIn>())))
            .Action("rules.update");

        api.MapDelete("/projects/{key}/rules/{rule_id}", async (Ctx ctx) =>
        {
            await Extras.DeleteRuleAsync(ctx);
            return Respond.NoContent();
        }).Action("rules.delete");

        // --- following --------------------------------------------------------------------------
        api.MapPost("/issues/{issue_key}/follow", async (Ctx ctx) =>
        {
            await Extras.SetFollowingAsync(ctx, true);
            return Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, ctx.Res<Issue>(), ctx.Actor));
        }).Action("issue.follow");

        api.MapDelete("/issues/{issue_key}/follow", async (Ctx ctx) =>
        {
            await Extras.SetFollowingAsync(ctx, false);
            return Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, ctx.Res<Issue>(), ctx.Actor));
        }).Action("issue.unfollow");
    }
}
