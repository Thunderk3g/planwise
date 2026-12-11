using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Planwise.Core;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Outside;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// The optional Meetings and AI feature (tests/test_meetings.py): settings and keys, recording
/// upload, the worker pipeline (with real ffmpeg and fake outside services), proposed tasks and
/// AI drafting. The adapters are in MeetingsTests.Adapters.cs.
/// </summary>
public partial class MeetingsTests(TestEnv env) : ApiTest(env)
{
    private const string SpeechKey = FakeOutside.SpeechKey;
    private const string AiKey = FakeOutside.AiKey;

    private readonly ILogger _log = NullLogger.Instance;
    private readonly FakeOutside _outside = new();
    private IDisposable? _installed;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _installed = _outside.Install();
    }

    public override async ValueTask DisposeAsync()
    {
        _installed?.Dispose();
        await base.DisposeAsync();
        if (Directory.Exists(Env.Settings.MeetingsDir)) Directory.Delete(Env.Settings.MeetingsDir, recursive: true);
    }

    private sealed record Team(Api Admin, User AdminUser, User Asha, User Binod, Project Project, TaskList Launch);

    private async Task<Team> MakeTeam(WebApplication? app = null)
    {
        var admin = await MakeUser("admin@example.com", "Admin", isAdmin: true);
        var asha = await MakeUser("asha@example.com", "Asha");
        var binod = await MakeUser("binod@example.com", "Binod");
        var project = await MakeProject("MKT", new Dictionary<User, string> { [asha] = "member", [binod] = "member" });
        var launch = new TaskList { ProjectId = project.Id, Name = "Launch" };
        await using (var db = Env.Db())
        {
            db.TaskLists.Add(launch);
            await db.SaveChangesAsync();
        }
        return new Team(await SignedIn(admin, app), admin, asha, binod, project, launch);
    }

    private static async Task SetUp(Api admin, string aiProvider = "sarvam", string aiModel = "sarvam-105b")
    {
        await admin.Put("/admin/integrations/speech", new { provider = "sarvam", model = "", api_key = SpeechKey, mode = "codemix" }).Ok();
        await admin.Put("/admin/integrations/ai", new { provider = aiProvider, model = aiModel, api_key = AiKey }).Ok();
    }

    private static async Task<JsonNode> NewMeeting(Api api, string language = "ne-IN", string? heldOn = null)
    {
        var body = new JsonObject { ["title"] = "Weekly sync", ["language"] = language, ["source"] = "upload", ["consent"] = true };
        if (heldOn is not null) body["held_on"] = heldOn;
        return await api.Post("/projects/MKT/meetings", body).Ok(HttpStatusCode.Created);
    }

    private static Task<HttpResponseMessage> SendPart(Api api, string meetingId, int seq, byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return api.Send(HttpMethod.Post, $"/projects/MKT/meetings/{meetingId}/parts/{seq}", content: content);
    }

    private static async Task<string> Upload(Api api, byte[] audio, string language = "ne-IN", string? heldOn = null)
    {
        var id = (string)(await NewMeeting(api, language, heldOn))["id"]!;
        const int size = 400_000;
        var seq = 0;
        for (var start = 0; start < audio.Length; start += size, seq++)
            await SendPart(api, id, seq, audio[start..Math.Min(audio.Length, start + size)]).Expect(HttpStatusCode.OK);
        var finished = await api.Post($"/projects/MKT/meetings/{id}/finish").Ok();
        Assert.Equal("queued", (string?)finished["status"]);
        return id;
    }

    private async Task Run(int times = 12)
    {
        for (var i = 0; i < times; i++)
            if (!await MeetingJobs.RunSliceAsync(Env.Settings, _log)) return;
    }

    private async Task<Meeting> Stored(string meetingId)
    {
        await using var db = Env.Db();
        return await db.Meetings.SingleAsync(m => m.Id == Guid.Parse(meetingId));
    }

    private static string? Str(JsonNode? node) => (string?)node;

    // --- keys and settings ---------------------------------------------------------------

    [Fact]
    public void SecretBoxRoundTripAndWrongKey()
    {
        var sealedKey = SecretBox.Seal("server-secret", "sk-live-123");
        Assert.DoesNotContain("sk-live-123", Encoding.ASCII.GetString(sealedKey));
        Assert.Equal("sk-live-123", SecretBox.Open("server-secret", sealedKey));
        Assert.Null(SecretBox.Open("another-secret", sealedKey));
        Assert.Null(SecretBox.Open("server-secret", null));
        Assert.Null(SecretBox.Open("server-secret", "not a token"u8.ToArray()));
        Assert.Null(SecretBox.Open("server-secret", []));
    }

    /// <summary>
    /// Tokens made by the Python backend (app.core.secretbox.seal_secret), so a database can move
    /// between the two backends with its stored keys.
    /// </summary>
    [Fact]
    public void SecretBoxReadsAndWritesWhatThePythonBackendDoes()
    {
        const string key = "stack-secret-key-0123456789abcdef";
        const string value = "sk-live-नेपाली-123";
        // Sealed by Python with a random IV.
        const string fromPython = "gAAAAABrHFwZto21f-0Bem0GVeW-EK7U9pHmvuCud7AnU2m01RxlCCQVHzu6tHCom5M0cohn0eQUXZbJYXbW_kK2shTS65Tr6C_flMyjLNLq3DjsOYjR_p4=";
        Assert.Equal(value, SecretBox.Open(key, Encoding.ASCII.GetBytes(fromPython)));
        Assert.Null(SecretBox.Open(key + "x", Encoding.ASCII.GetBytes(fromPython)));
        Assert.Equal("sk-ai-key-5678", SecretBox.Open(key, Encoding.ASCII.GetBytes(
            "gAAAAABrHGF8N8GVlqT7pL3hJLQZqkADL7uNIzk-OzhsMni39Uu5Yv2S0CE2plPtQGJDfuRn6e-WwR7TWCRzjx5njPSSZ_7Ycw==")));
        // Sealed by Python at a fixed time with a fixed IV: the same bytes come out here.
        const string fixedToken = "gAAAAABpOd3AAAECAwQFBgcICQoLDA0ODySpPr6p-pPze8X3L2D4K3l1kWz6XiG7ocTRM3hIvfNPv-t4kUlr1QruyGFNXtOk22bC4Dt3xJ3nvsQxQ0yQRgg=";
        var iv = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        Assert.Equal(fixedToken, Encoding.ASCII.GetString(SecretBox.Seal(key, value, 1765400000, iv)));
        Assert.Equal(value, SecretBox.Open(key, Encoding.ASCII.GetBytes(fixedToken)));
        // One changed character anywhere is refused.
        var tampered = fixedToken.ToCharArray();
        tampered[40] = tampered[40] == 'A' ? 'B' : 'A';
        Assert.Null(SecretBox.Open(key, Encoding.ASCII.GetBytes(new string(tampered))));
    }

    [Fact]
    public async Task AdminSavesKeysAndTheyAreNeverSentBack()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        var before = await admin.Get("/admin/integrations").Ok();
        Assert.False((bool)before["meetings_ready"]!);
        Assert.False((bool)before["speech"]!["key_set"]!);
        Assert.Equal(new[] { "anthropic", "gemini", "openai", "sarvam", "xai" },
            before["ai_providers"]!.AsArray().Select(p => (string)p!["id"]!).Order());
        await SetUp(admin);
        var after = await admin.Get("/admin/integrations").Expect(HttpStatusCode.OK);
        var text = await after.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(SpeechKey, text);
        Assert.DoesNotContain(AiKey, text);
        var body = JsonNode.Parse(text)!;
        Assert.True((bool)body["meetings_ready"]!);
        Assert.Equal("sarvam", Str(body["speech"]!["provider"]));
        Assert.Equal("saaras:v4", Str(body["speech"]!["model"]));
        Assert.True((bool)body["speech"]!["key_set"]!);
        Assert.Equal("1234", Str(body["speech"]!["key_hint"]));
        Assert.Equal("""{"mode":"codemix"}""", body["speech"]!["options"]!.ToJsonString());
        Assert.Equal("Admin", Str(body["ai"]!["updated_by"]!["display_name"]));
        await using (var db = Env.Db())
        {
            var stored = await db.IntegrationSettings.SingleAsync(s => s.Kind == "ai");
            Assert.DoesNotContain(AiKey, Encoding.Latin1.GetString(stored.Secret ?? []));
            Assert.Equal(AiKey, SecretBox.Open(Env.Settings.SecretKey, stored.Secret));
            var events = await db.AuditEvents.Where(e => e.Action == "integration.saved").ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, events.Count);
            Assert.All(events, e => Assert.DoesNotContain(AiKey, e.Details.ToJsonString()));
        }
        // Changing the model keeps the key; changing the service needs a new one.
        var same = await admin.Put("/admin/integrations/ai", new { provider = "sarvam", model = "m2" }).Ok();
        Assert.True((bool)same["ai"]!["key_set"]!);
        object[] badAi =
        [
            new { provider = "openai", model = "gpt" },
            new { provider = "nope", api_key = AiKey },
            new { provider = "openai", api_key = AiKey }, // OpenAI has no default model
        ];
        foreach (var bad in badAi) await admin.Put("/admin/integrations/ai", bad).Expect(HttpStatusCode.UnprocessableEntity);
        object[] badSpeech =
        [
            new { provider = "sarvam", api_key = "short" },
            new { provider = "sarvam", api_key = SpeechKey, mode = "sing" },
        ];
        foreach (var bad in badSpeech) await admin.Put("/admin/integrations/speech", bad).Expect(HttpStatusCode.UnprocessableEntity);
        await admin.Put("/admin/integrations/video", new { provider = "sarvam", api_key = SpeechKey }).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task TestButtonReportsWhatTheServiceSaid()
    {
        var admin = (await MakeTeam()).Admin;
        Assert.Equal("not_set", Str((await admin.Post("/admin/integrations/ai/test").Ok())["code"]));
        await SetUp(admin);
        Assert.True((bool)(await admin.Post("/admin/integrations/speech/test").Ok())["ok"]!);
        Assert.True((bool)(await admin.Post("/admin/integrations/ai/test").Ok())["ok"]!);
        Assert.Contains("api.sarvam.ai/speech-to-text", _outside.Paths());
        Assert.Equal(SpeechKey, _outside.Calls[0].Headers["api-subscription-key"]);
        _outside.SpeechStatus = 401;
        var rejected = await admin.Post("/admin/integrations/speech/test").Ok();
        Assert.False((bool)rejected["ok"]!);
        Assert.Equal("key_rejected", Str(rejected["code"]));
        _outside.ChatStatus = 402;
        var broke = await admin.Post("/admin/integrations/ai/test").Ok();
        Assert.Equal("no_credit", Str(broke["code"]));
        Assert.DoesNotContain(AiKey, Str(broke["message"]));
        var usage = (await admin.Get("/admin/integrations").Ok())["usage"]!;
        Assert.Equal(2, (int)usage["calls"]!);
        Assert.Equal(100, (int)usage["input_tokens"]!);
        // The start of the month, written the way the Python backend writes it (no fraction).
        Assert.Equal($"{DateTime.UtcNow:yyyy-MM}-01T00:00:00Z", Str(usage["since"]));
    }

    [Fact]
    public async Task LimitsAndRemoval()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        Assert.Equal("""{"audio_retention_days":14,"monthly_audio_hours":40,"daily_drafts":30}""",
            (await admin.Get("/admin/integrations").Ok())["limits"]!.ToJsonString());
        var saved = await admin.Put("/admin/integrations/limits", new { audio_retention_days = 0 }).Ok();
        Assert.Equal(0, (int)saved["limits"]!["audio_retention_days"]!);
        Assert.Equal(30, (int)saved["limits"]!["daily_drafts"]!);
        await admin.Put("/admin/integrations/limits", new { monthly_audio_hours = -1 }).Expect(HttpStatusCode.UnprocessableEntity);
        var removed = await admin.Delete("/admin/integrations/speech").Ok();
        Assert.False((bool)removed["speech"]!["key_set"]!);
        Assert.False((bool)removed["meetings_ready"]!);
        Assert.True((bool)removed["ai_ready"]!);
        await admin.Delete("/admin/integrations/speech").Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AKeyThatCannotBeDecryptedSwitchesTheFeatureOff()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        await using (var db = Env.Db())
        {
            var row = await db.IntegrationSettings.SingleAsync(s => s.Kind == "ai");
            row.Secret = SecretBox.Seal("a different PLANWISE_SECRET_KEY", AiKey);
            await db.SaveChangesAsync();
        }
        var body = await admin.Get("/admin/integrations").Ok();
        Assert.False((bool)body["ai"]!["key_set"]!);
        Assert.True((bool)body["ai"]!["key_unreadable"]!);
        Assert.False((bool)body["ai_ready"]!);
        Assert.Equal("""{"access":true,"ai_ready":false,"meetings_ready":false}""",
            (await admin.Get("/auth/me").Ok())["ai"]!.ToJsonString());
    }

    [Fact]
    public async Task AdminNamesWhoMayUseTheFeature()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        await SetUp(admin);
        var asha = await SignedIn(team.Asha);
        Assert.False((bool)(await asha.Get("/auth/me").Ok())["ai"]!["access"]!);
        var refused = await asha.Get("/projects/MKT/meetings").Expect(HttpStatusCode.Forbidden);
        Assert.Equal("forbidden", await refused.ErrorCode());
        var granted = await admin.Patch($"/admin/users/{team.Asha.Id}", new { ai_access = true }).Ok();
        Assert.True((bool)granted["ai_access"]!);
        var listed = (await admin.Get("/admin/users").Ok())["users"]!.AsArray()
            .ToDictionary(u => (string)u!["email"]!, u => (bool)u!["ai_access"]!);
        Assert.True(listed["asha@example.com"]);
        Assert.False(listed["binod@example.com"]);
        Assert.Equal("""{"access":true,"ai_ready":true,"meetings_ready":true}""",
            (await asha.Get("/auth/me").Ok())["ai"]!.ToJsonString());
        Assert.True((bool)(await asha.Get("/projects/MKT/meetings").Ok())["ready"]!);
        await admin.Patch($"/admin/users/{team.Asha.Id}", new { ai_access = false }).Ok();
        await asha.Get("/projects/MKT/meetings").Expect(HttpStatusCode.Forbidden);
        await using var db = Env.Db();
        var actions = await db.AuditEvents.Select(e => e.Action).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Contains("user.ai_access_granted", actions);
        Assert.Contains("user.ai_access_removed", actions);
    }

    // --- recording and upload ------------------------------------------------------------

    [Fact]
    public async Task MeetingsAreOffUntilBothKeysExist()
    {
        var admin = (await MakeTeam()).Admin;
        var listing = await admin.Get("/projects/MKT/meetings").Ok();
        Assert.False((bool)listing["ready"]!);
        Assert.Empty(listing["meetings"]!.AsArray());
        var refused = await admin.Post("/projects/MKT/meetings", new { title = "Sync", consent = true, source = "upload" })
            .Expect(HttpStatusCode.Conflict);
        Assert.Equal("feature_off", await refused.ErrorCode());
    }

    [Fact]
    public async Task CreateNeedsConsentAndValidChoices()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        object[] bodies =
        [
            new { title = "Sync", source = "upload" },
            new { title = " ", consent = true },
            new { title = "Sync", consent = true, language = "xx" },
            new { title = "Sync", consent = true, minutes_language = "fr" },
            new { title = "Sync", consent = true, source = "tape" },
        ];
        foreach (var body in bodies) await admin.Post("/projects/MKT/meetings", body).Expect(HttpStatusCode.UnprocessableEntity);
        var meeting = await NewMeeting(admin);
        Assert.Equal("uploading", Str(meeting["status"]));
        Assert.Equal("Admin", Str(meeting["created_by"]!["display_name"]));
        Assert.Equal(Env.Settings.Today().ToString("yyyy-MM-dd"), Str(meeting["held_on"]));
        var services = (await admin.Get("/projects/MKT/meetings").Ok())["services"]!;
        Assert.Equal("""{"speech":"Sarvam","ai":"Sarvam"}""", services.ToJsonString());
    }

    [Fact]
    public async Task PartsArriveInOrder()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = (string)(await NewMeeting(admin))["id"]!;
        var basePath = $"/projects/MKT/meetings/{meetingId}";
        await admin.Post($"{basePath}/finish").Expect(HttpStatusCode.Conflict);
        await SendPart(admin, meetingId, 0, "<html>not a recording</html>"u8.ToArray()).Expect(HttpStatusCode.UnsupportedMediaType);
        await SendPart(admin, meetingId, 0, []).Expect(HttpStatusCode.BadRequest);
        var audio = FakeOutside.Tone(2);
        Assert.Equal("""{"next_seq":1}""", (await SendPart(admin, meetingId, 0, audio[..30_000]).Ok()).ToJsonString());
        Assert.Equal("""{"next_seq":1}""", (await SendPart(admin, meetingId, 0, audio[..30_000]).Ok()).ToJsonString()); // sent twice
        var gap = await SendPart(admin, meetingId, 5, audio[30_000..]).Expect(HttpStatusCode.Conflict);
        Assert.Equal("""{"next_seq":1}""", (await gap.Json())["error"]!["details"]!.ToJsonString());
        Assert.Equal("""{"next_seq":2}""", (await SendPart(admin, meetingId, 1, audio[30_000..]).Ok()).ToJsonString());
        var parts = Path.Combine(Meetings.Folder(Env.Settings, Guid.Parse(meetingId)), "parts");
        Assert.Equal(["000000.part", "000001.part"], Directory.GetFiles(parts).Select(Path.GetFileName).Order());
        // A part number that is not a number, and one below zero.
        var words = await admin.Send(HttpMethod.Post, $"{basePath}/parts/first", content: new ByteArrayContent(audio[..10]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, words.StatusCode);
        // A number too large for any counter is still a number: it is a part that is not next.
        var huge = await admin.Send(HttpMethod.Post, $"{basePath}/parts/99999999999999999999", content: new ByteArrayContent(audio[..10]));
        Assert.Equal(HttpStatusCode.Conflict, huge.StatusCode);
        Assert.Equal("""{"next_seq":2}""", (await huge.Json())["error"]!["details"]!.ToJsonString());
        var below = await admin.Send(HttpMethod.Post, $"{basePath}/parts/-99999999999999999999", content: new ByteArrayContent(audio[..10])).Ok();
        Assert.Equal("""{"next_seq":2}""", below.ToJsonString());
        Assert.Equal("audio", Str((await admin.Post($"{basePath}/finish").Ok())["stage"]));
        await SendPart(admin, meetingId, 2, "more"u8.ToArray()).Expect(HttpStatusCode.Conflict);
        await admin.Post($"{basePath}/finish").Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task SizeAndMonthlyLimits()
    {
        var app = AppWith(new Dictionary<string, string?> { ["MEETING_MAX_BYTES"] = "50000" });
        var admin = (await MakeTeam(app)).Admin;
        await SetUp(admin);
        var meetingId = (string)(await NewMeeting(admin))["id"]!;
        await SendPart(admin, meetingId, 0, FakeOutside.Tone(2)).Expect(HttpStatusCode.RequestEntityTooLarge);
        await admin.Put("/admin/integrations/limits", new { monthly_audio_hours = 1 }).Ok();
        await using (var db = Env.Db())
        {
            db.AiUsages.Add(new AiUsage { Kind = "speech", Purpose = "meeting", Provider = "sarvam", Model = "m", AudioSeconds = 3600 });
            await db.SaveChangesAsync();
        }
        var refused = await admin.Post("/projects/MKT/meetings", new { title = "Sync", consent = true, source = "upload" })
            .Expect(HttpStatusCode.TooManyRequests);
        Assert.Equal("ai_limit", await refused.ErrorCode());
    }

    // --- the worker ----------------------------------------------------------------------

    [Fact]
    public async Task ARecordingBecomesMinutesAndProposedTasks()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(65), heldOn: "2026-12-08");
        await Run();

        var detail = await admin.Get($"/projects/MKT/meetings/{meetingId}").Ok();
        Assert.True(Str(detail["status"]) == "ready", detail.ToJsonString());
        Assert.Equal(100, (int)detail["progress"]!);
        Assert.InRange((int)detail["duration_seconds"]!, 60, 70);
        Assert.StartsWith("[00:00] नमस्ते, launch plan\n[00:29] ", Str(detail["transcript"]));
        Assert.Contains("(corrected)", Str(detail["transcript_clean"]));
        Assert.Equal("The team agreed the launch date.", Str(detail["summary"]));
        Assert.Contains("<h2>Discussed</h2>", Str(detail["minutes_html"]));
        Assert.Equal("""["Launch on 15 December."]""", detail["decisions"]!.ToJsonString());
        Assert.Equal(3, (int)detail["usage"]!["speech_calls"]!);
        Assert.Equal(2, (int)detail["usage"]!["ai_calls"]!);
        Assert.True((bool)detail["audio_available"]!);
        Assert.Equal(2, (int)detail["open_proposals"]!);

        var proposals = detail["proposals"]!.AsArray();
        Assert.Equal(2, proposals.Count);
        var (first, second) = (proposals[0]!, proposals[1]!);
        Assert.Equal("Asha", Str(first["assignee"]!["display_name"]));
        Assert.Equal("2026-12-11", Str(first["due_date"]));
        Assert.Equal(team.Launch.Id.ToString(), Str(first["task_list_id"]));
        Assert.Equal(2, (int)first["priority"]!);
        // A name, date or list the server does not know is left empty, with the words kept.
        Assert.Null(second["assignee"]);
        Assert.Equal("Somebody", Str(second["assignee_spoken"]));
        Assert.Null(second["due_date"]);
        Assert.Equal("soon", Str(second["due_spoken"]));
        Assert.Equal(3, (int)second["priority"]!);

        // What went out: pieces of audio with the glossary, then text. Nothing else.
        var speechCalls = _outside.Ending("/speech-to-text");
        Assert.Equal(3, speechCalls.Count);
        Assert.True(speechCalls[0].Contains("ne-IN") && speechCalls[0].Contains("codemix") && speechCalls[0].Contains("Asha"));
        var chats = _outside.Ending("/completions").Select(c => c.Json).ToList();
        Assert.Equal(2, chats.Count);
        Assert.All(chats, chat => Assert.Null(chat["tools"]));
        var asked = Str(chats[1]["messages"]![1]!["content"])!;
        Assert.Contains("People: Asha; Binod", asked);
        Assert.Contains("Tuesday", asked);
        Assert.All(_outside.Ending("/completions"), c => Assert.False(c.Contains("asha@example.com")));
        Assert.Equal(_outside.Calls.Count, speechCalls.Count + chats.Count);

        // The pieces are gone, the compact master stays for playback.
        var folder = Meetings.Folder(Env.Settings, Guid.Parse(meetingId));
        Assert.Empty(Directory.Exists(Path.Combine(folder, "pieces")) ? Directory.GetFiles(Path.Combine(folder, "pieces"), "*.wav") : []);
        Assert.False(File.Exists(Path.Combine(folder, "source.bin")));
        var audio = await admin.Get($"/projects/MKT/meetings/{meetingId}/audio").Expect(HttpStatusCode.OK);
        Assert.Equal("audio/webm", audio.Content.Headers.ContentType?.ToString());
        Assert.Contains("no-store", audio.Headers.CacheControl?.ToString());
        var bytes = await audio.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }, bytes[..4]);
        // The player asks for a part of the file when someone moves along the recording.
        var ranged = await admin.Get($"/projects/MKT/meetings/{meetingId}/audio", new Dictionary<string, string> { ["Range"] = "bytes=0-9" });
        Assert.Equal(HttpStatusCode.PartialContent, ranged.StatusCode);
        Assert.Equal(10, (await ranged.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length);
        await using var db = Env.Db();
        var rows = await db.AiUsages.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["ai", "speech"], rows.Select(r => r.Kind).Distinct().Order());
        Assert.Equal((int)detail["usage"]!["speech_seconds"]!, rows.Sum(r => r.AudioSeconds));
    }

    [Fact]
    public async Task AcceptEditAndDropProposals()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(31), language: "en-IN");
        await Run();
        var basePath = $"/projects/MKT/meetings/{meetingId}";
        var detail = await admin.Get(basePath).Ok();
        Assert.Equal("", Str(detail["transcript_clean"])); // English skips the correction pass
        var first = detail["proposals"]![0]!;
        var second = detail["proposals"]![1]!;
        var firstId = Str(first["id"]);
        var secondId = Str(second["id"]);

        var edited = await admin.Patch($"{basePath}/proposals/{secondId}", new
        {
            title = "Book the main hall",
            description = "For 40 people.",
            assignee_id = team.Binod.Id,
            due_date = "2026-12-20",
            task_list_id = team.Launch.Id,
            priority = 1,
        }).Ok();
        Assert.Equal("Book the main hall", Str(edited["title"]));
        Assert.Equal("Binod", Str(edited["assignee"]!["display_name"]));
        Assert.Equal("2026-12-20", Str(edited["due_date"]));
        Assert.Equal(1, (int)edited["priority"]!);
        var outsider = await MakeUser("stranger@example.com");
        object[] badPatches =
        [
            new { title = " " },
            new { assignee_id = outsider.Id },
            new { task_list_id = Guid.NewGuid() },
            new { priority = 7 },
        ];
        foreach (var bad in badPatches)
            await admin.Patch($"{basePath}/proposals/{secondId}", bad).Expect(HttpStatusCode.UnprocessableEntity);
        await admin.Patch($"{basePath}/proposals/{Guid.NewGuid()}", new { }).Expect(HttpStatusCode.NotFound);
        await admin.Patch($"{basePath}/proposals/not-an-id", new { }).Expect(HttpStatusCode.UnprocessableEntity);

        var dropped = await admin.Post($"{basePath}/proposals/{secondId}/drop").Ok();
        Assert.Equal("dropped", Str(dropped["status"]));
        Assert.Equal("proposed", Str((await admin.Post($"{basePath}/proposals/{secondId}/restore").Ok())["status"]));

        var accepted = await admin.Post($"{basePath}/proposals/{firstId}/accept").Ok();
        Assert.Equal("accepted", Str(accepted["status"]));
        Assert.Equal("MKT-1", Str(accepted["issue_key"]));
        await using (var db = Env.Db())
        {
            var issue = await db.Issues.SingleAsync(i => i.Number == 1, TestContext.Current.CancellationToken);
            Assert.Equal("Send the launch checklist", issue.Title);
            Assert.Equal(team.Asha.Id, issue.AssigneeId);
            Assert.Equal(team.Launch.Id, issue.TaskListId);
            Assert.Equal(2, issue.Priority);
            Assert.Contains("From the meeting “Weekly sync”", issue.DescriptionMd);
            Assert.Contains("> [00:29] Asha will send the checklist by Friday.", issue.DescriptionMd);
            Assert.Equal(team.AdminUser.Id, issue.ReporterId);
        }
        // Asha is told about her new task, like any other assignment.
        var asha = await SignedIn(team.Asha);
        Assert.Equal(["assigned"], (await asha.Get("/notifications").Ok())["items"]!.AsArray().Select(n => (string)n!["kind"]!));
        foreach (var path in new[] { "accept", "drop" })
            await admin.Post($"{basePath}/proposals/{firstId}/{path}").Expect(HttpStatusCode.Conflict);
        await admin.Patch($"{basePath}/proposals/{firstId}", new { title = "x" }).Expect(HttpStatusCode.Conflict);
        Assert.Equal(1, (int)(await admin.Get("/projects/MKT/meetings").Ok())["meetings"]![0]!["open_proposals"]!);
    }

    [Fact]
    public async Task ModelTextCannotMentionPeopleOrClaimFiles()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        await SetUp(admin);
        var hostile = FakeOutside.Minutes();
        var someone = team.Binod.Id.ToString();
        hostile["tasks"]![0]!["description"] = $"Ask @[Binod](user:{someone}) see attachment:{someone}";
        hostile["minutes_markdown"] = $"@[Binod](user:{someone}) <script>alert(1)</script>";
        _outside.ChatAnswers.Add("```json\n" + hostile.ToJsonString() + "\n```");
        var meetingId = await Upload(admin, FakeOutside.Tone(5), language: "en-IN");
        await Run();
        var detail = await admin.Get($"/projects/MKT/meetings/{meetingId}").Ok();
        Assert.Equal("Ask Binod see", Str(detail["proposals"]![0]!["description"]));
        Assert.DoesNotContain("<script", Str(detail["minutes_html"]));
        Assert.DoesNotContain("mention", Str(detail["minutes_html"]));
    }

    [Fact]
    public async Task FailuresAreNamedAndRetryKeepsWhatWorked()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(65), language: "en-IN");
        var basePath = $"/projects/MKT/meetings/{meetingId}";
        await admin.Post($"{basePath}/retry").Expect(HttpStatusCode.Conflict);
        _outside.ChatStatus = 401;
        await Run();
        var failed = await admin.Get(basePath).Ok();
        Assert.Equal("failed", Str(failed["status"]));
        Assert.Equal("key_rejected", Str(failed["error_code"]));
        Assert.Equal("writing", Str(failed["stage"]));
        Assert.Contains("Meetings and AI", Str(failed["error"]));
        var heard = _outside.Count("/speech-to-text");
        _outside.ChatStatus = 200;
        Assert.Equal("queued", Str((await admin.Post($"{basePath}/retry").Ok())["status"]));
        await Run();
        Assert.Equal("ready", Str((await admin.Get(basePath).Ok())["status"]));
        Assert.Equal(heard, _outside.Count("/speech-to-text"));
    }

    [Fact]
    public async Task UnreadableAnswerAndBadAudio()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        // Not JSON, then JSON with a part missing: neither is believed.
        _outside.ChatAnswers.AddRange(["I cannot do that", """{"summary": "", "decisions": []}"""]);
        var first = await Upload(admin, FakeOutside.Tone(5), language: "en-IN");
        await Run();
        var result = await admin.Get($"/projects/MKT/meetings/{first}").Ok();
        Assert.Equal("failed", Str(result["status"]));
        Assert.Equal("bad_output", Str(result["error_code"]));
        Assert.Equal(2, (int)result["usage"]!["ai_calls"]!);
        var broken = await Upload(admin, [.. "RIFF"u8, .. new byte[2000]]);
        await Run();
        result = await admin.Get($"/projects/MKT/meetings/{broken}").Ok();
        Assert.Equal("failed", Str(result["status"]));
        Assert.Contains(Str(result["error_code"]), new[] { "bad_audio", "no_speech" });
    }

    [Fact]
    public async Task SpeechFailures()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        _outside.SpeechStatus = 403;
        var rejected = await Upload(admin, FakeOutside.Tone(5));
        await Run();
        Assert.Equal("key_rejected", Str((await admin.Get($"/projects/MKT/meetings/{rejected}").Ok())["error_code"]));
        _outside.SpeechStatus = 200;
        _outside.Heard = "";
        var silent = await Upload(admin, FakeOutside.Tone(5));
        await Run();
        Assert.Equal("no_speech", Str((await admin.Get($"/projects/MKT/meetings/{silent}").Ok())["error_code"]));
    }

    [Fact]
    public async Task PiecesThatKeepFailingStopTheMeeting()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(120));
        // The speech service is down: every attempt fails the same way.
        _outside.SpeechStatus = 500;
        OutsideHttp.NoPauses = true;
        await Run(times: 6);
        var meeting = await Stored(meetingId);
        Assert.Equal("failed", meeting.Status);
        Assert.Equal("partial", meeting.ErrorCode);
        await using (var db = Env.Db())
        {
            var pieces = await db.MeetingPieces.Where(p => p.MeetingId == meeting.Id).ToListAsync(TestContext.Current.CancellationToken);
            Assert.NotEmpty(pieces);
            Assert.All(pieces, p => Assert.Equal("failed", p.Status));
            Assert.All(pieces, p => Assert.Equal(3, p.Attempts));
        }
        _outside.SpeechStatus = 200;
        await admin.Post($"/projects/MKT/meetings/{meetingId}/retry").Ok();
        await Run();
        Assert.Equal("ready", (await Stored(meetingId)).Status);
    }

    [Fact]
    public async Task ACrashedStepIsTriedAgainAndThenReported()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(5), language: "en-IN");
        MeetingJobs.AudioStep = (_, _, _) => throw new InvalidOperationException("disk on fire");
        Assert.True(await MeetingJobs.RunSliceAsync(Env.Settings, _log));
        var meeting = await Stored(meetingId);
        Assert.Equal("processing", meeting.Status);
        Assert.Null(meeting.HeartbeatAt);
        Assert.Equal(1, meeting.Attempts);
        await MeetingJobs.RunSliceAsync(Env.Settings, _log);
        await MeetingJobs.RunSliceAsync(Env.Settings, _log);
        var failed = await Stored(meetingId);
        Assert.Equal("failed", failed.Status);
        Assert.Equal("internal", failed.ErrorCode);
        Assert.False(await MeetingJobs.RunSliceAsync(Env.Settings, _log));
    }

    [Fact]
    public async Task DeleteAndAudioCleanUp()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var kept = Guid.Parse(await Upload(admin, FakeOutside.Tone(5), language: "en-IN"));
        var gone = Guid.Parse(await Upload(admin, FakeOutside.Tone(5), language: "en-IN"));
        await Run();
        Assert.True(File.Exists(Meetings.MasterPath(Env.Settings, kept)));
        await admin.Delete($"/projects/MKT/meetings/{gone}").Expect(HttpStatusCode.NoContent);
        Assert.False(Directory.Exists(Meetings.Folder(Env.Settings, gone)));
        await admin.Get($"/projects/MKT/meetings/{gone}").Expect(HttpStatusCode.NotFound);
        var stray = Path.Combine(Env.Settings.MeetingsDir, Guid.NewGuid().ToString());
        Directory.CreateDirectory(stray);
        var abandoned = await NewMeeting(admin);
        await using (var db = Env.Db())
            Assert.Equal(0, await MeetingJobs.SweepAudioAsync(db, Env.Settings));
        Assert.False(Directory.Exists(stray));
        Assert.True(File.Exists(Meetings.MasterPath(Env.Settings, kept)));
        await using (var db = Env.Db())
            Assert.Equal(2, await MeetingJobs.SweepAudioAsync(db, Env.Settings, DateTime.UtcNow.AddDays(15)));
        Assert.False(Directory.Exists(Meetings.Folder(Env.Settings, kept)));
        await admin.Get($"/projects/MKT/meetings/{Str(abandoned["id"])}").Expect(HttpStatusCode.NotFound);
        Assert.False((bool)(await admin.Get($"/projects/MKT/meetings/{kept}").Ok())["audio_available"]!);
        await admin.Get($"/projects/MKT/meetings/{kept}/audio").Expect(HttpStatusCode.Gone);
        await using var check = Env.Db();
        Assert.Contains("meeting.deleted", await check.AuditEvents.Select(e => e.Action).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheDailyTaskSweepsRecordings()
    {
        Assert.Contains(Tasks.All, t => t.Name == "sweep_meeting_audio");
        var stray = Path.Combine(Env.Settings.MeetingsDir, Guid.NewGuid().ToString());
        Directory.CreateDirectory(stray);
        await using var db = Env.Db();
        Assert.Equal("""{"deleted":0}""", (await MeetingJobs.SweepMeetingAudioAsync(db, Env.Settings)).ToJsonString());
        Assert.False(Directory.Exists(stray));
    }

    // --- AI drafting on a task -----------------------------------------------------------

    [Fact]
    public async Task DraftADescriptionAndSubTasks()
    {
        var team = await MakeTeam();
        var admin = team.Admin;
        var created = await admin.Post("/projects/MKT/issues", new { title = "Plan the launch event", task_list_id = team.Launch.Id })
            .Ok(HttpStatusCode.Created);
        var key = Str(created["key"]);
        var off = await admin.Post($"/issues/{key}/ai/description").Expect(HttpStatusCode.Conflict);
        Assert.Equal("feature_off", await off.ErrorCode());
        var asha = await SignedIn(team.Asha);
        await asha.Post($"/issues/{key}/ai/description").Expect(HttpStatusCode.Forbidden);

        await admin.Put("/admin/integrations/ai", new { provider = "xai", model = "grok", api_key = AiKey }).Ok();
        _outside.ChatAnswers.AddRange(["## Goal\nHold the event.", """{"subtasks": ["Book the hall", "book the hall", " ", "Invite the press"]}"""]);
        var drafted = await admin.Post($"/issues/{key}/ai/description").Ok();
        Assert.Equal("""{"text":"## Goal\nHold the event."}""", drafted.ToJsonString());
        var sent = Str(_outside.Calls[^1].Json["messages"]![1]!["content"])!;
        Assert.Contains("Title: Plan the launch event", sent);
        Assert.Contains("Task list: Launch", sent);
        Assert.Equal("api.x.ai", _outside.Calls[^1].Url.Host);
        var suggested = await admin.Post($"/issues/{key}/ai/subtasks").Ok();
        Assert.Equal("""{"items":["Book the hall","Invite the press"]}""", suggested.ToJsonString());
        // Nothing was saved on the task.
        Assert.Equal("", Str((await admin.Get($"/issues/{key}").Ok())["description_md"]));
        await using (var db = Env.Db())
        {
            var purposes = await db.AiUsages.Select(u => u.Purpose).Distinct().ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(["draft_description", "draft_subtasks"], purposes.Order());
        }

        _outside.ChatAnswers.AddRange(["not json", ""]);
        Assert.Equal("provider_error", await (await admin.Post($"/issues/{key}/ai/subtasks")).ErrorCode());
        Assert.Equal("provider_error", await (await admin.Post($"/issues/{key}/ai/description")).ErrorCode());
        _outside.ChatStatus = 404;
        var wrong = await admin.Post($"/issues/{key}/ai/description").Expect(HttpStatusCode.BadGateway);
        Assert.Equal("""{"reason":"bad_model"}""", (await wrong.Json())["error"]!["details"]!.ToJsonString());
        _outside.ChatStatus = 200;
        await admin.Put("/admin/integrations/limits", new { daily_drafts = 4 }).Ok();
        var capped = await admin.Post($"/issues/{key}/ai/description").Expect(HttpStatusCode.TooManyRequests);
        Assert.Equal("ai_limit", await capped.ErrorCode());
    }
}
