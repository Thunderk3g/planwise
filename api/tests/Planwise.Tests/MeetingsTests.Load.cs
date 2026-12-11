using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planwise.Core;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// Meetings under load (tests/test_meetings.py): the parts of a recording have their own
/// limit and hold no database connection while they arrive, the list leaves the long texts in
/// the database, and a recording that is too long is not written out in full.
/// </summary>
public partial class MeetingsTests
{
    [Fact]
    public async Task PartsDoNotUseUpTheWriteLimit()
    {
        // A long recording is hundreds of parts: they have their own limit, and other changes
        // by the same person still go through while it uploads.
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = Str((await NewMeeting(admin))["id"])!;
        // Three ordinary writes so far (two keys saved, the meeting created); allow two more.
        var limiter = App.Services.GetRequiredService<RateLimiter>();
        limiter.WriteLimit = 5;
        limiter.RecordingPartLimit = 4;
        var audio = FakeOutside.Tone(2);
        for (var seq = 0; seq < 4; seq++)
            await SendPart(admin, meetingId, seq, audio[(seq * 1000)..((seq + 1) * 1000)]).Expect(HttpStatusCode.OK);
        // Four parts later the ordinary limit is untouched ...
        await admin.Post("/auth/activity").Expect(HttpStatusCode.OK);
        await admin.Post("/auth/activity").Expect(HttpStatusCode.OK);
        await admin.Post("/auth/activity").Expect((HttpStatusCode)429);
        // ... and the parts have a ceiling of their own, with the time to wait.
        var held = await SendPart(admin, meetingId, 4, audio[4000..5000]);
        Assert.Equal((HttpStatusCode)429, held.StatusCode);
        Assert.Equal("rate_limited", await held.ErrorCode());
        Assert.InRange(int.Parse(held.Headers.GetValues("Retry-After").Single()), 1, 60);
        // Only POST .../parts/{seq} is counted apart: finishing is an ordinary write.
        await admin.Post($"/projects/MKT/meetings/{meetingId}/finish").Expect((HttpStatusCode)429);
        // The parts are counted under their own key, the one the Python release uses.
        var (options, number) = RateLimiter.ParseUrl(TestEnv.ValkeyUrl);
        await using var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(options);
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        var adminId = (await Stored(meetingId)).CreatedBy;
        var counted = new[] { minute - 1, minute }
            .Sum(m => (long?)valkey.GetDatabase(number).StringGet($"rl:part:{adminId}:{m}") ?? 0);
        Assert.Equal(5, counted);
    }

    [Fact]
    public async Task NoDatabaseConnectionIsHeldWhileAPartArrives()
    {
        var held = new List<int>();
        var app = AppWith(services: Probes.HeldWhileReceiving(held, path => path.Contains("/parts/")));
        var admin = (await MakeTeam(app)).Admin;
        await SetUp(admin);
        var meetingId = Str((await NewMeeting(admin))["id"])!;
        var answer = await SendPart(admin, meetingId, 0, FakeOutside.Tone(1)).Ok();
        Assert.Equal("""{"next_seq":1}""", answer.ToJsonString());
        Assert.NotEmpty(held); // the body was read ...
        Assert.All(held, count => Assert.Equal(0, count)); // ... with no connection in use
        Assert.Equal(1, (await Stored(meetingId)).NextSeq);
    }

