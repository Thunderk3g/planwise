using Planwise.Authz;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1/notifications: the bell.</summary>
public static class NotificationsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/notifications");

        group.MapGet("", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var unread = q.Bool("unread_only");
            var before = q.Str("before", maxLength: 100);
            var size = q.Int("limit", Notifications.Page, min: 1, max: 100);
            q.Check();
            return Respond.Ok(await Notifications.ListAsync(ctx.Db, ctx.Actor, unread, before, size));
        }).Action("notifications.list");

        group.MapGet("/unread-count", async (Ctx ctx) =>
            Respond.Ok(new { unread = await Notifications.UnreadCountAsync(ctx.Db, ctx.Actor) })).Action("notifications.list");

        group.MapPost("/read-all", async (Ctx ctx) =>
            Respond.Ok(new { marked = await Notifications.MarkAllReadAsync(ctx.Db, ctx.Actor) })).Action("notifications.mark_read");

        group.MapPost("/{notification_id}/read", async (Ctx ctx, string notification_id) =>
            Respond.Ok(await Notifications.MarkReadAsync(ctx.Db, ctx.Actor, Query.PathGuid(notification_id, "notification_id"))))
            .Action("notifications.mark_read");
    }
}
