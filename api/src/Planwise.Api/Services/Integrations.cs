using System.Buffers.Binary;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Outside;

namespace Planwise.Services;

/// <summary>The service and key for one kind of outside call.</summary>
public sealed record Credentials(string Provider, string Model, string Key, JsonObject Options);

/// <summary>
/// Settings for the optional Meetings and AI feature (app/services/integrations.py): which
/// outside services are used, their keys (stored encrypted, never sent back), the limits an
/// admin sets, and the usage record.
/// </summary>
public static class Integrations
{
    public sealed class ServiceIn
    {
        [MaxLength(40)] public string Provider { get; set; } = "";
        [MaxLength(120)] public string Model { get; set; } = "";
        [MaxLength(400)] public string ApiKey { get; set; } = "";
        [MaxLength(20)] public string Mode { get; set; } = "transcribe";
    }

    public sealed class LimitsIn
    {
        public int? AudioRetentionDays { get; set; }
        public int? MonthlyAudioHours { get; set; }
        public int? DailyDrafts { get; set; }
    }

    public static readonly IReadOnlyList<string> SpeechModes = ["transcribe", "codemix", "verbatim"];

    /// <summary>Name, default, lowest and highest value, in the order they are returned.</summary>
    public static readonly IReadOnlyList<(string Name, int Default, int Low, int High)> LimitRules =
    [
        ("audio_retention_days", 14, 0, 90),
        ("monthly_audio_hours", 40, 0, 2000),
        ("daily_drafts", 30, 0, 500),
    ];

    private static Task<IntegrationSetting?> RowAsync(PlanwiseDb db, string kind) =>
        db.IntegrationSettings.FirstOrDefaultAsync(r => r.Kind == kind);

    /// <summary>
    /// The service and key for <paramref name="kind"/> ("speech" or "ai"), or null when it is
    /// not usable: nothing saved, no key, or a key that can no longer be decrypted.
    /// </summary>
    public static async Task<Credentials?> CredentialsAsync(PlanwiseDb db, Settings settings, string kind)
    {
        var row = await RowAsync(db, kind);
        if (row is null || row.Provider.Length == 0 || row.Model.Length == 0) return null;
        var key = SecretBox.Open(settings.SecretKey, row.Secret);
        if (string.IsNullOrEmpty(key)) return null;
        return new Credentials(row.Provider, row.Model, key, (JsonObject)row.Options.DeepClone());
    }

