using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Http;
using Planwise.Jobs;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1/admin: global-Admin screens (people, invites, status page, audit trail).</summary>
public static class AdminEndpoints
{
    public sealed class InviteIn
    {
        [MaxLength(254)] public required string Email { get; set; }
        public bool MakeAdmin { get; set; }
        [MaxLength(10)] public string? ProjectKey { get; set; }
        [RegularExpression("^(viewer|member|admin)$")] public string? ProjectRole { get; set; }
        [RegularExpression("^(staff|requester)$")] public string AccountType { get; set; } = "staff";
        public Guid? ClientId { get; set; }
    }

    public static void Map(RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin");

        admin.MapGet("/users", async (Ctx ctx, RateLimiter limiter) =>
            Respond.Ok(await Admin.ListUsersAsync(ctx.Db, limiter))).Action("admin.users.list");

        admin.MapPatch("/users/{user_id}", async (Ctx ctx, string user_id) =>
        {
            var id = ParseId(user_id);
            var patch = await ctx.Patch<Admin.UserPatch>();
            return Respond.Ok(await Admin.UpdateUserAsync(ctx.Db, ctx.Actor, id, patch, ctx.Ip));
        }).Action("admin.users.update");

        admin.MapPost("/users/{user_id}/reset-link", async (Ctx ctx, string user_id) =>
        {
            var id = ParseId(user_id);
            var user = await ctx.Db.Users.FindAsync(id);
            if (user is null || !user.IsActive)
                throw new AppError("not_found", "We can't find an active person with that ID.");
            var link = await Auth.CreateResetAsync(ctx.Db, ctx.Settings, user, ctx.Actor.UserId);
            Common.Audit(ctx.Db, ctx.Actor.UserId, "password_reset.link_created", "user", user.Id, ctx.Ip);
            return Respond.Ok(new { link, expires_in_hours = 24 });
        }).Action("admin.users.reset_link");

        admin.MapPost("/users/{user_id}/clear-lock", async (Ctx ctx, string user_id, RateLimiter limiter) =>
        {
            var id = ParseId(user_id);
            var user = await ctx.Db.Users.FindAsync(id) ?? throw new AppError("not_found", "We can't find that person.");
            await limiter.ClearLockAsync(user.Email);
            Common.Audit(ctx.Db, ctx.Actor.UserId, "user.sign_in_lock_cleared", "user", user.Id, ctx.Ip);
            return Respond.NoContent();
        }).Action("admin.users.clear_lock");

        admin.MapGet("/invites", async (Ctx ctx, RateLimiter limiter) =>
            Respond.Ok((await Admin.ListUsersAsync(ctx.Db, limiter))["invites"])).Action("admin.invites.list");

        admin.MapPost("/invites", async (Ctx ctx) =>
        {
            var body = await ctx.Body<InviteIn>();
            var settings = ctx.Settings;
            var (invite, link, project) = await Auth.CreateInviteAsync(
                ctx.Db, settings, ctx.Actor.UserId, body.Email,
                makeAdmin: body.MakeAdmin, projectKey: body.ProjectKey, projectRole: body.ProjectRole,
                ip: ctx.Ip, accountType: body.AccountType, clientId: body.ClientId);
            if (settings.SmtpConfigured)
            {
                var where = project is not null ? $" to the {project.Name} project" : "";
                var what = invite.AccountType == "requester"
                    ? "the Planwise help portal, where you can raise and follow requests"
                    : "Planwise, the team's work tracker";
                var to = invite.Email;
                var text = $"{ctx.Actor.DisplayName} invited you to {what}{where}.\n\n" +
                           $"Open this link within 72 hours to choose your password:\n\n{link}";
                AfterCommit.Add(ctx.Http, sp => MailTransport.SendOneAsync(
                    settings, sp.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.mail"),
                    to, "You're invited to Planwise", text));
            }
            return Respond.Created(new
            {
                invite = Auth.InviteOut(invite, project, invite.ClientId is { } cid ? await ctx.Db.Clients.FindAsync(cid) : null),
                link,
                emailed = settings.SmtpConfigured,
            });
        }).Action("admin.invites.create");

        admin.MapDelete("/invites/{invite_id}", async (Ctx ctx, string invite_id) =>
        {
            await Auth.RevokeInviteAsync(ctx.Db, ctx.Actor.UserId, ParseId(invite_id), ctx.Ip);
            return Respond.NoContent();
        }).Action("admin.invites.revoke");

        admin.MapGet("/status", async (Ctx ctx) =>
        {
            var checks = await Admin.StatusChecksAsync(ctx.Db, ctx.Settings);
            var worst = "ok";
            foreach (var check in checks)
            {
                var level = (string)check["level"]!;
                if (level == "critical" || (level == "warn" && worst == "ok")) worst = level;
            }
            return Respond.Ok(new { level = worst, checks, version = ctx.Settings.Version });
        }).Action("admin.status.read");

        admin.MapPost("/status/test-email", async (Ctx ctx) =>
        {
            var settings = ctx.Settings;
            if (!settings.SmtpConfigured) throw new AppError("smtp_not_configured");
            var message = Mail.BuildMessage(settings, ctx.Actor.Email, "Planwise test email",
                "This is a test email from Planwise. If you can read it, email works.");
            try
            {
                await using var sender = await MailTransport.Connect(settings, ctx.Http.RequestAborted);
                await sender.SendAsync(message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var error = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
                return Respond.Ok(new { sent = false, error });
            }
            return Respond.Ok(new { sent = true, to = ctx.Actor.Email });
        }).Action("admin.status.test_email");

        admin.MapGet("/audit", async (Ctx ctx) => Respond.Ok(await Admin.AuditLogAsync(ctx.Db))).Action("admin.audit");

        // --- the activity log (F-02) --------------------------------------------------------------
        admin.MapGet("/activity", async (Ctx ctx) =>
        {
            var (filters, _) = await ActivityFiltersAsync(ctx);
            return Respond.Ok((await Activity.ActivityAsync(ctx.Db, filters, ctx.Settings)).Out);
        }).Action("admin.audit");

        admin.MapGet("/activity.{fmt}", async (Ctx ctx, string fmt) =>
        {
            if (fmt is not ("csv" or "xlsx")) throw RequestBody.Invalid("fmt", "Input should be 'csv' or 'xlsx'");
            var (filters, q) = await ActivityFiltersAsync(ctx);
            var log = await Activity.ActivityAsync(ctx.Db, filters, ctx.Settings, Activity.ExportLimit);
            Common.Audit(ctx.Db, ctx.Actor.UserId, $"activity.{fmt}",
                filters.ProjectId is null ? null : "project", filters.ProjectId, ctx.Ip,
                new Dictionary<string, object?>
                {
                    ["user"] = filters.UserId?.ToString(),
                    ["start"] = q.Str("start"),
                    ["end"] = q.Str("end"),
                    ["rows"] = log.Entries.Count,
                });
            var name = $"planwise-activity-{DateTime.UtcNow:yyyyMMdd}.{fmt}";
            ctx.Http.Response.Headers.ContentDisposition = $"attachment; filename=\"{name}\"";
            return fmt == "csv"
                ? Results.Bytes(System.Text.Encoding.UTF8.GetBytes(Activity.ToCsv(log)), "text/csv; charset=utf-8")
                : Results.Bytes(Activity.ToXlsx(log), Xlsx.ContentType);
        }).Action("admin.audit");
    }

    private static async Task<(Activity.Filters Filters, Query Query)> ActivityFiltersAsync(Ctx ctx)
    {
        var q = new Query(ctx.Http);
        var user = q.Guid("user");
        var project = q.Str("project", maxLength: 10);
        var start = q.Date("start");
        var end = q.Date("end");
        Guid? projectId = null;
        if (!string.IsNullOrEmpty(project))
        {
            var key = project.ToUpperInvariant();
            var found = await ctx.Db.Projects.FirstOrDefaultAsync(p => p.Key == key)
                ?? throw new AppError("not_found", "There is no project with that key.");
            projectId = found.Id;
        }
        if (start is not null && end is not null && start > end)
            throw AppError.Field("start", "The start date is after the end date.");
        return (new Activity.Filters(user, projectId, start, end), q);
    }

    /// <summary>A path UUID; FastAPI answered 422 for a malformed one.</summary>
    internal static Guid ParseId(string value) =>
        Guid.TryParse(value, out var id) ? id : throw RequestBody.Invalid("path", "Input should be a valid UUID");
}
