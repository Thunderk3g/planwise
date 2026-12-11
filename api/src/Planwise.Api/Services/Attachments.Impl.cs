using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Upload: the raw body is streamed to a temporary file on the attachments volume and stops at
/// 25 MB; the type is detected from the bytes; a staged row is inserted, and only then is the
/// file moved into place. A staged file is visible only to its uploader. Saving an issue or
/// comment claims every attachment:&lt;uuid&gt; it references; the "Attach" button claims directly.
/// A daily sweep deletes files that were never claimed.
/// </summary>
public static partial class Attachments
{
    public const long MaxFileBytes = 25 * 1024 * 1024;
    public static readonly TimeSpan StagedTtl = TimeSpan.FromHours(24);
    private const int Chunk = 64 * 1024;

    public static void CheckDisk(Settings settings, ILogger? log = null)
    {
        var root = StorageRoot(settings);
        Directory.CreateDirectory(root);
        var drive = new DriveInfo(root);
        var needed = Math.Max(settings.DiskMinFreeBytes, (long)(drive.TotalSize * settings.DiskMinFreeRatio));
        if (drive.AvailableFreeSpace < needed)
        {
            log?.LogWarning("upload refused: low disk {Free} {Needed}", drive.AvailableFreeSpace, needed);
            throw new AppError("disk_full");
        }
    }

    public static async Task CheckDailyCapAsync(PlanwiseDb db, Settings settings, Guid userId)
    {
        var localMidnight = Common.LocalMidnightUtc(settings);
        var used = await db.Attachments.Where(a => a.UploadedBy == userId && a.CreatedAt >= localMidnight).SumAsync(a => (long?)a.SizeBytes) ?? 0;
        if (used >= settings.UploadDailyCapBytes) throw new AppError("upload_cap");
    }

