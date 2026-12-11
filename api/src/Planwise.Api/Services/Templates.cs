namespace Planwise.Services;

/// <summary>
/// Issue templates, defined in code (architecture.md 8, A16). Each template fills the
/// description with short headings and prompts. Lines a person leaves unchanged are not
/// indexed for search (architecture.md 7).
/// </summary>
public static class Templates
{
    public const string FeedbackProject = "FEED";

    public sealed record Template(string Key, string Name, string Summary, string Type, string Body, string[]? Projects = null)
    {
        public HashSet<string> Lines => Body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet();
    }

    public static readonly Template[] All =
    [
        new("request", "Request", "Ask a team for something", "task",
            "**What do you need?**\n_Describe what you'd like done._\n\n" +
            "**Why is it needed?**\n_Who benefits, or what happens if it isn't done._\n\n" +
            "**By when?**\n_Add a due date if there's a deadline._"),
        new("bug", "Bug", "Something isn't working", "bug",
            "**What happened?**\n_Describe what went wrong._\n\n" +
            "**What did you expect?**\n_What should have happened instead._\n\n" +
            "**Steps to see it**\n1. _First step_\n2. _Second step_\n\n" +
            "**Screenshots**\n_Paste or drop screenshots here._"),
        new("content", "Content task", "Write, design or publish something", "task",
            "**What is the content?**\n_Post, article, video, flyer…_\n\n" +
            "**Audience and channel**\n_Who will see it, and where._\n\n" +
            "**Key message**\n_The one thing people should remember._\n\n" +
            "**Links and files**\n_Briefs, drafts, brand assets._"),
        new("blank", "Blank", "Start from an empty page", "task", ""),
        new("use_case", "Our use case", "Something your team needs Planwise to handle", "story",
            "**Team**\n_Which team this is for._\n\n" +
            "**What we need to do**\n_Describe the work, as you do it today._\n\n" +
            "**How we'll know it works**\n_What has to be true before we switch over._",
            [FeedbackProject]),
        new("missing", "Something's missing", "Planwise can't do something you need", "task",
            "**What's missing?**\n_What you tried to do._\n\n" +
            "**How do you work around it today?**\n_Spreadsheets, chat, email…_",
            [FeedbackProject]),
    ];

    public static readonly IReadOnlyDictionary<string, Template> ByKey = All.ToDictionary(t => t.Key);

    public static List<Template> ForProject(string projectKey) =>
        All.Where(t => t.Projects is null || t.Projects.Contains(projectKey)).ToList();

    /// <summary>The description without template lines that were left as they are.</summary>
    public static string StripUnchanged(string? templateKey, string description)
    {
        if (templateKey is null || !ByKey.TryGetValue(templateKey, out var template) || template.Body.Length == 0)
            return description;
        var lines = template.Lines;
        return string.Join("\n", description.Split('\n').Where(line => !lines.Contains(line.Trim())));
    }
}
