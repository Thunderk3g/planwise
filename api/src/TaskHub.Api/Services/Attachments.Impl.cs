using TaskHub.Authz;
using TaskHub.Config;
using TaskHub.Data;

namespace TaskHub.Services;

// Temporary bodies: replaced by the full port.
public static partial class Attachments
{
    public static partial Dictionary<string, object?> AttachmentOut(Attachment attachment, object? uploader) => throw new NotImplementedException();
    public static partial Task<int> ClaimForTextAsync(Ctx ctx, Issue issue, Guid? commentId, string text) => throw new NotImplementedException();
    public static partial Task DetachCommentAsync(TaskHubDb db, Guid commentId, Settings settings, Guid actorId) => throw new NotImplementedException();
    public static partial Task<int> SweepStagedAsync(TaskHubDb db, Settings settings, DateTime? now) => throw new NotImplementedException();
}