    private static int Whole(JsonNode? value, int fallback)
    {
        if (value is not JsonValue number) return fallback;
        if (number.TryGetValue<int>(out var whole)) return whole;
        if (number.TryGetValue<double>(out var real)) return (int)Math.Truncate(real);
        return number.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) ? parsed : fallback;
    }

    public static async Task<Dictionary<string, int>> LimitsAsync(PlanwiseDb db)
    {
        var stored = (await RowAsync(db, "meetings"))?.Options;
        var limits = new Dictionary<string, int>();
        foreach (var rule in LimitRules)
            limits[rule.Name] = stored is not null && stored.TryGetPropertyValue(rule.Name, out var value) ? Whole(value, rule.Default) : rule.Default;
        return limits;
    }

    public static async Task<bool> AiReadyAsync(PlanwiseDb db, Settings settings) =>
        await CredentialsAsync(db, settings, "ai") is not null;

    public static async Task<bool> MeetingsReadyAsync(PlanwiseDb db, Settings settings) =>
        await AiReadyAsync(db, settings) && await CredentialsAsync(db, settings, "speech") is not null;

    public static async Task<Credentials> RequireAiAsync(PlanwiseDb db, Settings settings) =>
        await CredentialsAsync(db, settings, "ai") ?? throw new AppError("feature_off");

    public static async Task<Credentials> RequireSpeechAsync(PlanwiseDb db, Settings settings) =>
        await CredentialsAsync(db, settings, "speech") ?? throw new AppError("feature_off");

    /// <summary>What the web app needs to know to show or hide the feature for this person.</summary>
    public static async Task<Dictionary<string, object?>> PublicStateAsync(PlanwiseDb db, Settings settings, Actor actor)
    {
        // Requester (portal-only) accounts are refused on every action of the feature.
        var access = (actor.IsAdmin || actor.AiAccess) && !actor.IsRequester;
        return new Dictionary<string, object?>
        {
            ["access"] = access,
            ["ai_ready"] = access && await AiReadyAsync(db, settings),
            ["meetings_ready"] = access && await MeetingsReadyAsync(db, settings),
        };
    }

    private static async Task<Dictionary<string, object?>> ServiceOutAsync(PlanwiseDb db, Settings settings, string kind)
    {
        var row = await RowAsync(db, kind);
        if (row is null)
        {
            return new Dictionary<string, object?>
            {
                ["provider"] = "", ["model"] = "", ["key_set"] = false, ["key_hint"] = "", ["options"] = new JsonObject(),
            };
        }
        var readable = SecretBox.Open(settings.SecretKey, row.Secret) is not null;
        var editor = row.UpdatedBy is { } editorId ? await db.Users.FindAsync(editorId) : null;
        return new Dictionary<string, object?>
        {
            ["provider"] = row.Provider,
            ["model"] = row.Model,
            ["key_set"] = readable,
            // A key that was saved but can't be decrypted (PLANWISE_SECRET_KEY changed, or the
            // database was restored onto another server) must be entered again.
            ["key_unreadable"] = row.Secret is not null && !readable,
            ["key_hint"] = readable ? row.SecretHint : "",
            ["options"] = row.Options,
            ["updated_at"] = row.UpdatedAt,
            ["updated_by"] = Common.UserBrief(editor),
        };
    }

    public static DateTime MonthStart(DateTime? now = null)
    {
        var current = now ?? DateTime.UtcNow;
        return new DateTime(current.Year, current.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    public static async Task<long> MonthAudioSecondsAsync(PlanwiseDb db)
    {
        var since = MonthStart();
        return await db.AiUsages.Where(u => u.Kind == "speech" && u.CreatedAt >= since).SumAsync(u => (long?)u.AudioSeconds) ?? 0;
    }

    public static Task<int> DraftsTodayAsync(PlanwiseDb db, Guid userId)
    {
        var since = DateTime.UtcNow - TimeSpan.FromHours(24);
        return db.AiUsages.CountAsync(u => u.UserId == userId && EF.Functions.Like(u.Purpose, "draft%") && u.CreatedAt >= since);
    }

    public static async Task<object> UsageSummaryAsync(PlanwiseDb db)
    {
        var since = MonthStart();
        var row = await db.AiUsages.Where(u => u.CreatedAt >= since).GroupBy(_ => 1).Select(g => new
        {
            Audio = g.Sum(u => (long)u.AudioSeconds),
            Input = g.Sum(u => (long)u.InputTokens),
            Output = g.Sum(u => (long)u.OutputTokens),
            Calls = g.Count(),
        }).FirstOrDefaultAsync();
        return new
        {
            // The first moment of the month has no fraction of a second, and is written without one.
            since = since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            audio_minutes = (long)Math.Round((row?.Audio ?? 0) / 60.0, MidpointRounding.ToEven),
            input_tokens = row?.Input ?? 0,
            output_tokens = row?.Output ?? 0,
            calls = row?.Calls ?? 0,
        };
    }

    /// <summary>Adds one line to the usage record. Does not save.</summary>
    public static void RecordUsage(PlanwiseDb db, string kind, string purpose, string provider, string model,
        Guid? userId = null, Guid? meetingId = null, int audioSeconds = 0, int inputTokens = 0, int outputTokens = 0) =>
        db.AiUsages.Add(new AiUsage
        {
            Kind = kind,
            Purpose = purpose,
            Provider = provider,
            Model = model,
            UserId = userId,
            MeetingId = meetingId,
            AudioSeconds = audioSeconds,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
        });

    public static async Task<Dictionary<string, object?>> OverviewAsync(PlanwiseDb db, Settings settings) => new()
    {
        ["speech"] = await ServiceOutAsync(db, settings, "speech"),
        ["ai"] = await ServiceOutAsync(db, settings, "ai"),
        ["limits"] = await LimitsAsync(db),
        ["usage"] = await UsageSummaryAsync(db),
        ["meetings_ready"] = await MeetingsReadyAsync(db, settings),
        ["ai_ready"] = await AiReadyAsync(db, settings),
        ["speech_providers"] = Speech.Providers.Select(p => new
        {
            id = p.Key, label = p.Value.Label, default_model = p.Value.DefaultModel, hint = p.Value.Hint,
        }).ToList(),
        ["ai_providers"] = Llm.Providers.Select(p => new
        {
            id = p.Key, label = p.Value.Label, default_model = p.Value.DefaultModel, host = p.Value.Host,
        }).ToList(),
        ["speech_modes"] = SpeechModes,
    };

    /// <summary>The last <paramref name="count"/> characters, counted as Python counts them.</summary>
    private static string Tail(string value, int count)
    {
        var index = value.Length;
        for (var taken = 0; taken < count && index > 0; taken++)
            index -= index >= 2 && char.IsLowSurrogate(value[index - 1]) && char.IsHighSurrogate(value[index - 2]) ? 2 : 1;
        return value[index..];
    }

    public static async Task SaveServiceAsync(PlanwiseDb db, Settings settings, Actor actor, string kind, ServiceIn data, IPAddress? ip)
    {
        var provider = data.Provider;
        string? defaultModel = kind == "speech"
            ? (Speech.SpeechProviders.TryGetValue(provider, out var spoken) ? spoken.DefaultModel : null)
            : (Llm.AiProviders.TryGetValue(provider, out var ai) ? ai.DefaultModel : null);
        if (defaultModel is null) throw Common.FieldError("provider", "Choose one of the services in the list.");
        var model = Text.CleanLine(data.Model);
        if (model.Length == 0) model = defaultModel;
        if (model.Length == 0) throw Common.FieldError("model", "Enter the model name from your account with this service.");
        var key = data.ApiKey.Trim();
        var row = await RowAsync(db, kind);
        var isNew = row is null;
        row ??= new IntegrationSetting { Kind = kind };
        var providerChanged = row.Provider.Length > 0 && row.Provider != provider;
        if (key.Length > 0)
        {
            if (Text.CodePoints(key) < 8 || key.Any(char.IsWhiteSpace))
                throw Common.FieldError("api_key", "That doesn't look like a key. Paste it again.");
            row.Secret = SecretBox.Seal(settings.SecretKey, key);
            row.SecretHint = Tail(key, 4);
        }
        else if (providerChanged || SecretBox.Open(settings.SecretKey, row.Secret) is null)
        {
            throw Common.FieldError("api_key", "Enter the key for this service.");
        }
        var options = new JsonObject();
        if (kind == "speech")
        {
            var mode = data.Mode.Length > 0 ? data.Mode : "transcribe";
            if (!SpeechModes.Contains(mode)) throw Common.FieldError("mode", "Choose one of the modes in the list.");
            options["mode"] = mode;
        }
        row.Provider = provider;
        row.Model = PyFormat.Cut(model, 120);
        row.Options = options;
        row.UpdatedBy = actor.UserId;
        if (isNew) db.IntegrationSettings.Add(row);
        Common.Audit(db, actor.UserId, "integration.saved", ip: ip, details: new
        {
            service = kind,
            provider,
            model = row.Model,
            key_replaced = key.Length > 0,
            key_ends = row.SecretHint,
        });
        await db.SaveChangesAsync();
    }

    public static async Task SaveLimitsAsync(PlanwiseDb db, Actor actor, LimitsIn data, IPAddress? ip)
    {
        var current = await LimitsAsync(db);
        var sent = new Dictionary<string, int?>
        {
            ["audio_retention_days"] = data.AudioRetentionDays,
            ["monthly_audio_hours"] = data.MonthlyAudioHours,
            ["daily_drafts"] = data.DailyDrafts,
        };
        foreach (var rule in LimitRules)
        {
            if (sent[rule.Name] is not { } value) continue;
            if (value < rule.Low || value > rule.High)
                throw Common.FieldError(rule.Name, $"Enter a number from {rule.Low} to {rule.High}.");
            current[rule.Name] = value;
        }
        var row = await RowAsync(db, "meetings");
        if (row is null)
        {
            row = new IntegrationSetting { Kind = "meetings" };
            db.IntegrationSettings.Add(row);
        }
        var options = new JsonObject();
        foreach (var (name, value) in current) options[name] = value;
        row.Options = options;
        row.UpdatedBy = actor.UserId;
        Common.Audit(db, actor.UserId, "integration.limits_saved", ip: ip, details: current);
        await db.SaveChangesAsync();
    }

    public static async Task RemoveServiceAsync(PlanwiseDb db, Actor actor, string kind, IPAddress? ip)
    {
        var row = await RowAsync(db, kind);
        if (row is null) return;
        Common.Audit(db, actor.UserId, "integration.removed", ip: ip, details: new { service = kind, provider = row.Provider });
        db.IntegrationSettings.Remove(row);
        await db.SaveChangesAsync();
    }

    /// <summary>A quiet 440 Hz tone: enough for a speech service to accept and answer.</summary>
    internal static byte[] SilenceWav(double seconds = 1.0)
    {
        var frames = (int)(16000 * seconds);
        var wav = new byte[44 + frames * 2];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), 36 + frames * 2);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);      // PCM
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);      // mono
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 16000);  // samples a second
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), 32000);  // bytes a second
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), frames * 2);
        for (var i = 0; i < frames; i++)
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2), (short)(600 * Math.Sin(2 * Math.PI * 440 * i / 16000)));
        return wav;
    }

    private static readonly System.Text.Json.JsonElement CheckSchema = Llm.Schema(
        """{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"],"additionalProperties":false}""");

    /// <summary>
    /// One small real call with the saved key, so a typo is found now and not after a whole
    /// meeting has been uploaded. Runs without a request transaction: none is held while
    /// Planwise waits for the outside service.
    /// </summary>
    public static async Task<object> CheckServiceAsync(PlanwiseDb db, Settings settings, Actor actor, string kind)
    {
        var found = await CredentialsAsync(db, settings, kind);
        if (found is null) return new { ok = false, code = "not_set", message = "Save a service and its key first." };
        int audioSeconds = 0, inputTokens = 0, outputTokens = 0;
        try
        {
            if (kind == "speech")
            {
                await Speech.TranscribeAsync(found.Provider, found.Model, found.Key, SilenceWav(), language: "en-IN", pause: 0);
                audioSeconds = 1;
            }
            else
            {
                var reply = await Llm.CompleteAsync(found.Provider, found.Model, found.Key,
                    "You check that a connection works.",
                    "Answer with this JSON object and nothing else: {\"ok\": true}",
                    schema: CheckSchema, pause: 0);
                Llm.ParseJson(reply.Text);
                inputTokens = reply.InputTokens;
                outputTokens = reply.OutputTokens;
            }
        }
        catch (ProviderError ex)
        {
            return new { ok = false, code = ex.Code, message = ex.Message };
        }
        RecordUsage(db, kind, "test", found.Provider, found.Model, userId: actor.UserId,
            audioSeconds: audioSeconds, inputTokens: inputTokens, outputTokens: outputTokens);
        await db.SaveChangesAsync();
        return new { ok = true, code = "ok", message = "It works. The service accepted the key." };
    }
}
