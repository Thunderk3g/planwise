using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;
using Markdig;

namespace Planwise.Core;

/// <summary>
/// Markdown: stored as source, rendered on read and sanitised (architecture.md 4.5, D13).
///
/// - Markdig with raw HTML off, then HtmlSanitizer with a short allowlist.
/// - Mentions are stored as <c>@[Name](user:&lt;uuid&gt;)</c>; the current display name is shown.
/// - Files are stored as <c>attachment:&lt;uuid&gt;</c> and point at the authenticated download
///   route. <c>&lt;img&gt;</c> is allowed only for that path.
/// - Links get rel="noopener noreferrer nofollow".
/// </summary>
public static partial class Markdown
{
    public const int RendererVersion = 1;
    public const string AttachmentPath = "/api/v1/attachments/";
    /// <summary>Requesters fetch ticket files through the portal route instead.</summary>
    public const string PortalAttachmentPath = "/api/v1/portal/attachments/";

    [GeneratedRegex(@"@\[([^\]\n]{1,80})\]\(user:([0-9a-fA-F-]{36})\)")]
    private static partial Regex MentionRe();
    [GeneratedRegex(@"attachment:([0-9a-fA-F-]{36})")]
    private static partial Regex AttachmentRe();
    [GeneratedRegex(@"@<a href=""user:([0-9a-fA-F-]{36})"">(.*?)</a>")]
    private static partial Regex MentionLinkRe();
    [GeneratedRegex(@"<span class=""mention"" data-user-id=""([0-9a-f-]{36})"">[^<]*</span>")]
    private static partial Regex MentionSpanRe();
    [GeneratedRegex(@"(src|href)=""attachment:([0-9a-fA-F-]{36})""")]
    private static partial Regex AttachmentAttrRe();
    [GeneratedRegex(@"<li>(<(?:p|h[1-6])>)")]
    private static partial Regex ListItemBlockRe();
    [GeneratedRegex(@"^[0-9a-f-]{36}$")]
    private static partial Regex UserIdRe();

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    private static readonly HashSet<string> Tags =
    [
        "p", "br", "strong", "em", "del", "s", "code", "pre", "blockquote", "ul", "ol", "li",
        "h1", "h2", "h3", "h4", "h5", "h6", "hr", "a", "img", "table", "thead", "tbody", "tr",
        "th", "td", "span",
    ];

    private static readonly Dictionary<string, HashSet<string>> Attributes = new()
    {
        ["a"] = ["href", "title"],
        ["img"] = ["src", "alt", "title"],
        ["span"] = ["data-user-id", "class"],
        ["ol"] = ["start"],
    };

    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private const int CacheSize = 2048;

    /// <summary>
    /// Longer texts are rendered every time. Cached, 2,048 of them at the 200,000 characters
    /// the preview accepts would hold over a gigabyte in the API process.
    /// </summary>
    public const int CacheMaxChars = 8_000;

