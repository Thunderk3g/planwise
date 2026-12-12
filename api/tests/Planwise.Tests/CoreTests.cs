using System.Net;
using System.Text.RegularExpressions;
using Planwise.Core;
using Planwise.Tests.Support;

namespace Planwise.Tests;

public class RankTests
{
    [Fact]
    public void KeysSortBetweenTheirNeighbours()
    {
        var a = Rank.KeyBetween(null, null);
        var b = Rank.KeyBetween(a, null);
        var mid = Rank.KeyBetween(a, b);
        Assert.True(string.CompareOrdinal(a, mid) < 0 && string.CompareOrdinal(mid, b) < 0);
        var before = Rank.KeyBetween(null, a);
        Assert.True(string.CompareOrdinal(before, a) < 0);
    }

    [Fact]
    public void KeysAfterAreIncreasing()
    {
        var keys = Rank.KeysAfter(null, 50);
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), keys);
        Assert.Equal(50, keys.Distinct().Count());
    }

    [Fact]
    public void RepeatedInsertsAtTheFrontStayOrdered()
    {
        string? first = null;
        var all = new List<string>();
        for (var i = 0; i < 200; i++)
        {
            first = Rank.KeyBetween(null, first);
            all.Insert(0, first);
        }
        Assert.Equal(all.OrderBy(k => k, StringComparer.Ordinal), all);
    }
}

