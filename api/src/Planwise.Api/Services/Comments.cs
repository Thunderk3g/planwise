using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Comments with @mentions (architecture.md 4.1, 6.2, A6). Port of app/services/comments.py.
/// Internal notes (<c>is_internal</c>) are comments that requesters never see (docs/ticketing.md).
/// </summary>
public static class Comments
{
    private static string CheckBody(string? value)
    {
        var text = Text.Clean(value ?? "").Trim();
        if (text.Length == 0) throw AppError.Field("body_md", "Write something first.");
        if (Encoding.UTF8.GetByteCount(text) > Issues.MaxText)
            throw AppError.Field("body_md", "The comment is too long (100 KB at most).");
        return text;
    }

    /// <summary>Everyone mentioned must be an active member of the project (architecture.md 4.1).</summary>
    private static async Task<HashSet<Guid>> CheckMentionsAsync(PlanwiseDb db, Guid projectId, string text)
    {
        var mentioned = Markdown.MentionedUserIds(text);
        if (mentioned.Count == 0) return [];
        var members = await (
            from m in db.ProjectMembers
            join u in db.Users on m.UserId equals u.Id
            where m.ProjectId == projectId && mentioned.Contains(m.UserId) && u.IsActive
            select m.UserId).ToListAsync();
        if (!mentioned.IsSubsetOf(members))
            throw AppError.Field("body_md", "You can only mention members of this project.");
        return mentioned;
    }

    public static Dictionary<string, object?> CommentOut(Comment comment, IReadOnlyDictionary<Guid, User> users, IEnumerable<Attachment> files, Actor actor, bool isAdmin)
    {
        var deleted = comment.DeletedAt is not null;
        var names = users.Values.ToDictionary(u => u.Id, u => u.DisplayName);
        return new Dictionary<string, object?>
        {
            ["id"] = comment.Id,
            ["author"] = Common.UserBrief(users.GetValueOrDefault(comment.AuthorId)),
            ["body_md"] = deleted ? null : comment.BodyMd,
            ["body_html"] = deleted ? "" : Markdown.Render(comment.BodyMd, names),
            ["is_internal"] = comment.IsInternal,
            ["created_at"] = comment.CreatedAt,
            ["edited_at"] = comment.EditedAt,
            ["deleted_at"] = comment.DeletedAt,
            ["deleted_by"] = comment.DeletedBy is { } by ? Common.UserBrief(users.GetValueOrDefault(by)) : null,
            ["attachments"] = deleted ? new List<Dictionary<string, object?>>() : files.Select(f => Attachments.AttachmentOut(f)).ToList(),
            ["can_edit"] = !deleted && comment.AuthorId == actor.UserId,
            ["can_delete"] = !deleted && (comment.AuthorId == actor.UserId || isAdmin),
        };
    }

    private static IEnumerable<Guid?> UserIds(Comment c) =>
        new Guid?[] { c.AuthorId, c.DeletedBy }.Concat(Markdown.MentionedUserIds(c.BodyMd ?? "").Select(id => (Guid?)id));