    /// <summary>Whether the rendered form of this text is kept (tests).</summary>
    internal static bool IsCached(string source) => Cache.ContainsKey(source);

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(Tags);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(Attributes.Values.SelectMany(a => a));
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedAtRules.Clear();
        sanitizer.AllowedClasses.Clear();
        sanitizer.AllowedClasses.Add("mention");
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);
        sanitizer.UriAttributes.Clear();
        sanitizer.UriAttributes.UnionWith(["href", "src"]);
        sanitizer.KeepChildNodes = true;
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement element) return;
            var tag = element.LocalName;
            var allowed = Attributes.GetValueOrDefault(tag) ?? [];
            foreach (var attr in element.Attributes.ToList())
            {
                if (!allowed.Contains(attr.Name)) element.RemoveAttribute(attr.Name);
            }
            if (tag == "img")
            {
                var src = element.GetAttribute("src");
                // Images from anywhere else are dropped (no tracking pixels).
                if (src is null || !(src.StartsWith(AttachmentPath, StringComparison.Ordinal) || src.StartsWith(PortalAttachmentPath, StringComparison.Ordinal)))
                    element.Remove();
            }
            else if (tag == "span")
            {
                var id = element.GetAttribute("data-user-id");
                if (id is not null && !UserIdRe().IsMatch(id)) element.RemoveAttribute("data-user-id");
                if (element.GetAttribute("class") is { } cls && cls != "mention") element.RemoveAttribute("class");
            }
            else if (tag == "a" && element.HasAttribute("href"))
            {
                element.SetAttribute("rel", "noopener noreferrer nofollow");
            }
        };
        return sanitizer;
    }

    [ThreadStatic] private static HtmlSanitizer? _sanitizer;

    private static string RenderCached(string source)
    {
        if (source.Length > CacheMaxChars && Text.CodePoints(source) > CacheMaxChars) return RenderNow(source);
        if (Cache.TryGetValue(source, out var cached)) return cached;
        var cleaned = RenderNow(source);
        if (Cache.Count >= CacheSize) Cache.Clear();
        Cache[source] = cleaned;
        return cleaned;
    }

    private static string RenderNow(string source)
    {
        var rendered = Markdig.Markdown.ToHtml(source, Pipeline);
        // Written as the Python API's renderer wrote it: struck-out text in <s>, and a list
        // item that starts with a paragraph or a heading opens on its own line. Raw HTML is
        // off, so these tags can only have come from the renderer.
        rendered = rendered.Replace("<del>", "<s>", StringComparison.Ordinal).Replace("</del>", "</s>", StringComparison.Ordinal);
        rendered = ListItemBlockRe().Replace(rendered, "<li>\n$1");
        rendered = AttachmentAttrRe().Replace(rendered, m => $"{m.Groups[1].Value}=\"{AttachmentPath}{m.Groups[2].Value.ToLowerInvariant()}/content\"");
        rendered = MentionLinkRe().Replace(rendered, m => $"<span class=\"mention\" data-user-id=\"{m.Groups[1].Value.ToLowerInvariant()}\">@{m.Groups[2].Value}</span>");
        _sanitizer ??= CreateSanitizer();
        // The rendered HTML ends with one line break, as every block the renderer writes does.
        var cleaned = _sanitizer.Sanitize(rendered).Trim();
        if (cleaned.Length > 0) cleaned += "\n";
        return cleaned;
    }

    /// <summary>Safe HTML for Markdown <paramref name="source"/>, with mentions showing current display names.</summary>
    public static string Render(string source, IReadOnlyDictionary<Guid, string>? names = null, bool portal = false)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        var rendered = RenderCached(source);
        if (portal) rendered = rendered.Replace($"\"{AttachmentPath}", $"\"{PortalAttachmentPath}", StringComparison.Ordinal);
        if (names is null || names.Count == 0) return rendered;
        return MentionSpanRe().Replace(rendered, m =>
        {
            var userId = Guid.Parse(m.Groups[1].Value);
            if (!names.TryGetValue(userId, out var label)) return m.Value;
            return $"<span class=\"mention\" data-user-id=\"{userId}\">@{WebUtility.HtmlEncode(label).Replace("&#39;", "'").Replace("&quot;", "\"")}</span>";
        });
    }

    /// <summary>
    /// Text from an AI model made safe to store as a task or minutes: no mention tokens (they
    /// would notify people) and no attachment references (they would claim someone's upload).
    /// </summary>
    public static string PlainText(string? value) =>
        AttachmentRe().Replace(MentionRe().Replace(value ?? "", m => m.Groups[1].Value), "");

    public static HashSet<Guid> MentionedUserIds(string? source)
    {
        var found = new HashSet<Guid>();
        foreach (Match match in MentionRe().Matches(source ?? ""))
            if (Guid.TryParse(match.Groups[2].Value, out var id)) found.Add(id);
        return found;
    }

    public static HashSet<Guid> AttachmentIds(string? source)
    {
        var found = new HashSet<Guid>();
        foreach (Match match in AttachmentRe().Matches(source ?? ""))
            if (Guid.TryParse(match.Groups[1].Value, out var id)) found.Add(id);
        return found;
    }
}