    [Fact]
    public async Task TheLightViewForPollingIsWhatTheListShows()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(65), heldOn: "2026-12-08");
        await Run();
        var detail = await admin.Get($"/projects/MKT/meetings/{meetingId}").Ok();
        // The light view for polling: what the list shows, none of the long text.
        var light = await admin.Get($"/projects/MKT/meetings/{meetingId}?view=status").Ok();
        var listed = (await admin.Get("/projects/MKT/meetings").Ok())["meetings"]![0]!;
        Assert.Equal(listed.ToJsonString(), light.ToJsonString());
        Assert.Equal("ready", Str(light["status"]));
        Assert.Equal(2, (int)light["open_proposals"]!);
        foreach (var field in new[] { "transcript", "transcript_clean", "minutes_html", "proposals", "decisions", "usage" })
            Assert.False(light.AsObject().ContainsKey(field), field);
        var full = await admin.Get($"/projects/MKT/meetings/{meetingId}?view=full").Ok();
        Assert.Equal(detail.ToJsonString(), full.ToJsonString());
        var badView = await admin.Get($"/projects/MKT/meetings/{meetingId}?view=all");
        Assert.Equal((HttpStatusCode)422, badView.StatusCode);
        var problem = (await badView.Json())["error"]!["details"]!["fields"]![0]!;
        Assert.Equal("view", Str(problem["field"]));
        Assert.Equal("Input should be 'full' or 'status'", Str(problem["problem"]));
        // Who may not read the meeting learns nothing from a view either.
        await admin.Get($"/projects/MKT/meetings/{Guid.NewGuid()}?view=status").Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheListLeavesTheLongTextsInTheDatabase()
    {
        var statements = new StatementLog();
        var app = AppWith(services: statements.Install);
        var admin = (await MakeTeam(app)).Admin;
        await SetUp(admin);
        JsonNode done, correcting;
        {
            var body = new JsonObject { ["title"] = "Done", ["language"] = "ne-IN", ["source"] = "upload", ["consent"] = true };
            done = await admin.Post("/projects/MKT/meetings", body).Ok(HttpStatusCode.Created);
            body = new JsonObject { ["title"] = "Half way", ["language"] = "ne-IN", ["source"] = "upload", ["consent"] = true };
            correcting = await admin.Post("/projects/MKT/meetings", body).Ok(HttpStatusCode.Created);
        }
        await using (var db = Env.Db())
        {
            var doneId = Guid.Parse(Str(done["id"])!);
            var correctingId = Guid.Parse(Str(correcting["id"])!);
            var x = new string('x', 200_000);
            var y = new string('y', 200_000);
            await db.Database.ExecuteSqlAsync(
                $"UPDATE meetings SET status = 'ready', transcript = {x}, transcript_clean = {y} WHERE id = {doneId}",
                TestContext.Current.CancellationToken);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE meetings SET status = 'processing', stage = 'correcting', pieces_total = 40, clean_parts = '["a"]'::jsonb
                 WHERE id = {correctingId}
                """, TestContext.Current.CancellationToken);
        }

        statements.Clear();
        var listed = (await admin.Get("/projects/MKT/meetings").Ok())["meetings"]!.AsArray();
        var sent = statements.Statements;
        var progress = listed.ToDictionary(m => Str(m!["title"])!, m => (int)m!["progress"]!);
        Assert.Equal(new Dictionary<string, int> { ["Done"] = 100, ["Half way"] = 75 }, progress);
        var lists = sent.Where(s => s.Contains("FROM meetings") && s.Contains("ORDER BY")).ToList();
        Assert.Single(lists);
        foreach (var column in new[] { "transcript", "transcript_clean", "minutes_md", "decisions", "clean_parts", "usage" })
            Assert.DoesNotContain($"m.{column}", lists[0]);
        // No statement of the list reads a long text (the corrected parts are only counted).
        Assert.DoesNotContain(sent, s => s.Contains("m.transcript") || s.Contains("m.minutes_md") || s.Contains("SELECT *"));
        // One meeting's page still has them.
        var detail = await admin.Get($"/projects/MKT/meetings/{Str(done["id"])}").Ok();
        Assert.Equal(200_000, Str(detail["transcript"])!.Length);
        Assert.Equal(75, (int)(await admin.Get($"/projects/MKT/meetings/{Str(correcting["id"])}?view=status").Ok())["progress"]!);
    }

    [Fact]
    public async Task ARecordingThatIsTooLongIsNotWrittenOutInFull()
    {
        // A small file can hold days of sound. Conversion stops one piece past the limit, the
        // person is told, and the pieces do not stay on the disk.
        var scratch = Path.Combine(Env.Settings.MeetingsDir, "scratch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(scratch, "parts"));
        await File.WriteAllBytesAsync(Path.Combine(scratch, "parts", "00000.part"), FakeOutside.Tone(100), TestContext.Current.CancellationToken);
        await MeetingJobs.ConvertAsync(Env.Settings, _log, scratch, () => Task.CompletedTask, 30);
        var written = Directory.GetFiles(Path.Combine(scratch, "pieces"), "p_*.wav").Sum(MeetingJobs.WavSeconds);
        Assert.True(written > 30 && written <= 30 + Meetings.PieceSeconds + 1, $"{written} seconds written");
        Directory.Delete(scratch, recursive: true);

        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(100));
        var brief = Env.Settings with { MeetingMaxSeconds = 30 };
        Assert.True(await MeetingJobs.RunSliceAsync(brief, _log));
        var result = await admin.Get($"/projects/MKT/meetings/{meetingId}").Ok();
        Assert.Equal(("failed", "too_long"), (Str(result["status"]), Str(result["error_code"])));
        Assert.False(Directory.Exists(Meetings.Folder(Env.Settings, Guid.Parse(meetingId))));
        // "Try again" on it answers that the recording is gone.
        await admin.Post($"/projects/MKT/meetings/{meetingId}/retry").Expect(HttpStatusCode.OK);
        Assert.True(await MeetingJobs.RunSliceAsync(brief, _log));
        result = await admin.Get($"/projects/MKT/meetings/{meetingId}?view=status").Ok();
        Assert.Equal(("failed", "no_audio"), (Str(result["status"]), Str(result["error_code"])));
    }

    [Fact]
    public async Task ASilentRecordingLeavesNoFilesBehind()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(1));
        Assert.True(await MeetingJobs.RunSliceAsync(Env.Settings, _log));
        var result = await admin.Get($"/projects/MKT/meetings/{meetingId}").Ok();
        Assert.Equal(("failed", "no_speech"), (Str(result["status"]), Str(result["error_code"])));
        Assert.False(Directory.Exists(Meetings.Folder(Env.Settings, Guid.Parse(meetingId))));
    }

    [Fact]
    public async Task AMeetingDeletedWhileAStepRunsEndsQuietly()
    {
        var admin = (await MakeTeam()).Admin;
        await SetUp(admin);
        var meetingId = await Upload(admin, FakeOutside.Tone(5));
        var answers = new List<int>();
        MeetingJobs.AudioStep = async (_, _, _) =>
        {
            answers.Add((int)(await admin.Delete($"/projects/MKT/meetings/{meetingId}")).StatusCode);
            throw new InvalidOperationException("the files went away");
        };
        Assert.True(await MeetingJobs.RunSliceAsync(Env.Settings, _log));
        Assert.Equal([204], answers);
        Assert.False(await MeetingJobs.RunSliceAsync(Env.Settings, _log));
    }
}
