using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Outside;

namespace Planwise.Services;

/// <summary>
/// Meetings: record or upload a meeting, read its minutes, and turn the tasks the AI proposes
/// into real tasks, one at a time, after a person has checked each one
/// (app/services/meetings.py).
///
/// The audio arrives in numbered parts of under 1 MB (so no upload limit has to be raised and
/// a dropped connection loses seconds, not the meeting). The worker does the rest
/// (<see cref="Jobs.MeetingJobs"/>).
/// </summary>
public static partial class Meetings
{
    public sealed class MeetingIn
    {
        [MaxLength(200)] public string Title { get; set; } = "";
        public DateOnly? HeldOn { get; set; }
        [MaxLength(10)] public string Language { get; set; } = "unknown";
        [MaxLength(5)] public string MinutesLanguage { get; set; } = "en";
        [AllowedValues("recording", "upload", ErrorMessage = "Input should be 'recording' or 'upload'")]
        public string Source { get; set; } = "recording";
        [MaxLength(200)] public string Filename { get; set; } = "";
        public bool Consent { get; set; }
    }

    public sealed class ProposalPatch
    {
        [MaxLength(1000)] public string? Title { get; set; }
        [MaxLength(20_000)] public string? Description { get; set; }
        public Guid? AssigneeId { get; set; }
        public DateOnly? DueDate { get; set; }
        public Guid? TaskListId { get; set; }
        [Range(1, 5)] public int? Priority { get; set; }
    }

    /// <summary>The language the minutes are written in.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> MinutesLanguageList =
    [
        new("en", "English"),
        new("ne", "Nepali"),
    ];

    public static readonly IReadOnlyDictionary<string, string> MinutesLanguages =
        MinutesLanguageList.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    public const int PieceSeconds = 29;

    /// <summary>First bytes of the audio and video files Planwise accepts for a meeting.</summary>
    private static readonly (int Offset, byte[] Magic)[] Signatures =
    [
        (0, [0x1a, 0x45, 0xdf, 0xa3]), // WebM, Matroska
        (0, "OggS"u8.ToArray()),
        (0, "RIFF"u8.ToArray()), // WAV
        (0, "ID3"u8.ToArray()), // MP3 with a tag
        (0, [0xff, 0xfb]),
        (0, [0xff, 0xf3]),
        (0, [0xff, 0xf2]),
        (0, [0xff, 0xf1]), // AAC
        (0, [0xff, 0xf9]),
        (0, "fLaC"u8.ToArray()),
        (4, "ftyp"u8.ToArray()), // MP4, M4A, MOV
    ];

    public static string Root(Settings settings) => settings.MeetingsDir;

    public static string Folder(Settings settings, Guid meetingId) => Path.Combine(Root(settings), meetingId.ToString());

    public static string MasterPath(Settings settings, Guid meetingId) => Path.Combine(Folder(settings, meetingId), "master.webm");

    public static bool LooksLikeMedia(ReadOnlySpan<byte> head)
    {
        foreach (var (offset, magic) in Signatures)
            if (head.Length >= offset + magic.Length && head.Slice(offset, magic.Length).SequenceEqual(magic)) return true;
        return false;
    }

    public static void CheckDisk(Settings settings, ILogger? log = null)
    {
        var root = Root(settings);
        Directory.CreateDirectory(root);
        var drive = new DriveInfo(root);
        var needed = Math.Max(settings.DiskMinFreeBytes, (long)(drive.TotalSize * settings.DiskMinFreeRatio));
        if (drive.AvailableFreeSpace < needed)
        {
            log?.LogWarning("meeting refused: low disk {Free} {Needed}", drive.AvailableFreeSpace, needed);
            throw new AppError("disk_full");
        }
    }

    /// <summary>Removes a meeting's folder. A folder that will not go is left for the daily sweep.</summary>
    public static void DeleteFiles(Settings settings, Guid meetingId) => RemoveTree(Folder(settings, meetingId));

