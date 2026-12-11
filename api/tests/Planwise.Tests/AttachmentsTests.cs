// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Uploads and downloads (test_attachments.py).</summary>
public class AttachmentsTests(TestEnv env) : ApiTest(env)
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0d, 0x0a, 0x1a, 0x0a, .. new byte[64]];

    private static byte[] Zip(Dictionary<string, byte[]> entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(data);
            }
        return buffer.ToArray();
    }

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    public static Task<HttpResponseMessage> Upload(Api api, byte[] content, string name, string project = "MKT")
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return api.Send(HttpMethod.Post, $"/projects/{project}/uploads", content: body,
            headers: new Dictionary<string, string> { ["X-Filename"] = Uri.EscapeDataString(name) });
    }

    private User _asha = null!;

    private async Task<(Api Asha, Api Bikash, Api Viewer)> People()
    {
        _asha = await MakeUser("asha@example.com");
        var bikash = await MakeUser("bikash@example.com");
        var viewer = await MakeUser("viewer@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [_asha] = "member", [bikash] = "member", [viewer] = "viewer" });
        return (await Env.SignInDirect(Client(), _asha), await Env.SignInDirect(Client(), bikash), await Env.SignInDirect(Client(), viewer));
    }

    public static TheoryData<string, string> Allowed => new()
    {
        { "png", "image/png" }, { "jpeg", "image/jpeg" }, { "gif", "image/gif" }, { "webp", "image/webp" },
        { "pdf", "application/pdf" }, { "txt", "text/plain" }, { "csv", "text/csv" },
        { "docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
        { "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        { "odt", "application/vnd.oasis.opendocument.text" },
    };

    private static (byte[] Content, string Name) Sample(string kind) => kind switch
    {
        "png" => (Png, "shot.png"),
        "jpeg" => ([0xff, 0xd8, 0xff, 0xe0, .. new byte[20]], "photo.jpeg"),
        "gif" => ([.. B("GIF89a"), .. new byte[20]], "a.gif"),
        "webp" => ([.. B("RIFF"), 0, 0, 0, 0, .. B("WEBPVP8 ")], "a.webp"),
        "pdf" => (B("%PDF-1.7\n"), "brief.pdf"),
        "txt" => (B("नमस्ते, plain text"), "notes.txt"),
        "csv" => (B("a,b\n1,2\n"), "sheet.csv"),
        "docx" => (Zip(new() { ["[Content_Types].xml"] = B("<x/>"), ["word/document.xml"] = B("<x/>") }), "doc.docx"),
        "xlsx" => (Zip(new() { ["[Content_Types].xml"] = B("<x/>"), ["xl/workbook.xml"] = B("<x/>") }), "book.xlsx"),
        "odt" => (Zip(new() { ["mimetype"] = B("application/vnd.oasis.opendocument.text") }), "doc.odt"),
        _ => throw new ArgumentException(kind),
    };

    [Theory]
    [MemberData(nameof(Allowed))]
    public async Task AllowedTypesAreDetectedFromContent(string kind, string mime)
    {
        var (asha, _, _) = await People();
        var (content, name) = Sample(kind);
        var body = await Upload(asha, content, name).Ok(HttpStatusCode.Created);
        Assert.Equal(mime, (string?)body["mime_type"]);
        Assert.Equal("staged", (string?)body["state"]);
    }

    [Fact]
    public async Task OtherTypesAreRefused()
    {
        var (asha, _, _) = await People();
        var samples = new (byte[], string)[]
        {
            (B("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"), "pic.png"),
            (B("<!DOCTYPE html><html><script>x</script>"), "notes.txt"),
            ([.. B("MZ"), 0x90, 0x00, 0x03, .. new byte[50]], "setup.exe"),
            (Zip(new() { ["payload.js"] = B("x") }), "archive.zip"),
            ([0, 0, 0, 0x18, .. B("ftypmp42")], "video.mp4"),
            ([], "empty.txt"),
        };
        foreach (var (content, name) in samples)
            await Upload(asha, content, name).Expect(HttpStatusCode.UnsupportedMediaType);
    }

    [Fact]
    public async Task NamesAreKeptButTheExtensionFollowsTheContent()
    {
        var (asha, _, _) = await People();
        Assert.Equal("report.png", (string?)(await Upload(asha, Png, "report.pdf").Ok(HttpStatusCode.Created))["filename"]);
        Assert.Equal("स्क्रिनसट.png", (string?)(await Upload(asha, Png, "स्क्रिनसट.png").Ok(HttpStatusCode.Created))["filename"]);
    }

    [Fact]
    public async Task StagedFilesArePrivateUntilClaimedByADescription()
    {
        var (asha, bikash, viewer) = await People();
        var staged = await Upload(asha, Png, "shot.png").Ok(HttpStatusCode.Created);
        var id = (string)staged["id"]!;
        await asha.Get($"/attachments/{id}/content").Expect(HttpStatusCode.OK);
        await bikash.Get($"/attachments/{id}/content").Expect(HttpStatusCode.NotFound);
        var issue = await asha.Post("/projects/MKT/issues", new { title = "Bug", description_md = (string)staged["markdown"]! }).Ok(HttpStatusCode.Created);
        Assert.Contains($"src=\"/api/v1/attachments/{id}/content\"", (string)issue["description_html"]!);
        var response = await viewer.Get($"/attachments/{id}/content").Expect(HttpStatusCode.OK);
        Assert.StartsWith("attachment;", response.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Png, await response.Content.ReadAsByteArrayAsync());
        var listed = (JsonArray)await viewer.Get($"/issues/{issue["key"]}/attachments").Ok();
        Assert.Equal(["shot.png"], listed.Select(a => (string)a!["filename"]!));
        var history = (JsonArray)await asha.Get($"/issues/{issue["key"]}/history").Ok();
        Assert.Contains(history, e => (string?)e!["kind"] == "attachment_added");
    }

    [Fact]
    public async Task SomeoneElseCannotClaimMyUpload()
    {
        var (asha, bikash, _) = await People();
        var staged = await Upload(asha, Png, "shot.png").Ok(HttpStatusCode.Created);
        var issue = await bikash.Post("/projects/MKT/issues", new { title = "x" }).Ok(HttpStatusCode.Created);
        await bikash.Post($"/issues/{issue["key"]}/attachments", new { attachment_ids = new[] { (string)staged["id"]! } }).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task AttachButtonCommentsAndDeletion()
    {
        var (asha, bikash, _) = await People();
        var issue = await asha.Post("/projects/MKT/issues", new { title = "x" }).Ok(HttpStatusCode.Created);
        var staged = await Upload(asha, B("%PDF-1.4\n"), "brief.pdf").Ok(HttpStatusCode.Created);
        var id = (string)staged["id"]!;
        var attached = (JsonArray)await asha.Post($"/issues/{issue["key"]}/attachments", new { attachment_ids = new[] { id } }).Ok();
        Assert.Equal("attached", (string?)attached[0]!["state"]);
        await bikash.Delete($"/attachments/{id}").Expect(HttpStatusCode.Forbidden);
        await asha.Delete($"/attachments/{id}").Expect(HttpStatusCode.NoContent);
        await asha.Get($"/attachments/{id}/content").Expect(HttpStatusCode.Gone);
        var onComment = await Upload(bikash, Png, "c.png").Ok(HttpStatusCode.Created);
        var comment = await bikash.Post($"/issues/{issue["key"]}/comments", new { body_md = (string)onComment["markdown"]! }).Ok(HttpStatusCode.Created);
        Assert.Equal((string?)onComment["id"], (string?)comment["attachments"]![0]!["id"]);
        await bikash.Delete($"/comments/{comment["id"]}").Expect(HttpStatusCode.OK);
        await asha.Get($"/attachments/{onComment["id"]}/content").Expect(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task MissingFilesAnswer410()
    {
        var (asha, _, _) = await People();
        var staged = await Upload(asha, Png, "shot.png").Ok(HttpStatusCode.Created);
        await using (var db = Env.Db())
        {
            var row = await db.Attachments.SingleAsync(a => a.Id == Guid.Parse((string)staged["id"]!));
            File.Delete(Path.Combine(TestEnv.AttachmentsDir, row.StorageKey));
        }
        await asha.Get($"/attachments/{staged["id"]}/content").Expect(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task UploadsStopAt25Mb()
    {
        var (asha, _, _) = await People();
        byte[] big = [.. B("%PDF-1.4\n"), .. new byte[25 * 1024 * 1024]];
        await Upload(asha, big, "big.pdf").Expect(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task DailyCapAndDiskGuard()
    {
        var user = await MakeUser("asha@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [user] = "member" });
        var capped = await Env.SignInDirect(Client(AppWith(new Dictionary<string, string?> { ["UPLOAD_DAILY_CAP_BYTES"] = "10" })), user);
        await Upload(capped, Png, "a.png").Expect(HttpStatusCode.Created);
        await Upload(capped, Png, "b.png").Expect(HttpStatusCode.TooManyRequests);
        var full = await Env.SignInDirect(Client(AppWith(new Dictionary<string, string?> { ["DISK_MIN_FREE_RATIO"] = "1.0" })), user);
        await Upload(full, Png, "c.png").Expect(HttpStatusCode.InsufficientStorage);
    }

    [Fact]
    public async Task ViewersCannotUpload()
    {
        var (_, _, viewer) = await People();
        await Upload(viewer, Png, "a.png").Expect(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SweepRemovesUnclaimedUploads()
    {
        var (asha, _, _) = await People();
        var staged = await Upload(asha, Png, "old.png").Ok(HttpStatusCode.Created);
        var kept = await Upload(asha, Png, "new.png").Ok(HttpStatusCode.Created);
        await using var db = Env.Db();
        var oldId = Guid.Parse((string)staged["id"]!);
        var when = DateTime.UtcNow.AddHours(-25);
        await db.Attachments.Where(a => a.Id == oldId).ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, when));
        Assert.Equal(1, await Attachments.SweepStagedAsync(db, Env.Settings));
        Assert.Equal([Guid.Parse((string)kept["id"]!)], await db.Attachments.Select(a => a.Id).ToListAsync());
    }

    [Fact]
    public void TypeCheckReadsOnlyTheStartOfAZipEntry()
    {
        // An OpenDocument look-alike whose `mimetype` entry unpacks to 64 MB.
        var bomb = Path.Combine(Path.GetTempPath(), $"bomb-{Guid.NewGuid():N}.odt");
        try
        {
            using (var archive = ZipFile.Open(bomb, ZipArchiveMode.Create))
            {
                using var entry = archive.CreateEntry("mimetype", CompressionLevel.Optimal).Open();
                entry.Write(B("application/vnd.oasis.opendocument.text"));
                var spaces = Enumerable.Repeat((byte)' ', 1 << 20).ToArray();
                for (var i = 0; i < 64; i++) entry.Write(spaces);
            }
            Assert.True(new FileInfo(bomb).Length < 200_000);
            FileTypes.Detect(bomb, "warm-up.odt"); // what the first call loads is not what is measured
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal("application/vnd.oasis.opendocument.text", FileTypes.Detect(bomb, "bomb.odt").Mime);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated < 8 * (1 << 20), $"{allocated} bytes allocated");
        }
        finally
        {
            File.Delete(bomb);
        }
    }

    [Fact]
    public async Task NoDatabaseConnectionIsHeldWhileAFileArrives()
    {
        // A slow upload must not keep one of the pool's few connections (or leave a
        // transaction idle until Postgres ends it).
        var held = new List<int>();
        var app = AppWith(services: Probes.HeldWhileReceiving(held, path => path.EndsWith("/uploads", StringComparison.Ordinal)));
        _asha = await MakeUser("asha@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [_asha] = "member" });
        var asha = await Env.SignInDirect(Client(app), _asha);
        var uploaded = await Upload(asha, Png, "shot.png").Ok(HttpStatusCode.Created);
        Assert.NotEmpty(held); // the file was read ...
        Assert.All(held, count => Assert.Equal(0, count)); // ... with no connection in use
        // And it was stored as before.
        Assert.Equal("shot.png", (string?)uploaded["filename"]);
        await using var db = Env.Db();
        Assert.Equal(1, await db.Attachments.CountAsync(TestContext.Current.CancellationToken));
    }
}
