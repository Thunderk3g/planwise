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

[Collection("api")]
public class MigratorTests(TestEnv env)
{
    [Fact]
    public async Task MigratingAgainAppliesNothing()
    {
        var applied = await Planwise.Data.Migrator.MigrateAsync(env.Settings.OwnerConnectionString);
        Assert.Empty(applied);
    }
}