    /// <summary>Stream the request body to a temporary file; stop at 25 MB.</summary>
    public static async Task<(string Path, long Size, string Sha256)> ReceiveToTempAsync(Settings settings, Stream body, CancellationToken ct = default)
    {
        var tmpDir = Path.Combine(StorageRoot(settings), "tmp");
        Directory.CreateDirectory(tmpDir);
        var path = Path.Combine(tmpDir, $"{Guid.NewGuid():N}.part");
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        try
        {
            await using var handle = File.Create(path);
            var buffer = new byte[Chunk];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                size += read;
                if (size > MaxFileBytes) throw new AppError("payload_too_large", "Files can be up to 25 MB.");
                digest.AppendData(buffer, 0, read);
                await handle.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        if (size == 0)
        {
            File.Delete(path);
            throw new AppError("unsupported_file_type", "That file is empty.");
        }
        return (path, size, Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    public static partial Dictionary<string, object?> AttachmentOut(Attachment attachment, object? uploader) =>
        AttachmentOut(attachment, uploader, portal: false);

    public static Dictionary<string, object?> AttachmentOut(Attachment attachment, object? uploader, bool portal)
    {
        var isImage = attachment.MimeType.StartsWith("image/", StringComparison.Ordinal);
        var token = $"attachment:{attachment.Id}";
        return new Dictionary<string, object?>
        {
            ["id"] = attachment.Id,
            ["filename"] = attachment.Filename,
            ["mime_type"] = attachment.MimeType.Split(';')[0],
            ["size_bytes"] = attachment.SizeBytes,
            ["is_image"] = isImage,
            ["state"] = attachment.State,
            ["issue_id"] = attachment.IssueId,
            ["comment_id"] = attachment.CommentId,
            ["url"] = $"{(portal ? Markdown.PortalAttachmentPath : Markdown.AttachmentPath)}{attachment.Id}/content",
            ["markdown"] = isImage ? $"![{attachment.Filename}]({token})" : $"[{attachment.Filename}]({token})",
            ["uploaded_by"] = uploader is User u ? Common.UserBrief(u) : uploader,
            ["created_at"] = attachment.CreatedAt,
            ["deleted_at"] = attachment.DeletedAt,
        };
    }

    /// <summary>
    /// The whole upload route: disk and daily-cap checks, streaming, type detection, staged row,
    /// file moved into place. <paramref name="projectId"/> is the project (or service desk).
    /// </summary>
    public static async Task<Dictionary<string, object?>> UploadAsync(Ctx ctx, Guid projectId, bool portal = false)
    {
        var settings = ctx.Settings;
        var log = ctx.Services.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.attachments");
        CheckDisk(settings, log);
        await CheckDailyCapAsync(ctx.Db, settings, ctx.Actor.UserId);
        // Give the database connection back while the file arrives. A slow upload would hold
        // one of the few pooled connections, and Postgres ends a transaction left idle for 60 s.
        await ctx.Db.ReleaseAsync();
        var (temp, size, sha) = await ReceiveToTempAsync(settings, ctx.Http.Request.Body, ctx.Http.RequestAborted);
        await ctx.Db.EnsureTransactionAsync();
        var rawName = ctx.Http.Request.Headers["X-Filename"].ToString();
        return await StoreUploadAsync(ctx, projectId, temp, size, sha, string.IsNullOrEmpty(rawName) ? "file" : rawName, portal, log);
    }

    /// <summary>Detect the type, insert the staged row, then move the file into place.</summary>
    public static async Task<Dictionary<string, object?>> StoreUploadAsync(Ctx ctx, Guid projectId, string temp, long size, string sha256, string rawName, bool portal = false, ILogger? log = null)
    {
        var filename = Uri.UnescapeDataString(string.IsNullOrEmpty(rawName) ? "file" : rawName);
        if (filename.Length > 255) filename = filename[..255];
        FileTypes.FileType kind;
        try
        {
            kind = FileTypes.Detect(temp, filename);
        }
        catch (FileTypes.UnsupportedFileException ex)
        {
            File.Delete(temp);
            log?.LogInformation("upload refused {Detected} {UserId}", ex.Message, ctx.Actor.UserId);
            throw new AppError("unsupported_file_type");
        }
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var storageKey = $"{now:yyyy}/{now:MM}/{id}";
        var attachment = new Attachment
        {
            Id = id,
            ProjectId = projectId,
            State = "staged",
            UploadedBy = ctx.Actor.UserId,
            Filename = FileTypes.SafeFilename(filename, kind),
            StorageKey = storageKey,
            MimeType = kind.Mime,
            SizeBytes = size,
            Sha256 = sha256,
            CreatedAt = now,
        };
        ctx.Db.Attachments.Add(attachment);
        await ctx.Db.SaveChangesAsync();
        var final = Path.Combine(StorageRoot(ctx.Settings), storageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(temp, final, overwrite: true);
        log?.LogInformation("file uploaded {AttachmentId} {Type} {Size}", id, kind.Mime, size);
        return AttachmentOut(attachment, null, portal);
    }

    public static string FilePath(Settings settings, Attachment attachment)
    {
        var root = Path.GetFullPath(StorageRoot(settings));
        var path = Path.GetFullPath(Path.Combine(root, attachment.StorageKey));
        if (!path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal)) throw new AppError("not_found");
        return path;
    }

    /// <summary>The attachment from the policy lookup, if this person may see it.</summary>
    public static Attachment Readable(Ctx ctx)
    {
        var attachment = ctx.Res<Attachment>();
        if (attachment.State == "staged" && attachment.UploadedBy != ctx.Actor.UserId) throw ctx.Deny(404, "staged_not_owner");
        if (attachment.State == "deleted") throw new AppError("file_missing", "This file was deleted.");
        return attachment;
    }

    /// <summary>Always a download; never rendered by the browser (architecture.md 4.4).</summary>
    public static IResult ContentResult(HttpContext http, Settings settings, Attachment attachment)
    {
        var path = FilePath(settings, attachment);
        if (!File.Exists(path)) throw new AppError("file_missing");
        var headers = http.Response.Headers;
        headers.ContentDisposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(attachment.Filename)}";
        headers.ContentSecurityPolicy = "sandbox";
        headers.XContentTypeOptions = "nosniff";
        headers.CacheControl = "private, max-age=86400";
        // Part of a file can be asked for (a video or a large download that resumes). The file
        // is always sent when it is asked for whole: a stored copy is not checked against it.
        foreach (var conditional in new[] { "If-None-Match", "If-Modified-Since", "If-Match", "If-Unmodified-Since" })
            http.Request.Headers.Remove(conditional);
        // A range that cannot be met is answered without the file's headers (only its size).
        http.Response.OnStarting(() =>
        {
            if (http.Response.StatusCode == StatusCodes.Status416RangeNotSatisfiable)
                foreach (var name in new[] { "Content-Disposition", "Content-Security-Policy", "Cache-Control", "ETag", "Last-Modified", "Accept-Ranges" })
                    http.Response.Headers.Remove(name);
            return Task.CompletedTask;
        });
        var file = new FileInfo(path);
        var seconds = (file.LastWriteTimeUtc - DateTime.UnixEpoch).Ticks / (double)TimeSpan.TicksPerSecond;
        var tag = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{Json.PythonFloat(seconds)}-{file.Length}")));
        return Results.File(
            path,
            attachment.MimeType,
            lastModified: file.LastWriteTimeUtc,
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{tag}\""),
            enableRangeProcessing: true);
    }

    private static void Record(Ctx ctx, Issue issue, IEnumerable<Attachment> attachments, string kind)
    {
        foreach (var attachment in attachments)
        {
            var value = new System.Text.Json.Nodes.JsonObject { ["id"] = attachment.Id.ToString(), ["filename"] = attachment.Filename };
            if (kind == "attachment_added") Issues.Event(ctx.Db, issue, ctx.Actor.UserId, kind, @new: value);
            else Issues.Event(ctx.Db, issue, ctx.Actor.UserId, kind, old: value);
        }
    }

    public static async Task<List<Attachment>> ClaimAsync(Ctx ctx, Issue issue, Guid? commentId, IReadOnlySet<Guid> ids)
    {
        if (ids.Count == 0) return [];
        var idList = ids.ToArray();
        var actorId = ctx.Actor.UserId;
        await ctx.Db.EnsureTransactionAsync();
        await ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM attachments WHERE id = ANY({idList}) AND project_id = {issue.ProjectId} AND state = 'staged' AND uploaded_by = {actorId} FOR UPDATE");
        var rows = await ctx.Db.Attachments
            .Where(a => idList.Contains(a.Id) && a.ProjectId == issue.ProjectId && a.State == "staged" && a.UploadedBy == actorId)
            .ToListAsync();
        foreach (var attachment in rows)
        {
            attachment.State = "attached";
            attachment.IssueId = issue.Id;
            attachment.CommentId = commentId;
        }
        await ctx.Db.SaveChangesAsync();
        Record(ctx, issue, rows, "attachment_added");
        return rows;
    }

    public static async partial Task<int> ClaimForTextAsync(Ctx ctx, Issue issue, Guid? commentId, string text) =>
        (await ClaimAsync(ctx, issue, commentId, Markdown.AttachmentIds(text))).Count;

    public static async Task<List<Dictionary<string, object?>>> ListForIssueAsync(PlanwiseDb db, Issue issue, bool portal = false, bool excludeInternal = false)
    {
        var query = db.Attachments.Where(a => a.IssueId == issue.Id && a.State == "attached");
        if (excludeInternal)
            query = query.Where(a => a.CommentId == null || db.Comments.Any(c => c.Id == a.CommentId && !c.IsInternal && c.DeletedAt == null));
        var rows = await query.OrderBy(a => a.CreatedAt).ToListAsync();
        var users = await Common.UsersByIdAsync(db, rows.Select(a => a.UploadedBy));
        return rows.Select(a => AttachmentOut(a, users.GetValueOrDefault(a.UploadedBy), portal)).ToList();
    }

    public static async Task RemoveAsync(Ctx ctx)
    {
        var attachment = ctx.Res<Attachment>();
        if (attachment.State == "deleted") return;
        if (attachment.UploadedBy != ctx.Actor.UserId && !ctx.IsProjectAdmin) throw ctx.Deny(403, "not_uploader");
        var path = FilePath(ctx.Settings, attachment);
        var previous = attachment.State;
        attachment.State = "deleted";
        attachment.DeletedAt = DateTime.UtcNow;
        attachment.DeletedBy = ctx.Actor.UserId;
        if (previous == "attached" && attachment.IssueId is { } issueId && await ctx.Db.Issues.FindAsync(issueId) is { } issue)
            Record(ctx, issue, [attachment], "attachment_removed");
        await ctx.Db.SaveChangesAsync();
        File.Delete(path);
    }

    /// <summary>Delete uploads never attached to anything within 24 hours (daily task).</summary>
    public static async partial Task<int> SweepStagedAsync(PlanwiseDb db, Settings settings, DateTime? now)
    {
        var cutoff = (now ?? DateTime.UtcNow) - StagedTtl;
        var stale = await db.Attachments.Where(a => a.State == "staged" && a.CreatedAt < cutoff).ToListAsync();
        foreach (var attachment in stale)
        {
            try { File.Delete(FilePath(settings, attachment)); }
            catch (AppError) { }
        }
        if (stale.Count > 0)
        {
            var ids = stale.Select(a => a.Id).ToList();
            await db.Attachments.Where(a => ids.Contains(a.Id)).ExecuteDeleteAsync();
        }
        var tmp = Path.Combine(StorageRoot(settings), "tmp");
        if (Directory.Exists(tmp))
            foreach (var leftover in Directory.EnumerateFiles(tmp, "*.part"))
                if (File.GetLastWriteTimeUtc(leftover) < cutoff) File.Delete(leftover);
        return stale.Count;
    }

    /// <summary>A deleted comment loses its files too (architecture.md A6).</summary>
    public static async partial Task DetachCommentAsync(PlanwiseDb db, Guid commentId, Settings settings, Guid actorId)
    {
        var rows = await db.Attachments.Where(a => a.CommentId == commentId && a.State == "attached").ToListAsync();
        foreach (var attachment in rows)
        {
            try { File.Delete(FilePath(settings, attachment)); }
            catch (AppError) { }
        }
        var now = DateTime.UtcNow;
        foreach (var attachment in rows)
        {
            attachment.State = "deleted";
            attachment.DeletedAt = now;
            attachment.DeletedBy = actorId;
        }
        await db.SaveChangesAsync();
    }
}
