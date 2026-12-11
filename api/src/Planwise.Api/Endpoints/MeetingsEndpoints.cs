using System.Globalization;
using System.Numerics;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>
/// /api/v1: the optional Meetings and AI feature (docs/meetings.md).
/// Every project route here needs the "ai" capability: a global admin, or a person an admin
/// has named on the People screen.
/// </summary>
public static class MeetingsEndpoints
{
    private static Guid PathId(string name, string raw) =>
        Text.ParseGuid(raw) ?? throw RequestBody.Invalid(name, "Input should be a valid UUID");

    private static string ServiceKind(string raw) =>
        raw is "speech" or "ai" ? raw : throw RequestBody.Invalid("kind", "Input should be 'speech' or 'ai'");

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects/{key}/meetings", async (Ctx ctx) =>
            Respond.Ok(await Meetings.ListAsync(ctx))).Action("meetings.list");

        api.MapPost("/projects/{key}/meetings", async (Ctx ctx) =>
        {
            var body = await ctx.Body<Meetings.MeetingIn>();
            return Respond.Created(await Meetings.CreateAsync(ctx, body));
        }).Action("meetings.create");

        // view=status is for polling while a meeting is worked on: the list's fields only.
        api.MapGet("/projects/{key}/meetings/{meeting_id}", async (Ctx ctx) =>
        {
            var view = new Query(ctx.Http).Enum("view", "full", "status") ?? "full";
            return Respond.Ok(view == "status" ? await Meetings.StatusAsync(ctx) : await Meetings.DetailAsync(ctx));
        }).Action("meeting.read");

        // Raw body: one numbered part of the recording, under 1 MB.
        api.MapPost("/projects/{key}/meetings/{meeting_id}/parts/{seq}", async (Ctx ctx, string seq) =>
        {
            if (!BigInteger.TryParse(seq, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var given))
                throw RequestBody.Invalid("seq", "Input should be a valid integer, unable to parse string as an integer");
            // A number of any size is a number: one past the range can only be a part that is not next.
            var number = (int)BigInteger.Clamp(given, -1, int.MaxValue);
            using var data = new MemoryStream();
            await ctx.Http.Request.Body.CopyToAsync(data);
            return Respond.Ok(await Meetings.AddPartAsync(ctx, number, data.ToArray()));
        }).Action("meeting.upload");

        api.MapPost("/projects/{key}/meetings/{meeting_id}/finish", async (Ctx ctx) =>
            Respond.Ok(await Meetings.FinishAsync(ctx))).Action("meeting.finish");

        api.MapPost("/projects/{key}/meetings/{meeting_id}/retry", async (Ctx ctx) =>
            Respond.Ok(await Meetings.RetryAsync(ctx))).Action("meeting.retry");

        api.MapDelete("/projects/{key}/meetings/{meeting_id}", async (Ctx ctx) =>
        {
            await Meetings.RemoveAsync(ctx);
            return Respond.NoContent();
        }).Action("meeting.delete");

        api.MapGet("/projects/{key}/meetings/{meeting_id}/audio", (Ctx ctx) =>
        {
            var path = Meetings.AudioFile(ctx);
            var headers = ctx.Http.Response.Headers;
            headers.CacheControl = "private, no-store";
            headers.XContentTypeOptions = "nosniff";
            return Results.File(path, "audio/webm", enableRangeProcessing: true);
        }).Action("meeting.audio");

        api.MapPatch("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}", async (Ctx ctx, string proposal_id) =>
        {
            var id = PathId("proposal_id", proposal_id);
            var patch = await ctx.Patch<Meetings.ProposalPatch>();
            return Respond.Ok(await Meetings.UpdateProposalAsync(ctx, id, patch));
        }).Action("meeting.proposal_update");

        api.MapPost("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/accept", async (Ctx ctx, string proposal_id) =>
            Respond.Ok(await Meetings.AcceptProposalAsync(ctx, PathId("proposal_id", proposal_id)))).Action("meeting.proposal_accept");

        api.MapPost("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/drop", async (Ctx ctx, string proposal_id) =>
            Respond.Ok(await Meetings.DropProposalAsync(ctx, PathId("proposal_id", proposal_id)))).Action("meeting.proposal_drop");

        api.MapPost("/projects/{key}/meetings/{meeting_id}/proposals/{proposal_id}/restore", async (Ctx ctx, string proposal_id) =>
            Respond.Ok(await Meetings.DropProposalAsync(ctx, PathId("proposal_id", proposal_id), dropped: false))).Action("meeting.proposal_restore");

        // AI drafts wait for an outside service, so they hold no database transaction.
        api.MapPost("/issues/{issue_key}/ai/description", async (Ctx ctx) =>
        {
            Issues.RequireLive(ctx.Res<Issue>());
            return Respond.Ok(await Assist.DraftDescriptionAsync(ctx));
        }).Action("issue.ai_description").NoTransaction();

        api.MapPost("/issues/{issue_key}/ai/subtasks", async (Ctx ctx) =>
        {
            Issues.RequireLive(ctx.Res<Issue>());
            return Respond.Ok(await Assist.SuggestSubtasksAsync(ctx));
        }).Action("issue.ai_subtasks").NoTransaction();

        var admin = api.MapGroup("/admin/integrations");

        admin.MapGet("", async (Ctx ctx) =>
            Respond.Ok(await Integrations.OverviewAsync(ctx.Db, ctx.Settings))).Action("admin.integrations.read");

        admin.MapPut("/limits", async (Ctx ctx) =>
        {
            var body = await ctx.Body<Integrations.LimitsIn>();
            await Integrations.SaveLimitsAsync(ctx.Db, ctx.Actor, body, ctx.Ip);
            return Respond.Ok(await Integrations.OverviewAsync(ctx.Db, ctx.Settings));
        }).Action("admin.integrations.limits");

        admin.MapPut("/{kind}", async (Ctx ctx, string kind) =>
        {
            var service = ServiceKind(kind);
            var body = await ctx.Body<Integrations.ServiceIn>();
            await Integrations.SaveServiceAsync(ctx.Db, ctx.Settings, ctx.Actor, service, body, ctx.Ip);
            return Respond.Ok(await Integrations.OverviewAsync(ctx.Db, ctx.Settings));
        }).Action("admin.integrations.update");

        admin.MapDelete("/{kind}", async (Ctx ctx, string kind) =>
        {
            await Integrations.RemoveServiceAsync(ctx.Db, ctx.Actor, ServiceKind(kind), ctx.Ip);
            return Respond.Ok(await Integrations.OverviewAsync(ctx.Db, ctx.Settings));
        }).Action("admin.integrations.remove");

        // One real call to the outside service: no database transaction is held meanwhile.
        admin.MapPost("/{kind}/test", async (Ctx ctx, string kind) =>
            Respond.Ok(await Integrations.CheckServiceAsync(ctx.Db, ctx.Settings, ctx.Actor, ServiceKind(kind))))
            .Action("admin.integrations.test").NoTransaction();
    }
}
