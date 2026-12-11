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

        group.MapGet("", async (Ctx ctx, string? unread_only, string? before, string? limit) =>
        {
            var unread = Query.Bool(unread_only, "unread_only");
            if (before is { Length: > 100 }) throw RequestBody.Invalid("before", "String should have at most 100 characters");
            var size = Query.Int(limit, "limit", Notifications.Page, 1, 100);
            return Respond.Ok(await Notifications.ListAsync(ctx.Db, ctx.Actor, unread, before, size));
        }).Action("notifications.list");

        group.MapGet("/unread-count", async (Ctx ctx) =>
            Respond.Ok(new { unread = await Notifications.UnreadCountAsync(ctx.Db, ctx.Actor) })).Action("notifications.list");

        group.MapPost("/read-all", async (Ctx ctx) =>
            Respond.Ok(new { marked = await Notifications.MarkAllReadAsync(ctx.Db, ctx.Actor) })).Action("notifications.mark_read");

        group.MapPost("/{notification_id}/read", async (Ctx ctx, string notification_id) =>
            Respond.Ok(await Notifications.MarkReadAsync(ctx.Db, ctx.Actor, AdminEndpoints.ParseId(notification_id))))
            .Action("notifications.mark_read");
    }

    /// <summary>Query-string parsing with FastAPI's 422 answers.</summary>
    internal static class Query
    {
        public static bool Bool(string? value, string name)
        {
            if (value is null) return false;
            return value.Trim().ToLowerInvariant() switch
            {
                "1" or "true" or "yes" or "on" or "t" or "y" => true,
                "0" or "false" or "no" or "off" or "f" or "n" => false,
                _ => throw RequestBody.Invalid(name, "Input should be a valid boolean"),
            };
        }

        public static int Int(string? value, string name, int fallback, int min, int max)
        {
            if (value is null) return fallback;
            if (!int.TryParse(value, out var parsed)) throw RequestBody.Invalid(name, "Input should be a valid integer");
            if (parsed < min) throw RequestBody.Invalid(name, $"Input should be greater than or equal to {min}");
            if (parsed > max) throw RequestBody.Invalid(name, $"Input should be less than or equal to {max}");
            return parsed;
        }
    }
}