public class MarkdownTests
{
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("[click](javascript:alert(1))")]
    [InlineData("[click](JaVaScRiPt:alert(1))")]
    [InlineData("<a href=\"https://evil.example\" onclick=\"x()\">hi</a>")]
    [InlineData("![x](https://tracker.example/pixel.png)")]
    [InlineData("<iframe src='https://evil.example'></iframe>")]
    [InlineData("[data](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("<svg onload=alert(1)>")]
    public void DangerousMarkupIsNeutralised(string source)
    {
        string[] allowed = ["p", "a", "br", "img", "span", "code", "pre", "strong", "em"];
        foreach (Match tag in Regex.Matches(Markdown.Render(source), "<[a-zA-Z][^>]*>"))
        {
            var name = Regex.Match(tag.Value, "<([a-zA-Z0-9]+)").Groups[1].Value.ToLowerInvariant();
            Assert.Contains(name, allowed);
            Assert.DoesNotMatch(new Regex(@"\son\w+\s*=", RegexOptions.IgnoreCase), tag.Value);
            Assert.DoesNotContain("javascript:", tag.Value.ToLowerInvariant());
            Assert.DoesNotContain("data:", tag.Value.ToLowerInvariant());
            if (name == "img") Assert.Contains("src=\"/api/v1/attachments/", tag.Value);
        }
    }

    [Fact]
    public void OnlyShortTextsAreKeptInTheRenderCache()
    {
        // Texts no other test renders: the cache is shared by everything running now.
        var mark = Guid.NewGuid().ToString("N");
        var brief = $"**short** text {mark}";
        var lengthy = string.Concat(Enumerable.Repeat($"long text {mark} ", 400));
        Assert.True(lengthy.Length > Markdown.CacheMaxChars);
        Assert.Equal($"<p><strong>short</strong> text {mark}</p>\n", Markdown.Render(brief));
        Assert.True(Markdown.IsCached(brief));
        Assert.Same(Markdown.Render(brief), Markdown.Render(brief)); // the kept answer, not a new one
        var first = Markdown.Render(lengthy);
        Assert.Equal(first, Markdown.Render(lengthy));
        Assert.NotSame(first, Markdown.Render(lengthy)); // rendered again each time
        Assert.False(Markdown.IsCached(lengthy));
        // A text of exactly the limit is still kept; one character more is not.
        var atLimit = mark + new string('a', Markdown.CacheMaxChars - mark.Length);
        Markdown.Render(atLimit);
        Markdown.Render(atLimit + "a");
        Assert.True(Markdown.IsCached(atLimit));
        Assert.False(Markdown.IsCached(atLimit + "a"));
    }

    [Fact]
    public void LinksAreSafeAndPlainUrlsBecomeLinks()
    {
        var html = Markdown.Render("See https://example.com/page and [docs](https://example.org)");
        Assert.Contains("href=\"https://example.com/page\"", html);
        Assert.Equal(2, Regex.Matches(html, "rel=\"noopener noreferrer nofollow\"").Count);
    }

    [Fact]
    public void AttachmentsPointAtTheDownloadRoute()
    {
        var id = Guid.NewGuid();
        var html = Markdown.Render($"![screenshot](attachment:{id}) and [the brief](attachment:{id})");
        Assert.Contains($"src=\"/api/v1/attachments/{id}/content\"", html);
        Assert.Contains($"href=\"/api/v1/attachments/{id}/content\"", html);
        Assert.Equal([id], Markdown.AttachmentIds($"x attachment:{id} y"));
    }

    [Fact]
    public void PortalRenderingUsesThePortalDownloadRoute()
    {
        var id = Guid.NewGuid();
        var html = Markdown.Render($"![s](attachment:{id})", portal: true);
        Assert.Contains($"src=\"/api/v1/portal/attachments/{id}/content\"", html);
    }

    [Fact]
    public void MentionsShowCurrentNamesAndAreEscaped()
    {
        var user = Guid.NewGuid();
        var source = $"Hi @[Old Name](user:{user})!";
        Assert.Equal([user], Markdown.MentionedUserIds(source));
        var html = Markdown.Render(source, new Dictionary<Guid, string> { [user] = "<b>New</b> Name" });
        Assert.Contains($"data-user-id=\"{user}\"", html);
        Assert.Contains("@&lt;b&gt;New&lt;/b&gt; Name", html);
    }

    [Fact]
    public void LineBreaksTablesAndDevanagari()
    {
        var html = Markdown.Render("पहिलो लाइन\nदोस्रो\n\n| a | b |\n|---|---|\n| १ | २ |");
        Assert.Contains("<br", html);
        Assert.Contains("<table>", html);
        Assert.Contains("दोस्रो", html);
    }
}

public class HealthTests(TestEnv env) : ApiTest(env)
{
    [Fact]
    public async Task HealthIsPublic()
    {
        var body = await Client().Get("/health").Ok();
        Assert.Equal("ok", body["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task HealthIs503WhenTheDatabaseIsDown()
    {
        var app = AppWith(new Dictionary<string, string?> { ["POSTGRES_PORT"] = "1" });
        var response = await Client(app).Get("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("service_unavailable", await response.ErrorCode());
    }

    [Fact]
    public async Task UnknownRoutesNeedSignInFirst()
    {
        var response = await Client().Get("/does-not-exist");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WrongMethodOnAPublicRoute()
    {
        var response = await Client().Delete("/health");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("method_not_allowed", await response.ErrorCode());
    }
}

/// <summary>Request validation answers with the same words as the Python API (Pydantic's).</summary>
public class RequestBodyTests
{
    private static List<(string Field, string Problem)> Problems<T>(string json) where T : class
    {
        var error = Assert.Throws<AppError>(() => Planwise.Http.RequestBody.Convert<T>(System.Text.Json.Nodes.JsonNode.Parse(json)));
        Assert.Equal("validation_failed", error.Code);
        var fields = (IEnumerable<Dictionary<string, object?>>)((Dictionary<string, object?>)error.Details)["fields"]!;
        return fields.Select(f => ((string)f["field"]!, (string)f["problem"]!)).ToList();
    }

    [Fact]
    public void ProblemsAreWordedLikeThePythonRelease()
    {
        var longTitle = new string('x', 401);
        Assert.Equal([("title", "String should have at most 400 characters")],
            Problems<Planwise.Services.EventIn>($"{{\"title\":\"{longTitle}\",\"on_date\":\"2026-12-01\"}}"));
        Assert.Equal([("kind", "Input should be 'event' or 'reminder'")],
            Problems<Planwise.Services.EventIn>("{\"title\":\"x\",\"on_date\":\"2026-12-01\",\"kind\":\"party\"}"));
        Assert.Equal([("on_date", "Field required")], Problems<Planwise.Services.EventIn>("{\"title\":\"x\"}"));
        Assert.Equal([("hours", "Input should be greater than 0")], Problems<Planwise.Services.Timelogs.TimeLogIn>("{\"hours\":0}"));
        Assert.Equal([("hours", "Input should be less than or equal to 24")], Problems<Planwise.Services.Timelogs.TimeLogIn>("{\"hours\":25}"));
        Assert.Equal([("token", "String should have at least 10 characters")], Problems<Planwise.Endpoints.AuthEndpoints.TokenIn>("{\"token\":\"abc\"}"));
        Assert.Equal([("attachment_ids", "List should have at least 1 item after validation, not 0")],
            Problems<Planwise.Endpoints.CollabEndpoints.AttachIn>("{\"attachment_ids\":[]}"));
        Assert.Equal([("project_role", "Input should be 'viewer', 'member' or 'admin'")],
            Problems<Planwise.Endpoints.AdminEndpoints.InviteIn>("{\"email\":\"a@example.com\",\"project_role\":\"owner\"}"));
    }
}

public class SettingsTests
{
    private static Dictionary<string, string?> With(params (string, string)[] pairs) => pairs.ToDictionary(p => p.Item1, p => (string?)p.Item2);

    [Fact]
    public void PublicUrlFollowsTheTlsMode()
    {
        Assert.Equal("https://10.10.10.74", TestEnv.MakeSettings(With(("PLANWISE_DOMAIN", "10.10.10.74"))).PublicUrl);
        Assert.Equal("https://pw.corp:8443", TestEnv.MakeSettings(With(("PLANWISE_DOMAIN", "pw.corp"), ("PLANWISE_HTTPS_PORT", "8443"))).PublicUrl);
        var plain = TestEnv.MakeSettings(With(("PLANWISE_DOMAIN", "10.10.10.74"), ("CADDY_TLS", "off"), ("PLANWISE_HTTP_PORT", "5081")));
        Assert.True(plain.PlainHttp);
        Assert.Equal("http://10.10.10.74:5081", plain.PublicUrl);
        Assert.Equal("http://localhost", TestEnv.MakeSettings(With(("PLANWISE_DOMAIN", "localhost"), ("CADDY_TLS", "OFF"), ("PLANWISE_HTTP_PORT", "80"))).PublicUrl);
    }

    [Fact]
    public void MeetingSettingsHaveTheSameDefaultsAsThePythonRelease()
    {
        var settings = TestEnv.MakeSettings(With(("MEETINGS_DIR", ""), ("CADDY_TLS", "")));
        Assert.Equal("/data/meetings", settings.MeetingsDir);
        Assert.Equal(600L * 1024 * 1024, settings.MeetingMaxBytes);
        Assert.Equal(3 * 60 * 60, settings.MeetingMaxSeconds);
        Assert.False(settings.PlainHttp);
        Assert.Throws<InvalidOperationException>(() => TestEnv.MakeSettings(With(("PLANWISE_TZ", "Mars/Olympus"))));
    }
}

[Collection("api")]
public class MigratorTests(TestEnv env)
{
    [Fact]
    public async Task MigratingAgainAppliesNothing()
    {
        var applied = await Planwise.Data.Migrator.MigrateAsync(env.Settings.OwnerConnectionString);
        Assert.Empty(applied);
    }

    [Fact]
    public void TheFilesAreNumberedLikeTheAlembicRevisions()
    {
        Assert.Equal(
            ["0001_baseline", "0002_core_schema", "0003_demo_features", "0004_meetings_and_ai", "0005_calendar_events",
             "0006_calendar_end_time", "0007_time_log_work_times", "0008_ticketing_portal", "0009_support_operations",
             "0010_performance_indexes"],
            Planwise.Data.Migrator.Scripts().Select(s => s.Name));
    }

    private async Task<List<string>> Versions()
    {
        await using var conn = new Npgsql.NpgsqlConnection(env.Settings.OwnerConnectionString);
        await conn.OpenAsync();
        var versions = new List<string>();
        await using var reader = await new Npgsql.NpgsqlCommand("SELECT name FROM schema_migrations ORDER BY version", conn).ExecuteReaderAsync();
        while (await reader.ReadAsync()) versions.Add(reader.GetString(0));
        return versions;
    }

    private async Task Exec(string sql)
    {
        await using var conn = new Npgsql.NpgsqlConnection(env.Settings.OwnerConnectionString);
        await conn.OpenAsync();
        await new Npgsql.NpgsqlCommand(sql, conn).ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task AHelpDeskDatabaseWithTheFirstNumbersIsRenumbered()
    {
        var before = await Versions();
        try
        {
            // As the first help desk release left it: the help desk files were 0004 and 0005.
            await Exec("""
                DELETE FROM schema_migrations WHERE version > '0003';
                INSERT INTO schema_migrations (version, name, checksum) VALUES
                    ('0004', '0004_ticketing_portal', 'x'), ('0005', '0005_support_operations', 'x');
                """);
            Assert.Equal(["0004", "0005", "0006", "0007", "0010"], await PendingAfterRenumbering());
        }
        finally
        {
            await Restore(before);
        }
    }

    [Fact]
    public async Task APythonHelpDeskDatabaseWithTheFirstNumbersIsAdopted()
    {
        var before = await Versions();
        try
        {
            await Exec("""
                DELETE FROM schema_migrations;
                CREATE TABLE alembic_version (version_num VARCHAR(32) NOT NULL);
                INSERT INTO alembic_version VALUES ('0005');
                """);
            // Revision 0005 with the help desk tables present: 0004 and 0005 were the help desk.
            Assert.Equal(["0004", "0005", "0006", "0007", "0010"], await PendingAfterRenumbering());
            // A Python database before and after the performance indexes.
            await Exec("DELETE FROM schema_migrations; UPDATE alembic_version SET version_num = '0009'");
            Assert.Equal(["0010"], await PendingAfterRenumbering());
            await Exec("DELETE FROM schema_migrations; UPDATE alembic_version SET version_num = '0010'");
            Assert.Empty(await PendingAfterRenumbering());
        }
        finally
        {
            await Exec("DROP TABLE IF EXISTS alembic_version");
            await Restore(before);
        }
    }

    private Task<List<string>> PendingAfterRenumbering() => Planwise.Data.Migrator.PendingAsync(env.Settings.OwnerConnectionString);

    private async Task Restore(List<string> names)
    {
        await Exec("DELETE FROM schema_migrations");
        foreach (var script in Planwise.Data.Migrator.Scripts().Where(s => names.Contains(s.Name)))
            await Exec($"INSERT INTO schema_migrations (version, name, checksum) VALUES ('{script.Version}', '{script.Name}', '{script.Checksum}')");
    }
}