    internal static void RemoveTree(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // As shutil.rmtree(ignore_errors=True): what is left is found again by the sweep.
        }
    }

    /// <summary>Model text made safe to store (see <see cref="Markdown.PlainText"/>).</summary>
    public static string PlainText(string? value) => Markdown.PlainText(value);

    private static ILogger Log(Ctx ctx) => ctx.Services.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.meetings");

    // --- reading ---------------------------------------------------------------------------

    /// <summary><paramref name="cleaned"/>: how many windows of the transcript are corrected, when the caller did not load them.</summary>
    private static int Progress(Meeting meeting, int? cleaned = null)
    {
        if (meeting.Status == "ready") return 100;
        if (meeting.Status != "processing") return 0;
        if (meeting.Stage == "audio") return 5;
        if (meeting.Stage == "transcribing")
        {
            var done = meeting.PiecesTotal != 0 ? (double)meeting.PiecesDone / meeting.PiecesTotal : 0;
            return 10 + (int)Math.Round(done * 55, MidpointRounding.ToEven);
        }
        if (meeting.Stage == "correcting")
        {
            var windows = Math.Max(1, (meeting.PiecesTotal + 19) / 20);
            return 65 + (int)Math.Round((double)(cleaned ?? meeting.CleanParts.Count) / windows * 20, MidpointRounding.ToEven);
        }
        return 90;
    }

    public static Dictionary<string, object?> MeetingOut(Meeting meeting, User? creator, int openProposals = 0, int? cleaned = null) => new()
    {
        ["id"] = meeting.Id,
        ["title"] = meeting.Title,
        ["held_on"] = meeting.HeldOn,
        ["language"] = meeting.Language,
        ["minutes_language"] = meeting.MinutesLanguage,
        ["source"] = meeting.Source,
        ["status"] = meeting.Status,
        ["stage"] = meeting.Stage,
        ["progress"] = Progress(meeting, cleaned),
        ["error_code"] = meeting.ErrorCode,
        ["error"] = meeting.Error,
        ["duration_seconds"] = meeting.DurationSeconds,
        ["size_bytes"] = meeting.SizeBytes,
        ["next_seq"] = meeting.NextSeq,
        ["summary"] = meeting.Summary,
        ["open_proposals"] = openProposals,
        ["audio_available"] = meeting.AudioState == "master",
        ["audio_delete_after"] = meeting.AudioDeleteAfter,
        ["created_by"] = Common.UserBrief(creator),
        ["created_at"] = meeting.CreatedAt,
        ["processed_at"] = meeting.ProcessedAt,
    };

    private static async Task<User?> CreatorAsync(PlanwiseDb db, Meeting meeting) =>
        meeting.CreatedBy is { } id ? await db.Users.FindAsync(id) : null;

    /// <summary>Named in the consent text, so people know where the recording goes.</summary>
    private static async Task<Dictionary<string, string>> ServicesAsync(PlanwiseDb db, Settings settings)
    {
        var spoken = await Integrations.CredentialsAsync(db, settings, "speech");
        var ai = await Integrations.CredentialsAsync(db, settings, "ai");
        return new Dictionary<string, string>
        {
            ["speech"] = spoken is not null ? Speech.SpeechProviders[spoken.Provider].Label : "",
            ["ai"] = ai is not null ? Llm.AiProviders[ai.Provider].Label : "",
        };
    }

    public static async Task<Dictionary<string, object?>> ListAsync(Ctx ctx)
    {
        var db = ctx.Db;
        var projectId = ctx.P.Id;
        // The list shows none of the long texts; a few hours of speech is hundreds of kilobytes
        // per meeting, and this list is asked for again and again while a recording is
        // processed. So the transcript, the minutes, the decisions, the corrected parts and
        // the usage stay in the database.
        var meetings = await db.Meetings.AsNoTracking().Where(m => m.ProjectId == projectId)
            .OrderByDescending(m => m.HeldOn).ThenByDescending(m => m.CreatedAt).Take(200)
            .Select(m => new Meeting
            {
                Id = m.Id,
                ProjectId = m.ProjectId,
                CreatedBy = m.CreatedBy,
                Title = m.Title,
                HeldOn = m.HeldOn,
                Language = m.Language,
                MinutesLanguage = m.MinutesLanguage,
                Source = m.Source,
                Filename = m.Filename,
                Status = m.Status,
                Stage = m.Stage,
                ErrorCode = m.ErrorCode,
                Error = m.Error,
                NextSeq = m.NextSeq,
                SizeBytes = m.SizeBytes,
                DurationSeconds = m.DurationSeconds,
                PiecesTotal = m.PiecesTotal,
                PiecesDone = m.PiecesDone,
                ConsentAt = m.ConsentAt,
                Summary = m.Summary,
                Attempts = m.Attempts,
                HeartbeatAt = m.HeartbeatAt,
                AudioState = m.AudioState,
                AudioDeleteAfter = m.AudioDeleteAfter,
                ProcessedAt = m.ProcessedAt,
                CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt,
            }).ToListAsync();
        var ids = meetings.Select(m => m.Id).ToList();
        // Progress while the transcript is corrected counts the corrected parts: only their
        // number is read, and only for the meetings at that step.
        var correcting = meetings.Where(m => m.Status == "processing" && m.Stage == "correcting").Select(m => m.Id).ToArray();
        var cleaned = correcting.Length == 0
            ? []
            : await db.Database.SqlQuery<CleanedCount>($"""
                SELECT id AS "Id", jsonb_array_length(clean_parts) AS "Count" FROM meetings WHERE id = ANY({correcting})
                """).ToDictionaryAsync(row => row.Id, row => row.Count);
        var waiting = await db.MeetingProposals.Where(p => ids.Contains(p.MeetingId) && p.Status == "proposed")
            .GroupBy(p => p.MeetingId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var people = await Common.UsersByIdAsync(db, meetings.Select(m => m.CreatedBy));
        return new Dictionary<string, object?>
        {
            ["ready"] = await Integrations.MeetingsReadyAsync(db, ctx.Settings),
            ["languages"] = Speech.LanguageList.ToDictionary(p => p.Key, p => p.Value),
            ["minutes_languages"] = MinutesLanguageList.ToDictionary(p => p.Key, p => p.Value),
            ["max_seconds"] = ctx.Settings.MeetingMaxSeconds,
            ["max_bytes"] = ctx.Settings.MeetingMaxBytes,
            ["services"] = await ServicesAsync(db, ctx.Settings),
            ["meetings"] = meetings.Select(m => MeetingOut(
                m, m.CreatedBy is { } by ? people.GetValueOrDefault(by) : null, waiting.GetValueOrDefault(m.Id),
                cleaned.TryGetValue(m.Id, out var count) ? count : 0)).ToList(),
        };
    }

    private sealed record CleanedCount(Guid Id, int Count);

    /// <summary>
    /// The meeting as the list shows it: status, stage and progress, without the transcript,
    /// the minutes or the proposals. A page that waits for a meeting polls this every few
    /// seconds; the full meeting is tens of kilobytes once there is a transcript.
    /// </summary>
    public static async Task<Dictionary<string, object?>> StatusAsync(Ctx ctx)
    {
        var meeting = ctx.Res<Meeting>();
        var waiting = await ctx.Db.MeetingProposals.CountAsync(p => p.MeetingId == meeting.Id && p.Status == "proposed");
        return MeetingOut(meeting, await CreatorAsync(ctx.Db, meeting), waiting);
    }

    private static Dictionary<string, object?> ProposalOut(
        MeetingProposal proposal, IReadOnlyDictionary<Guid, User> people, IReadOnlyDictionary<Guid, string> keys) => new()
    {
        ["id"] = proposal.Id,
        ["position"] = proposal.Position,
        ["title"] = proposal.Title,
        ["description"] = proposal.Description,
        ["assignee"] = proposal.AssigneeId is { } assignee ? Common.UserBrief(people.GetValueOrDefault(assignee)) : null,
        ["assignee_spoken"] = proposal.AssigneeSpoken,
        ["due_date"] = proposal.DueDate,
        ["due_spoken"] = proposal.DueSpoken,
        ["task_list_id"] = proposal.TaskListId,
        ["priority"] = proposal.Priority,
        ["quote"] = proposal.Quote,
        ["status"] = proposal.Status,
        ["issue_key"] = proposal.IssueId is { } issue ? keys.GetValueOrDefault(issue) : null,
    };

    public static async Task<Dictionary<string, object?>> DetailAsync(Ctx ctx)
    {
        var db = ctx.Db;
        var meeting = ctx.Res<Meeting>();
        var proposals = await db.MeetingProposals.Where(p => p.MeetingId == meeting.Id).OrderBy(p => p.Position).ToListAsync();
        var people = await Common.UsersByIdAsync(db, proposals.Select(p => p.AssigneeId).Append(meeting.CreatedBy));
        var issueIds = proposals.Where(p => p.IssueId.HasValue).Select(p => p.IssueId!.Value).ToList();
        var projectKey = ctx.P.Key;
        var keys = await db.Issues.Where(i => issueIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => $"{projectKey}-{i.Number}");
        var result = MeetingOut(
            meeting, meeting.CreatedBy is { } by ? people.GetValueOrDefault(by) : null, proposals.Count(p => p.Status == "proposed"));
        result["minutes_html"] = meeting.MinutesMd.Length > 0 ? Markdown.Render(meeting.MinutesMd) : "";
        result["decisions"] = meeting.Decisions;
        result["transcript"] = meeting.Transcript;
        result["transcript_clean"] = meeting.TranscriptClean;
        result["usage"] = meeting.Usage;
        result["proposals"] = proposals.Select(p => ProposalOut(p, people, keys)).ToList();
        return result;
    }

    // --- recording and upload ----------------------------------------------------------------

    public static async Task<Dictionary<string, object?>> CreateAsync(Ctx ctx, MeetingIn data)
    {
        var db = ctx.Db;
        var settings = ctx.Settings;
        if (!await Integrations.MeetingsReadyAsync(db, settings)) throw new AppError("feature_off");
        if (!data.Consent)
            throw Common.FieldError("consent", "Confirm that everyone in the meeting knows it is being recorded.");
        var title = PyFormat.Cut(Text.CleanLine(data.Title), 200);
        if (title.Length == 0) throw Common.FieldError("title", "Give the meeting a name.");
        var language = data.Language.Length > 0 ? data.Language : "unknown";
        if (!Speech.Languages.ContainsKey(language)) throw Common.FieldError("language", "Choose one of the languages in the list.");
        var minutesLanguage = data.MinutesLanguage.Length > 0 ? data.MinutesLanguage : "en";
        if (!MinutesLanguages.ContainsKey(minutesLanguage)) throw Common.FieldError("minutes_language", "Choose English or Nepali.");
        var source = data.Source.Length > 0 ? data.Source : "recording";
        if (source is not ("recording" or "upload")) throw Common.FieldError("source", "Choose a recording or a file.");
        var capHours = (await Integrations.LimitsAsync(db))["monthly_audio_hours"];
        if (capHours != 0 && await Integrations.MonthAudioSecondsAsync(db) >= (long)capHours * 3600)
        {
            throw new AppError("ai_limit",
                $"This month's limit of {capHours} hours of meeting audio is used up. A Planwise admin can raise it in Admin, Meetings and AI.");
        }
        CheckDisk(settings, Log(ctx));
        var meeting = new Meeting
        {
            ProjectId = ctx.P.Id,
            CreatedBy = ctx.Actor.UserId,
            Title = title,
            HeldOn = data.HeldOn ?? settings.Today(),
            Language = language,
            MinutesLanguage = minutesLanguage,
            Source = source,
            Filename = PyFormat.Cut(Text.CleanLine(data.Filename), 200),
            ConsentAt = DateTime.UtcNow,
            AudioState = "parts",
        };
        db.Meetings.Add(meeting);
        await db.SaveChangesAsync();
        var services = await ServicesAsync(db, settings);
        Common.Audit(db, ctx.Actor.UserId, "meeting.created", "meeting", meeting.Id, ctx.Ip,
            new { project = ctx.P.Key, source, speech = services["speech"], ai = services["ai"] });
        return MeetingOut(meeting, await db.Users.FindAsync(ctx.Actor.UserId));
    }

    /// <summary>The meeting row, locked until the request's transaction ends, with its current values.</summary>
    private static async Task<Meeting> LockedAsync(Ctx ctx)
    {
        var meeting = ctx.Res<Meeting>();
        var id = meeting.Id;
        await ctx.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM meetings WHERE id = {id} FOR UPDATE");
        await ctx.Db.Entry(meeting).ReloadAsync();
        if (ctx.Db.Entry(meeting).State == EntityState.Detached) throw ctx.Deny(404, "missing");
        return meeting;
    }

    /// <summary>
    /// Store one numbered part. A part that was already stored is acknowledged again; a part
    /// that skips ahead is refused with the number Planwise expects next.
    /// </summary>
    public static async Task<object> AddPartAsync(Ctx ctx, int seq, byte[] data)
    {
        var settings = ctx.Settings;
        var meeting = await LockedAsync(ctx);
        if (meeting.Status != "uploading") throw new AppError("conflict", "This meeting is no longer taking audio.");
        if (seq < meeting.NextSeq) return new { next_seq = meeting.NextSeq };
        if (seq > meeting.NextSeq)
        {
            throw new AppError("conflict", "A part of the recording is missing. Planwise will ask for it again.",
                new Dictionary<string, object?> { ["next_seq"] = meeting.NextSeq });
        }
        if (data.Length == 0) throw new AppError("bad_request", "That part of the recording was empty.");
        if (meeting.SizeBytes + data.Length > settings.MeetingMaxBytes)
        {
            var limitMb = settings.MeetingMaxBytes / (1024 * 1024);
            throw new AppError("payload_too_large", $"A meeting recording can be up to {limitMb} MB.");
        }
        if (seq == 0 && !LooksLikeMedia(data.AsSpan(0, Math.Min(16, data.Length))))
        {
            throw new AppError("unsupported_file_type",
                "Planwise can't read this file as a recording. Use WebM, MP3, M4A, MP4, WAV, OGG or FLAC.");
        }
        if (seq % 64 == 0) CheckDisk(settings, Log(ctx));
        var parts = Path.Combine(Folder(settings, meeting.Id), "parts");
        Directory.CreateDirectory(parts);
        var name = seq.ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
        var target = Path.Combine(parts, name + ".part");
        var scratch = Path.Combine(parts, name + ".tmp");
        await File.WriteAllBytesAsync(scratch, data);
        File.Move(scratch, target, overwrite: true);
        meeting.NextSeq = seq + 1;
        meeting.SizeBytes += data.Length;
        return new { next_seq = meeting.NextSeq };
    }

    public static async Task<Dictionary<string, object?>> FinishAsync(Ctx ctx)
    {
        var meeting = await LockedAsync(ctx);
        if (meeting.Status != "uploading") throw new AppError("conflict", "This meeting was already sent for minutes.");
        if (meeting.NextSeq == 0) throw new AppError("conflict", "Nothing was recorded yet.");
        meeting.Status = "queued";
        meeting.Stage = "audio";
        meeting.Attempts = 0;
        await ctx.Db.SaveChangesAsync();
        return MeetingOut(meeting, await CreatorAsync(ctx.Db, meeting));
    }

    /// <summary>Carry on from the step that failed. Text that was already heard is kept.</summary>
    public static async Task<Dictionary<string, object?>> RetryAsync(Ctx ctx)
    {
        var db = ctx.Db;
        if (!await Integrations.MeetingsReadyAsync(db, ctx.Settings)) throw new AppError("feature_off");
        var meeting = await LockedAsync(ctx);
        if (meeting.Status != "failed") throw new AppError("conflict", "Only a meeting that failed can be tried again.");
        foreach (var piece in await db.MeetingPieces.Where(p => p.MeetingId == meeting.Id && p.Status == "failed").ToListAsync())
        {
            piece.Status = "pending";
            piece.Attempts = 0;
        }
        meeting.Status = "queued";
        meeting.Attempts = 0;
        meeting.ErrorCode = null;
        meeting.Error = null;
        if (meeting.Stage.Length == 0) meeting.Stage = "audio";
        await db.SaveChangesAsync();
        return MeetingOut(meeting, await CreatorAsync(db, meeting));
    }

    /// <summary>
    /// Really deletes the meeting: its audio, transcript, minutes and proposals. Tasks that
    /// were already created from it stay. Backups keep the text until they expire.
    /// </summary>
    public static async Task RemoveAsync(Ctx ctx)
    {
        var meeting = await LockedAsync(ctx);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "meeting.deleted", "meeting", meeting.Id, ctx.Ip,
            new { project = ctx.P.Key, title = meeting.Title });
        ctx.Db.Meetings.Remove(meeting);
        await ctx.Db.SaveChangesAsync();
        DeleteFiles(ctx.Settings, meeting.Id);
    }

    public static string AudioFile(Ctx ctx)
    {
        var meeting = ctx.Res<Meeting>();
        var path = MasterPath(ctx.Settings, meeting.Id);
        if (meeting.AudioState != "master" || !File.Exists(path))
            throw new AppError("file_missing", "The recording of this meeting has been deleted.");
        return path;
    }

    // --- proposed tasks ----------------------------------------------------------------------

    private static async Task<MeetingProposal> ProposalAsync(Ctx ctx, Guid proposalId)
    {
        var meetingId = ctx.Res<Meeting>().Id;
        var locked = await ctx.Db.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM meeting_proposals WHERE id = {proposalId} AND meeting_id = {meetingId} FOR UPDATE")
            .ToListAsync();
        if (locked.Count == 0) throw ctx.Deny(404, "missing_proposal");
        var proposal = await ctx.Db.MeetingProposals.FirstAsync(p => p.Id == proposalId);
        await ctx.Db.Entry(proposal).ReloadAsync();
        return proposal;
    }

    private static void RequireOpen(MeetingProposal proposal)
    {
        if (proposal.Status == "accepted") throw new AppError("conflict", "This task was already created.");
    }

    private static async Task<Dictionary<string, object?>> OneOutAsync(Ctx ctx, MeetingProposal proposal)
    {
        var people = await Common.UsersByIdAsync(ctx.Db, [proposal.AssigneeId]);
        var keys = new Dictionary<Guid, string>();
        if (proposal.IssueId is { } issueId)
        {
            var number = await ctx.Db.Issues.Where(i => i.Id == issueId).Select(i => (int?)i.Number).FirstOrDefaultAsync();
            if (number is not null) keys[issueId] = $"{ctx.P.Key}-{number}";
        }
        return ProposalOut(proposal, people, keys);
    }

    private static async Task<Guid?> MemberIdAsync(PlanwiseDb db, Project project, Guid? userId)
    {
        if (userId is not { } wanted) return null;
        if (!await db.ProjectMembers.AnyAsync(m => m.ProjectId == project.Id && m.UserId == wanted))
            throw Common.FieldError("assignee_id", "Choose a member of this project.");
        return wanted;
    }

    public static async Task<Dictionary<string, object?>> UpdateProposalAsync(Ctx ctx, Guid proposalId, Patch<ProposalPatch> changes)
    {
        var proposal = await ProposalAsync(ctx, proposalId);
        RequireOpen(proposal);
        var data = changes.Value;
        if (changes.Has("title"))
        {
            var title = PyFormat.Cut(Text.CleanLine(data.Title ?? ""), 1000);
            if (title.Length == 0) throw Common.FieldError("title", "Give the task a title.");
            proposal.Title = title;
        }
        if (changes.Has("description")) proposal.Description = PyFormat.Cut(Text.Clean(data.Description ?? ""), 20_000);
        if (changes.Has("assignee_id")) proposal.AssigneeId = await MemberIdAsync(ctx.Db, ctx.P, data.AssigneeId);
        if (changes.Has("due_date")) proposal.DueDate = data.DueDate;
        if (changes.Has("task_list_id"))
        {
            if (data.TaskListId is { } listId && !await ctx.Db.TaskLists.AnyAsync(l => l.Id == listId && l.ProjectId == ctx.P.Id))
                throw Common.FieldError("task_list_id", "Choose a task list in this project.");
            proposal.TaskListId = data.TaskListId;
        }
        if (data.Priority is { } priority) proposal.Priority = (short)priority;
        await ctx.Db.SaveChangesAsync();
        return await OneOutAsync(ctx, proposal);
    }

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex QuoteLineRe();

    /// <summary>Create the task, as the person who accepted it and with their permissions.</summary>
    public static async Task<Dictionary<string, object?>> AcceptProposalAsync(Ctx ctx, Guid proposalId)
    {
        var proposal = await ProposalAsync(ctx, proposalId);
        RequireOpen(proposal);
        var meeting = ctx.Res<Meeting>();
        var source = $"From the meeting “{meeting.Title}” on {meeting.HeldOn:yyyy-MM-dd}.";
        var quote = QuoteLineRe().Replace(proposal.Quote, " ").Trim();
        string[] parts = [proposal.Description.Trim(), source, quote.Length > 0 ? $"> {quote}" : ""];
        var issue = await Issues.CreateIssueAsync(ctx, new IssueInput
        {
            Title = proposal.Title,
            DescriptionMd = string.Join("\n\n", parts.Where(part => part.Length > 0)),
            AssigneeId = proposal.AssigneeId,
            DueDate = proposal.DueDate,
            TaskListId = proposal.TaskListId,
            Priority = proposal.Priority,
        });
        proposal.Status = "accepted";
        proposal.IssueId = issue.Id;
        proposal.DecidedBy = ctx.Actor.UserId;
        proposal.DecidedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return await OneOutAsync(ctx, proposal);
    }

    public static async Task<Dictionary<string, object?>> DropProposalAsync(Ctx ctx, Guid proposalId, bool dropped = true)
    {
        var proposal = await ProposalAsync(ctx, proposalId);
        RequireOpen(proposal);
        proposal.Status = dropped ? "dropped" : "proposed";
        proposal.DecidedBy = ctx.Actor.UserId;
        proposal.DecidedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return await OneOutAsync(ctx, proposal);
    }
}
