using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>The help portal, requester side (docs/ticketing.md). Open to every signed-in person.</summary>
public static class PortalEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/portal/desks", async (Ctx ctx) => Respond.Ok(await Tickets.DesksAsync(ctx.Db))).Action("portal.desks.list");

        api.MapPost("/portal/desks/{key}/uploads", async (Ctx ctx) =>
            Respond.Created(await Attachments.UploadAsync(ctx, ctx.P.Id, portal: true))).Action("portal.uploads.create");

        // 201 with the new ticket; 200 with the earlier ticket when this request_id already
        // created one (the form was sent again after its first answer was lost).
        api.MapPost("/portal/desks/{key}/tickets", async (Ctx ctx) =>
        {
            var (ticket, issue, created) = await Tickets.CreateTicketAsync(ctx, await ctx.Body<Tickets.TicketIn>());
            var output = await Tickets.PortalTicketOutAsync(ctx.Db, ctx.P, ticket, issue);
            return created ? Respond.Created(output) : Respond.Ok(output);
        }).Action("portal.tickets.create");

        // The person's tickets. X-Total-Count says how many there are, whatever the page.
        api.MapGet("/portal/tickets", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var state = q.Enum("state", "open", "closed", "all") ?? "open";
            var limit = q.Int("limit", Tickets.MyTicketsMax, min: 1, max: Tickets.MyTicketsMax);
            var offset = q.Offset();
            q.Check();
            var (tickets, total) = await Tickets.MyTicketsAsync(ctx.Db, ctx.Actor.UserId, state, limit, offset);
            ctx.Http.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Respond.Ok(tickets);
        }).Action("portal.tickets.list");

        api.MapGet("/portal/tickets/{issue_key}", async (Ctx ctx) =>
        {
            var (ticket, issue) = ctx.Res<TicketRef>();
            return Respond.Ok(await Tickets.PortalTicketOutAsync(ctx.Db, ctx.P, ticket, issue));
        }).Action("portal.ticket.read");

        api.MapPost("/portal/tickets/{issue_key}/comments", async (Ctx ctx) =>
            Respond.Created(await Tickets.AddPortalCommentAsync(ctx, await ctx.Body<Tickets.PortalCommentIn>()))).Action("portal.ticket.comment");

        api.MapPost("/portal/tickets/{issue_key}/resolve", async (Ctx ctx) =>
            Respond.Ok(await Tickets.ResolveAsync(ctx))).Action("portal.ticket.resolve");

        api.MapPut("/portal/tickets/{issue_key}/rating", async (Ctx ctx) =>
            Respond.Ok(await Tickets.RateAsync(ctx, await ctx.Body<Tickets.RatingIn>()))).Action("portal.ticket.rate");

        api.MapGet("/portal/attachments/{attachment_id}/content", (Ctx ctx) =>
        {
            var attachment = ctx.Res<Attachment>();
            return Attachments.ContentResult(ctx.Http, ctx.Settings, attachment);
        }).Action("portal.attachment.read");
    }
}
