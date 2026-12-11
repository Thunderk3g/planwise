using Planwise.Authz;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Attachments: staged uploads, claiming by markdown reference, downloads, sweeping.
/// Port of app/services/attachments.py. SIGNATURES ARE FIXED: other services call these.
/// </summary>
public static partial class Attachments
{
    public static string StorageRoot(Settings settings) => Path.GetFullPath(settings.AttachmentsDir);

    public static partial Dictionary<string, object?> AttachmentOut(Attachment attachment, object? uploader = null);

    /// <summary>Links staged uploads referenced in <paramref name="text"/> to the issue (and comment). Returns how many.</summary>
    public static partial Task<int> ClaimForTextAsync(Ctx ctx, Issue issue, Guid? commentId, string text);

    /// <summary>A deleted comment loses its files too (architecture.md A6).</summary>
    public static partial Task DetachCommentAsync(PlanwiseDb db, Guid commentId, Settings settings, Guid actorId);

    /// <summary>Deletes staged uploads that were never claimed (worker task). Returns how many.</summary>
    public static partial Task<int> SweepStagedAsync(PlanwiseDb db, Settings settings, DateTime? now = null);
}