    public static async Task<List<Dictionary<string, object?>>> ListCommentsAsync(Ctx ctx, Issue issue)
    {
        var comments = await ctx.Db.Comments.Where(c => c.IssueId == issue.Id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync();
        var users = await Common.UsersByIdAsync(ctx.Db, comments.SelectMany(UserIds));
        var files = (await ctx.Db.Attachments
                .Where(a => a.IssueId == issue.Id && a.CommentId != null && a.State == "attached")
                .OrderBy(a => a.CreatedAt).ToListAsync())
            .GroupBy(a => a.CommentId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        var writable = ctx.Role is "member" or "admin";
        return comments.Select(c => CommentOut(c, users, files.GetValueOrDefault(c.Id, []), ctx.Actor, ctx.IsProjectAdmin && writable)).ToList();
    }

    private static async Task<Dictionary<string, object?>> SingleAsync(Ctx ctx, Comment comment)
    {
        var users = await Common.UsersByIdAsync(ctx.Db, UserIds(comment));
        var files = await ctx.Db.Attachments.Where(a => a.CommentId == comment.Id && a.State == "attached").ToListAsync();
        return CommentOut(comment, users, files, ctx.Actor, ctx.IsProjectAdmin);
    }

    private static Dictionary<string, object?> Payload(Ctx ctx, Project project, Issue issue, Comment comment) => new()
    {
        ["issue_key"] = Issues.IssueKey(project, issue),
        ["issue_title"] = issue.Title,
        ["actor_name"] = ctx.Actor.DisplayName,
        ["comment_id"] = comment.Id.ToString(),
    };

    private static async Task NotifyAsync(Ctx ctx, Issue issue, Project project, Comment comment, HashSet<Guid> mentioned)
    {
        var payload = Payload(ctx, project, issue, comment);
        // No ticketIssueId here: a ticket's requester is not a member, so this path never
        // reaches them (they hear of public replies through Tickets.OnCommentAddedAsync).
        if (mentioned.Count > 0)
            await Notify.SendAsync(ctx.Db, ctx.Settings, "mentioned", mentioned.Select(id => (Guid?)id), ctx.Actor.UserId, project.Id, issue.Id, payload);
        var commenters = await ctx.Db.Comments.Where(c => c.IssueId == issue.Id && c.DeletedAt == null).Select(c => c.AuthorId).ToListAsync();
        var involved = new HashSet<Guid?>(commenters.Select(c => (Guid?)c)) { issue.AssigneeId, issue.ReporterId };
        involved.ExceptWith(mentioned.Select(m => (Guid?)m));
        await Notify.SendAsync(ctx.Db, ctx.Settings, "commented", involved, ctx.Actor.UserId, project.Id, issue.Id, payload);
    }

    public static async Task<Dictionary<string, object?>> AddCommentAsync(Ctx ctx, string? body, bool isInternal = false)
    {
        var issue = ctx.Res<Issue>();
        var project = ctx.P;
        Issues.RequireLive(issue);
        var text = CheckBody(body);
        var mentioned = await CheckMentionsAsync(ctx.Db, project.Id, text);
        var comment = new Comment { IssueId = issue.Id, AuthorId = ctx.Actor.UserId, BodyMd = text, IsInternal = isInternal };
        ctx.Db.Comments.Add(comment);
        await ctx.Db.SaveChangesAsync();
        await Attachments.ClaimForTextAsync(ctx, issue, comment.Id, text);
        Issues.Event(ctx.Db, issue, ctx.Actor.UserId, "comment_added", @new: new JsonObject { ["comment_id"] = comment.Id.ToString() });
        issue.UpdatedAt = DateTime.UtcNow;
        await NotifyAsync(ctx, issue, project, comment, mentioned);
        await Tickets.OnCommentAddedAsync(ctx, project, issue, comment);
        await ctx.Db.SaveChangesAsync();
        return await SingleAsync(ctx, comment);
    }

    public static async Task<Dictionary<string, object?>> EditCommentAsync(Ctx ctx, string? body)
    {
        var (comment, issue) = ctx.Res<CommentRef>();
        var project = ctx.P;
        Issues.RequireLive(issue);
        if (comment.DeletedAt is not null) throw new AppError("conflict", "This comment was deleted.");
        if (comment.AuthorId != ctx.Actor.UserId) throw ctx.Deny(403, "not_author");
        var text = CheckBody(body);
        var before = Markdown.MentionedUserIds(comment.BodyMd);
        var mentioned = await CheckMentionsAsync(ctx.Db, project.Id, text);
        if (text != comment.BodyMd)
        {
            comment.BodyMd = text;
            comment.EditedAt = DateTime.UtcNow;
            await Attachments.ClaimForTextAsync(ctx, issue, comment.Id, text);
            Issues.Event(ctx.Db, issue, ctx.Actor.UserId, "comment_edited", @new: new JsonObject { ["comment_id"] = comment.Id.ToString() });
            mentioned.ExceptWith(before);
            if (mentioned.Count > 0)
                await Notify.SendAsync(ctx.Db, ctx.Settings, "mentioned", mentioned.Select(id => (Guid?)id), ctx.Actor.UserId, project.Id, issue.Id, Payload(ctx, project, issue, comment));
        }
        await ctx.Db.SaveChangesAsync();
        return await SingleAsync(ctx, comment);
    }

    public static async Task<Dictionary<string, object?>> DeleteCommentAsync(Ctx ctx)
    {
        var (comment, issue) = ctx.Res<CommentRef>();
        Issues.RequireLive(issue);
        if (comment.DeletedAt is not null) return await SingleAsync(ctx, comment);
        if (comment.AuthorId != ctx.Actor.UserId && !ctx.IsProjectAdmin) throw ctx.Deny(403, "not_author");
        comment.BodyMd = "";
        comment.DeletedAt = DateTime.UtcNow;
        comment.DeletedBy = ctx.Actor.UserId;
        await Attachments.DetachCommentAsync(ctx.Db, comment.Id, ctx.Settings, ctx.Actor.UserId);
        Issues.Event(ctx.Db, issue, ctx.Actor.UserId, "comment_deleted", old: new JsonObject { ["comment_id"] = comment.Id.ToString() });
        await ctx.Db.SaveChangesAsync();
        return await SingleAsync(ctx, comment);
    }
}
