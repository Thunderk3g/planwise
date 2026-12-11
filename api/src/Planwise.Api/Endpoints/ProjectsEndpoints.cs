using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1/projects (and members), /api/v1/users, /api/v1/me/preferences. Port of routers/projects.py.</summary>
public static class ProjectsEndpoints
{
    public sealed class ProjectIn
    {
        [MaxLength(10)] public required string Key { get; set; }
        [MaxLength(80)] public required string Name { get; set; }
        [MaxLength(2000)] public string Description { get; set; } = "";
        public Guid? OwnerId { get; set; }
        public Guid? GroupId { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
        public bool IsStrict { get; set; }
        [MaxLength(40)] public string? TemplateKey { get; set; }
    }

    public sealed class GroupIn
    {
        [MaxLength(80)] public required string Name { get; set; }
    }

    public sealed class MemberIn
    {
        [AllowedValues("viewer", "member", "admin", ErrorMessage = "Input should be 'viewer', 'member' or 'admin'")]
        public required string Role { get; set; }
    }

    public sealed class PrefsIn
    {
        [AllowedValues("off", "immediate", "daily", ErrorMessage = "Input should be 'off', 'immediate' or 'daily'")]
        public required string EmailMode { get; set; }
        public bool MentionsImmediately { get; set; } = true;
    }

    /// <summary>A query flag read the way FastAPI reads booleans.</summary>
    internal static bool QueryBool(string? raw, string name, bool fallback = false)
    {
        if (raw is null) return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "t" or "yes" or "y" or "on" => true,
            "0" or "false" or "f" or "no" or "n" or "off" => false,
            _ => throw RequestBody.Invalid(name, "Input should be a valid boolean, unable to interpret input"),
        };
    }

    private static object PrefsOut(NotificationPref? pref) => pref is null
        ? new { email_mode = "immediate", mentions_immediately = true }
        : new { email_mode = pref.EmailMode, mentions_immediately = pref.MentionsImmediately };

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects", async (Ctx ctx, string? include_archived) =>
            Respond.Ok(await Projects.ListProjectsAsync(ctx.Db, ctx.Actor, QueryBool(include_archived, "include_archived"))))
            .Action("projects.list");

        api.MapPost("/projects", async (Ctx ctx) =>
        {
            var body = await ctx.Body<ProjectIn>();
            if (!string.IsNullOrEmpty(body.TemplateKey) && !ProjectTemplates.Templates.ContainsKey(body.TemplateKey))
                throw AppError.Field("template_key", "Choose one of the templates.");
            var project = await Projects.CreateProjectAsync(
                ctx.Db, ctx.Actor.UserId, body.Key, body.Name, body.Description, ctx.Ip,
                ownerId: body.OwnerId, groupId: body.GroupId, startDate: body.StartDate, endDate: body.EndDate,
                isStrict: body.IsStrict, templateKey: body.TemplateKey);
            if (!string.IsNullOrEmpty(body.TemplateKey))
            {
                var start = body.StartDate ?? ctx.Settings.Today();
                await ProjectTemplates.BuildProjectAsync(ctx.Db, project, ctx.Actor.UserId, ProjectTemplates.Templates[body.TemplateKey], start);
            }
            return Respond.Created(await Projects.ProjectDetailAsync(ctx.Db, project, "admin"));
        }).Action("projects.create");

        api.MapGet("/project-templates", (Ctx ctx) => Respond.Ok(ProjectTemplates.Gallery()))
            .Action("project_templates.list");

        api.MapGet("/project-groups", async (Ctx ctx) => Respond.Ok(await Projects.ListGroupsAsync(ctx.Db, ctx.Actor)))
            .Action("project_groups.list");

        api.MapPost("/project-groups", async (Ctx ctx) =>
        {
            var body = await ctx.Body<GroupIn>();
            return Respond.Created(await Projects.CreateGroupAsync(ctx.Db, body.Name));
        }).Action("project_groups.create");

        api.MapGet("/projects/{key}", async (Ctx ctx) => Respond.Ok(await Projects.ProjectDetailAsync(ctx.Db, ctx.P, ctx.Role)))
            .Action("project.read");

        api.MapPatch("/projects/{key}", async (Ctx ctx) =>
            Respond.Ok(await Projects.UpdateProjectAsync(ctx, await ctx.Patch<ProjectPatchIn>())))
            .Action("project.update");

        api.MapPost("/projects/{key}/archive", async (Ctx ctx) => Respond.Ok(await Projects.SetArchivedAsync(ctx, true)))
            .Action("project.archive");

        api.MapPost("/projects/{key}/unarchive", async (Ctx ctx) => Respond.Ok(await Projects.SetArchivedAsync(ctx, false)))
            .Action("project.unarchive");

        api.MapGet("/projects/{key}/members", async (Ctx ctx) => Respond.Ok(await Projects.ListMembersAsync(ctx.Db, ctx.P.Id)))
            .Action("members.list");

        api.MapPut("/projects/{key}/members/{user_id}", async (Ctx ctx, string user_id) =>
        {
            var userId = Query.PathGuid(user_id, "user_id");
            var body = await ctx.Body<MemberIn>();
            return Respond.Ok(await Projects.SetMemberAsync(ctx, userId, body.Role));
        }).Action("members.update");

        api.MapDelete("/projects/{key}/members/{user_id}", async (Ctx ctx, string user_id) =>
        {
            await Projects.RemoveMemberAsync(ctx, Query.PathGuid(user_id, "user_id"));
            return Respond.NoContent();
        }).Action("members.remove");

        // Active people by name. X-Total-Count says how many match, whatever the page.
        api.MapGet("/users", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var search = q.Str("q");
            var limit = q.Int("limit", 50, min: 1, max: 200);
            var offset = q.Offset();
            q.Check();
            var (people, total) = await Projects.DirectoryAsync(ctx.Db, search, limit, offset);
            ctx.Http.Response.Headers["X-Total-Count"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Respond.Ok(people);
        }).Action("users.list");

        api.MapGet("/me/preferences", async (Ctx ctx) =>
            Respond.Ok(PrefsOut(await ctx.Db.NotificationPrefs.FirstOrDefaultAsync(p => p.UserId == ctx.Actor.UserId))))
            .Action("prefs.read");

        api.MapPut("/me/preferences", async (Ctx ctx) =>
        {
            var body = await ctx.Body<PrefsIn>();
            var pref = await ctx.Db.NotificationPrefs.FirstOrDefaultAsync(p => p.UserId == ctx.Actor.UserId);
            if (pref is null)
            {
                pref = new NotificationPref { UserId = ctx.Actor.UserId };
                ctx.Db.NotificationPrefs.Add(pref);
            }
            pref.EmailMode = body.EmailMode;
            pref.MentionsImmediately = body.MentionsImmediately;
            await ctx.Db.SaveChangesAsync();
            return Respond.Ok(PrefsOut(pref));
        }).Action("prefs.update");
    }
}
