using System.ComponentModel.DataAnnotations;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;

namespace Planwise.Endpoints;

/// <summary>/api/v1: the board, card moves, comments, uploads and attachments (routers/collab.py).</summary>
public static class CollabEndpoints
{
    public sealed class MoveIn
    {
        public required Guid StatusId { get; set; }
        public Guid? AfterId { get; set; }
        public Guid? BeforeId { get; set; }
    }

    public sealed class CommentIn
    {
        [MaxLength(200_000)] public required string BodyMd { get; set; }
        /// <summary>An internal note: never shown to a ticket's requester.</summary>
        public bool IsInternal { get; set; }
    }

    public sealed class CommentEditIn
    {
        [MaxLength(200_000)] public required string BodyMd { get; set; }
    }

    public sealed class AttachIn
    {
        [MinLength(1), MaxLength(20)] public required List<Guid> AttachmentIds { get; set; }
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/projects/{key}/board", async (Ctx ctx) =>
        {
            var q = Query.Collect(ctx.Http);
            var columnLimit = q.Int("column_limit", Board.ColumnLimit, min: 1, max: 1000);
            q.Check();
            var sprint = q.Str("sprint", "active");
            var (etag, body) = await Board.BoardAsync(ctx, columnLimit, sprint == "all", ctx.Http.Request.Headers.IfNoneMatch.ToString());
            ctx.Http.Response.Headers.ETag = etag;
            return body is null ? Results.StatusCode(304) : Respond.OkWithOffsets(body);
        }).Action("board.read");

        api.MapPost("/issues/{issue_key}/move", async (Ctx ctx) =>
        {
            var body = await ctx.Body<MoveIn>();
            var issue = await Board.MoveAsync(ctx, body.StatusId, body.AfterId, body.BeforeId);
            return Respond.Ok(await Issues.IssueDetailAsync(ctx.Db, issue));
        }).Action("issue.move");

        api.MapGet("/issues/{issue_key}/comments", async (Ctx ctx) =>
            Respond.Ok(await Comments.ListCommentsAsync(ctx, ctx.Res<Issue>()))).Action("comments.list");

        api.MapPost("/issues/{issue_key}/comments", async (Ctx ctx) =>
        {
            var body = await ctx.Body<CommentIn>();
            return Respond.Created(await Comments.AddCommentAsync(ctx, body.BodyMd, body.IsInternal));
        }).Action("comments.create");

        api.MapPatch("/comments/{comment_id}", async (Ctx ctx) =>
        {
            var body = await ctx.Body<CommentEditIn>();
            return Respond.Ok(await Comments.EditCommentAsync(ctx, body.BodyMd));
        }).Action("comment.update");

        api.MapDelete("/comments/{comment_id}", async (Ctx ctx) =>
            Respond.Ok(await Comments.DeleteCommentAsync(ctx))).Action("comment.delete");

        // Raw body (not multipart). The file name travels URL-encoded in X-Filename.
        api.MapPost("/projects/{key}/uploads", async (Ctx ctx) =>
            Respond.Created(await Attachments.UploadAsync(ctx, ctx.P.Id))).Action("uploads.create");

        api.MapGet("/issues/{issue_key}/attachments", async (Ctx ctx) =>
            Respond.Ok(await Attachments.ListForIssueAsync(ctx.Db, ctx.Res<Issue>()))).Action("issue.attachments.list");

        api.MapPost("/issues/{issue_key}/attachments", async (Ctx ctx) =>
        {
            var body = await ctx.Body<AttachIn>();
            var issue = ctx.Res<Issue>();
            Issues.RequireLive(issue);
            var wanted = body.AttachmentIds.ToHashSet();
            var claimed = await Attachments.ClaimAsync(ctx, issue, null, wanted);
            if (claimed.Count != wanted.Count)
                throw new AppError("validation_failed", "Some files couldn't be attached. Upload them again.",
                    new Dictionary<string, object?> { ["fields"] = new[] { new { field = "attachment_ids", problem = "Upload the files again." } } });
            return Respond.Ok(await Attachments.ListForIssueAsync(ctx.Db, issue));
        }).Action("issue.attachments.add");

        api.MapGet("/attachments/{attachment_id}/content", (Ctx ctx) =>
            Attachments.ContentResult(ctx.Http, ctx.Settings, Attachments.Readable(ctx))).Action("attachment.read");

        api.MapDelete("/attachments/{attachment_id}", async (Ctx ctx) =>
        {
            await Attachments.RemoveAsync(ctx);
            return Respond.NoContent();
        }).Action("attachment.delete");
    }
}
