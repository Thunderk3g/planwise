using Planwise.Authz;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1: shared events and reminders on the project calendar (routers/calendar.py, F-03).</summary>
public static class CalendarEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/calendar/events", async (Ctx ctx) =>
        {
            var q = new Query(ctx.Http);
            var start = q.Date("from") ?? throw Query.Invalid("from", "Field required");
            var end = q.Date("to") ?? throw Query.Invalid("to", "Field required");
            var project = q.Str("project", maxLength: 10);
            return Respond.Ok(await CalendarEvents.ListEventsAsync(ctx.Db, ctx.Actor, start, end, project));
        }).Action("mywork.read");

        api.MapPost("/projects/{key}/events", async (Ctx ctx) =>
            Respond.Created(await CalendarEvents.CreateEventAsync(ctx, await ctx.Body<EventIn>())))
            .Action("events.create");

        api.MapPatch("/projects/{key}/events/{event_id}", async (Ctx ctx) =>
            Respond.Ok(await CalendarEvents.UpdateEventAsync(ctx, await ctx.Patch<EventPatch>())))
            .Action("events.update");

        api.MapDelete("/projects/{key}/events/{event_id}", async (Ctx ctx) =>
        {
            await CalendarEvents.DeleteEventAsync(ctx);
            return Respond.NoContent();
        }).Action("events.delete");
    }
}
