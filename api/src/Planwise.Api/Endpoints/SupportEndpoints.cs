using Planwise.Authz;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>
/// Support operations (docs/support-operations.md): clients, the agent's ticket client/level
/// change, the support overview, the SLA report and the time report. Staff only.
/// </summary>
public static class SupportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/clients", async (Ctx ctx) => Respond.Ok(await Clients.ListActiveAsync(ctx.Db))).Action("clients.list");

        api.MapGet("/admin/clients", async (Ctx ctx) => Respond.Ok(await Clients.AdminListAsync(ctx.Db))).Action("admin.clients.list");

        api.MapPost("/admin/clients", async (Ctx ctx) =>
            Respond.Created(await Clients.CreateAsync(ctx, await ctx.Body<Clients.ClientIn>()))).Action("admin.clients.create");

        api.MapPatch("/admin/clients/{client_id}", async (Ctx ctx, string client_id) =>
        {
            var id = Query.PathGuid(client_id, "client_id");
            return Respond.Ok(await Clients.UpdateAsync(ctx, id, await ctx.Patch<Clients.ClientPatch>()));
        }).Action("admin.clients.update");

        api.MapPatch("/issues/{issue_key}/ticket", async (Ctx ctx) =>
            Respond.Ok(await Tickets.UpdateTicketAsync(ctx, await ctx.Patch<Tickets.TicketPatch>()))).Action("ticket.update");

        api.MapGet("/support/overview", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var (from, to) = Support.DateRange(q);
            return Respond.Ok(await Support.OverviewAsync(ctx.Db, ctx.Settings, ctx.Actor, from, to));
        }).Action("support.overview");

        api.MapGet("/support/sla-report", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var level = q.Enum("level", Tickets.Levels);
            var clientId = q.Str("client_id");
            var projectKey = q.Str("project_key", maxLength: 10);
            var (from, to) = Support.DateRange(q);
            var client = ClientFilter.Parse(clientId);
            return Respond.Ok(await Support.SlaReportAsync(ctx.Db, ctx.Settings, ctx.Actor, level, client, projectKey, from, to));
        }).Action("support.sla_report");

        // Not /reports/time: that is the Reports area's "time by person" report.
        api.MapGet("/support/time-report", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var from = q.RequiredDate("from");
            var to = q.RequiredDate("to");
            var userId = q.Guid("user_id");
            q.Check();
            var client = ClientFilter.FromQuery(q);
            return Respond.Ok(await Support.TimeReportAsync(ctx.Db, ctx.Actor, from, to, userId, client));
        }).Action("support.time_report");
    }
}
