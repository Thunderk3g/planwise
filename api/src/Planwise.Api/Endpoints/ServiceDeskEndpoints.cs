using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>The service desk, agent side (docs/ticketing.md): settings, request types, the queue.</summary>
public static class ServiceDeskEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects/{key}/service-desk", async (Ctx ctx) =>
            Respond.Ok(await Tickets.ServiceDeskOutAsync(ctx.Db, ctx.P))).Action("service_desk.read");

        api.MapPatch("/projects/{key}/service-desk", async (Ctx ctx) =>
            Respond.Ok(await Tickets.UpdateServiceDeskAsync(ctx, await ctx.Patch<Tickets.ServiceDeskPatch>()))).Action("service_desk.update");

        api.MapPost("/projects/{key}/request-types", async (Ctx ctx) =>
            Respond.Created(await Tickets.CreateRequestTypeAsync(ctx, await ctx.Body<Tickets.RequestTypeIn>()))).Action("request_types.create");

        api.MapPatch("/projects/{key}/request-types/{request_type_id}", async (Ctx ctx) =>
            Respond.Ok(await Tickets.UpdateRequestTypeAsync(ctx, await ctx.Patch<Tickets.RequestTypeIn>()))).Action("request_types.update");

        api.MapDelete("/projects/{key}/request-types/{request_type_id}", async (Ctx ctx) =>
        {
            await Tickets.DeactivateRequestTypeAsync(ctx);
            return Respond.NoContent();
        }).Action("request_types.delete");

        api.MapGet("/projects/{key}/queue", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var view = q.Enum("view", Tickets.QueueViews) ?? "open";
            var requestType = q.Guid("request_type_id");
            var cursor = q.Str("cursor", maxLength: 200);
            var limit = q.Int("limit", 50, min: 1, max: 200);
            var clientId = q.Str("client_id", maxLength: 100);
            var level = q.Enum("level", Tickets.Levels);
            q.Check();
            return Respond.Ok(await Tickets.QueueAsync(ctx, view, requestType, cursor, limit, ClientFilter.Parse(clientId), level));
        }).Action("queue.read");
    }
}
