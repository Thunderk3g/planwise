using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Search, My Work, calendar and saved filters (architecture.md 7, M14, D11). Port of
/// app/services/search.py.
///
/// Free-text search is one SQL statement over the issues a person can see: full-text (simple
/// and english configs) OR ILIKE on the title and the indexed description (unchanged template
/// lines removed) OR trigram word-similarity on the title, ranked by the best of ts_rank and
/// word_similarity, top 50, no cursor. Typing an issue key jumps to it (any case, Devanagari
/// digits allowed).
/// </summary>
public static partial class Search
{
    public const int SearchLimit = 50;

    /// <summary>Up to this many text matches are looked up by id (see <see cref="SearchAsync"/>). Only tests set another value.</summary>
    internal static int FewMatches { get; set; } = 300;
    public const int MaxQuery = 200;

    public static async Task<Project> ProjectByKeyAsync(PlanwiseDb db, Actor actor, string key)
    {
        var wanted = key.Trim().ToUpperInvariant();
        var visible = Policy.VisibleProjectIds(db, actor);
        return await db.Projects.FirstOrDefaultAsync(p => p.Key == wanted && visible.Contains(p.Id))
            ?? throw new AppError("not_found");
    }

    public static async Task<string?> JumpTargetAsync(PlanwiseDb db, Actor actor, string query)
    {
        var parsed = Text.ParseIssueKey(query);
        if (parsed is null) return null;
        var (key, number) = parsed.Value;
        var visible = Policy.VisibleProjectIds(db, actor);
        var found = await (
            from p in db.Projects
            join i in db.Issues on p.Id equals i.ProjectId
            where p.Key == key && i.Number == number && visible.Contains(p.Id)
            select new { p.Key, i.Number }).FirstOrDefaultAsync();
        return found is null ? null : $"{found.Key}-{found.Number}";
    }

    /// <summary>One full-text hit: the issue and its score.</summary>
    public sealed class Hit
    {
        public Guid Id { get; set; }
        public double Score { get; set; }
    }

    private static string Truncate(string value, int max)
    {
        var runes = value.EnumerateRunes().ToList();
        return runes.Count <= max ? value : string.Concat(runes.Take(max).Select(r => r.ToString()));
    }

    public static async Task<Dictionary<string, object?>> SearchAsync(
        PlanwiseDb db, Actor actor, string? text, IssueFilters filters, string sort = "updated", string? cursor = null, int limit = 50)
    {
        var queryText = Truncate(Text.ForSearch(text ?? "").Trim(), MaxQuery);
        if (queryText.Length == 0)
        {
            var page = await Issues.ListIssuesAsync(db, actor, filters, sort, cursor, limit);
            page["jump"] = null;
            return page;
        }
        var jump = await JumpTargetAsync(db, actor, queryText);
        var like = $"%{Text.EscapeLike(queryText)}%";
        // First the text matches alone, which the search indexes answer in a few milliseconds.
        // When there are few, the items are then looked up by id. Asked in one statement, the
        // planner starts from the items the person may see instead: for a member of large
        // projects it walks every item of those projects and tests the text of each, about
        // 350 ms at 50,000 items even when nothing matches. A text that many items contain
        // keeps the one statement.
        var few = FewMatches;
        var matched = await db.Database.SqlQuery<Guid>($"""
            SELECT i.id AS "Value"
            FROM issues i
            WHERE i.deleted_at IS NULL
              AND (i.search_vector @@ websearch_to_tsquery('simple'::regconfig, {queryText})
               OR i.search_vector @@ websearch_to_tsquery('english'::regconfig, {queryText})
               OR i.title ILIKE {like} ESCAPE '\'
               OR i.search_body ILIKE {like} ESCAPE '\'
               OR {queryText} <% i.title)
            LIMIT {few + 1}
            """).ToListAsync();
        if (matched.Count == 0)
            return new Dictionary<string, object?> { ["items"] = new List<object>(), ["next_cursor"] = null, ["jump"] = jump };
        var ids = matched.ToArray();
        var hits = matched.Count <= few
            ? db.Database.SqlQuery<Hit>($"""
                SELECT i.id AS "Id",
                       greatest(
                           ts_rank(i.search_vector, websearch_to_tsquery('simple'::regconfig, {queryText})),
                           ts_rank(i.search_vector, websearch_to_tsquery('english'::regconfig, {queryText})),
                           word_similarity({queryText}, i.title)
                       )::double precision AS "Score"
                FROM issues i
                WHERE i.id = ANY({ids})
                """)
            : db.Database.SqlQuery<Hit>($"""
                SELECT i.id AS "Id",
                       greatest(
                           ts_rank(i.search_vector, websearch_to_tsquery('simple'::regconfig, {queryText})),
                           ts_rank(i.search_vector, websearch_to_tsquery('english'::regconfig, {queryText})),
                           word_similarity({queryText}, i.title)
                       )::double precision AS "Score"
                FROM issues i
                WHERE i.search_vector @@ websearch_to_tsquery('simple'::regconfig, {queryText})
                   OR i.search_vector @@ websearch_to_tsquery('english'::regconfig, {queryText})
                   OR i.title ILIKE {like} ESCAPE '\'
                   OR i.search_body ILIKE {like} ESCAPE '\'
                   OR {queryText} <% i.title
                """);
        var found = await (
            from i in Issues.Filtered(db, actor, filters)
            join h in hits on i.Id equals h.Id
            orderby h.Score descending, i.UpdatedAt descending
            select i).Take(SearchLimit).ToListAsync();
        return new Dictionary<string, object?>
        {
            ["items"] = await Issues.IssuesOutAsync(db, found),
            ["next_cursor"] = null,
            ["jump"] = jump,
        };
    }

    /// <summary>
    /// <paramref name="today"/> is the date in the Planwise time zone: a day that has begun here
    /// is overdue here, whatever the date still is in UTC.
    /// </summary>
    public static async Task<Dictionary<string, object?>> MyWorkAsync(PlanwiseDb db, Actor actor, DateOnly today)
    {
        var week = today.AddDays(7);
        IQueryable<Issue> Mine() => Issues.Filtered(db, actor, new IssueFilters { Assignee = "me", NotDone = true });
        var overdue = await Mine().Where(i => i.DueDate < today)
            .OrderBy(i => i.DueDate).ThenBy(i => i.Priority).Take(100).ToListAsync();
        var soon = await Mine().Where(i => i.DueDate >= today && i.DueDate <= week)
            .OrderBy(i => i.DueDate).ThenBy(i => i.Priority).Take(100).ToListAsync();
        var later = await Mine().Where(i => i.DueDate == null || i.DueDate > week)
            .OrderBy(i => i.Priority).ThenBy(i => i.DueDate == null).ThenBy(i => i.DueDate).ThenByDescending(i => i.UpdatedAt)
            .Take(100).ToListAsync();
        var reported = await Issues.Filtered(db, actor, new IssueFilters { ReporterMe = true, NotDone = true })
            .Where(i => i.AssigneeId == null || i.AssigneeId != actor.UserId)
            .OrderByDescending(i => i.UpdatedAt).Take(50).ToListAsync();
        var everything = overdue.Concat(soon).Concat(later).Concat(reported).ToList();
        var rendered = (await Issues.IssuesOutAsync(db, everything))
            .GroupBy(item => (Guid)item["id"]!).ToDictionary(g => g.Key, g => g.First());
        return new Dictionary<string, object?>
        {
            ["overdue"] = overdue.Select(i => rendered[i.Id]).ToList(),
            ["due_soon"] = soon.Select(i => rendered[i.Id]).ToList(),
            ["assigned"] = later.Select(i => rendered[i.Id]).ToList(),
            ["reported"] = reported.Select(i => rendered[i.Id]).ToList(),
        };
    }

    public static async Task<List<Dictionary<string, object?>>> CalendarAsync(PlanwiseDb db, Actor actor, DateOnly start, DateOnly end, IssueFilters filters)
    {
        if (end < start || end.DayNumber - start.DayNumber > 62)
            throw AppError.Field("to", "Show at most two months at a time.");
        filters.DueFrom = start;
        filters.DueTo = end;
        var issues = await Issues.Filtered(db, actor, filters)
            .OrderBy(i => i.DueDate)
            .ThenBy(i => db.Statuses.Where(s => s.Id == i.StatusId).Select(s => s.Position).First())
            .ThenBy(i => i.Rank)
            .Take(500).ToListAsync();
        return await Issues.IssuesOutAsync(db, issues);
    }

    // --- saved filters --------------------------------------------------------------------
    public static Dictionary<string, object?> SavedOut(SavedFilter item, Project? project) => new()
    {
        ["id"] = item.Id,
        ["name"] = item.Name,
        ["project"] = project is null ? null : new { key = project.Key, name = project.Name },
        ["query"] = item.Query,
        ["schema_version"] = item.SchemaVersion,
        ["updated_at"] = item.UpdatedAt,
    };

    public static async Task<List<Dictionary<string, object?>>> ListSavedAsync(PlanwiseDb db, Actor actor)
    {
        var rows = await (
            from s in db.SavedFilters
            join p in db.Projects on s.ProjectId equals p.Id into projects
            from p in projects.DefaultIfEmpty()
            where s.OwnerId == actor.UserId
            orderby s.Name.ToLower()
            select new { Item = s, Project = p }).ToListAsync();
        // A filter for a project the person can no longer see keeps its name but shows no project.
        var visible = (await Policy.VisibleProjectIds(db, actor).ToListAsync()).ToHashSet();
        return rows.Select(r => SavedOut(r.Item, r.Project is not null && visible.Contains(r.Project.Id) ? r.Project : null)).ToList();
    }

    private static async Task<SavedFilter> OwnAsync(PlanwiseDb db, Actor actor, Guid filterId)
    {
        var item = await db.SavedFilters.FindAsync(filterId);
        if (item is null || item.OwnerId != actor.UserId)
            throw new AppError("not_found", "We can't find that saved filter.");
        return item;
    }

    private static AppError InvalidQuery() => AppError.Field("query", "This filter isn't valid.");

    private static readonly string[] Categories = ["todo", "in_progress", "done"];
    private static readonly string[] Types = ["task", "bug", "story", "epic"];

    /// <summary>
    /// Validates a saved filter's stored shape (FilterQueryV1, schema_version 1, M20) and returns
    /// it without the default values, the way Pydantic's model_dump(exclude_defaults) did.
    /// </summary>
    public static JsonObject ValidateQuery(JsonObject query)
    {
        var output = new JsonObject();
        JsonNode? Get(string name) => query.TryGetPropertyValue(name, out var node) ? node : null;
        bool Has(string name) => query.ContainsKey(name);

        string? Str(string name, int max)
        {
            var node = Get(name);
            if (node is null) return null;
            if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String) throw InvalidQuery();
            var s = v.GetValue<string>();
            if (Text.CodePoints(s) > max) throw InvalidQuery();
            return s;
        }

        JsonArray? List(string name, int? max)
        {
            if (!Has(name)) return null;
            var node = Get(name);
            if (node is not JsonArray array) throw InvalidQuery();
            if (max is not null && array.Count > max) throw InvalidQuery();
            return array;
        }

        string? Date(string name)
        {
            if (!Has(name)) return null;
            var node = Get(name);
            if (node is null) return null;
            if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String
                || !DateOnly.TryParseExact(v.GetValue<string>(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                throw InvalidQuery();
            return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        JsonArray Guids(JsonArray array) => new(array.Select(item =>
            item is JsonValue v && v.GetValueKind() == JsonValueKind.String && Guid.TryParse(v.GetValue<string>(), out var g)
                ? (JsonNode?)JsonValue.Create(g.ToString()) : throw InvalidQuery()).ToArray());

        JsonArray Choices(JsonArray array, string[] allowed) => new(array.Select(item =>
            item is JsonValue v && v.GetValueKind() == JsonValueKind.String && allowed.Contains(v.GetValue<string>())
                ? (JsonNode?)JsonValue.Create(v.GetValue<string>()) : throw InvalidQuery()).ToArray());

        JsonArray Ints(JsonArray array) => new(array.Select(item =>
        {
            if (item is JsonValue v)
            {
                if (v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var n)) return (JsonNode?)JsonValue.Create(n);
                if (v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d) && d == Math.Floor(d)) return JsonValue.Create((long)d);
                if (v.GetValueKind() == JsonValueKind.String && long.TryParse(v.GetValue<string>().Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s))
                    return JsonValue.Create(s);
            }
            throw InvalidQuery();
        }).ToArray());

        if (Str("q", MaxQuery) is { } q) output["q"] = q;
        if (Str("project", 10) is { } project) output["project"] = project;
        if (List("status", 20) is { } status) { var st = Guids(status); if (st.Count > 0) output["status"] = st; }
        if (List("category", null) is { } category) { var c = Choices(category, Categories); if (c.Count > 0) output["category"] = c; }
        if (Str("assignee", 40) is { } assignee) output["assignee"] = assignee;
        if (List("label", 20) is { } label) { var l = Guids(label); if (l.Count > 0) output["label"] = l; }
        if (List("type", null) is { } type) { var t = Choices(type, Types); if (t.Count > 0) output["type"] = t; }
        if (List("priority", 5) is { } priority) { var p = Ints(priority); if (p.Count > 0) output["priority"] = p; }
        if (Date("due_from") is { } dueFrom) output["due_from"] = dueFrom;
        if (Date("due_to") is { } dueTo) output["due_to"] = dueTo;
        if (Has("open_only"))
        {
            var node = Get("open_only");
            bool openOnly = node switch
            {
                JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValue<bool>(),
                JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var n) && n is 0 or 1 => n == 1,
                JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>().Trim().ToLowerInvariant() switch
                {
                    "1" or "true" or "t" or "yes" or "y" or "on" => true,
                    "0" or "false" or "f" or "no" or "n" or "off" => false,
                    _ => throw InvalidQuery(),
                },
                _ => throw InvalidQuery(),
            };
            if (openOnly) output["open_only"] = true;
        }
        if (Str("sort", 20) is { } sort) output["sort"] = sort;
        return output;
    }

    private static async Task<(JsonObject Query, Project? Project)> ValidatedAsync(PlanwiseDb db, Actor actor, JsonObject query)
    {
        var clean = ValidateQuery(query);
        var project = clean["project"] is JsonValue p && p.GetValue<string>().Length > 0
            ? await ProjectByKeyAsync(db, actor, p.GetValue<string>()) : null;
        return (clean, project);
    }

    private static string CheckName(string value)
    {
        var name = string.Join(' ', Regex.Split(value.Trim(), @"\s+").Where(part => part.Length > 0));
        if (name.Length == 0) throw AppError.Field("name", "Give the filter a name.");
        return Truncate(name, 80);
    }

    public static async Task<Dictionary<string, object?>> CreateSavedAsync(PlanwiseDb db, Actor actor, string name, JsonObject query)
    {
        var (cleanQuery, project) = await ValidatedAsync(db, actor, query);
        name = CheckName(name);
        var lower = name.ToLower();
        if (await db.SavedFilters.AnyAsync(s => s.OwnerId == actor.UserId && s.Name.ToLower() == lower))
            throw new AppError("conflict", $"You already have a filter called “{name}”.");
        var item = new SavedFilter { OwnerId = actor.UserId, ProjectId = project?.Id, Name = name, Query = cleanQuery };
        db.SavedFilters.Add(item);
        await db.SaveChangesAsync();
        return SavedOut(item, project);
    }

    public static async Task<Dictionary<string, object?>> UpdateSavedAsync(PlanwiseDb db, Actor actor, Guid filterId, string? name, JsonObject? query)
    {
        var item = await OwnAsync(db, actor, filterId);
        var project = item.ProjectId is { } pid ? await db.Projects.FindAsync(pid) : null;
        if (name is not null)
        {
            var newName = CheckName(name);
            var lower = newName.ToLower();
            if (await db.SavedFilters.AnyAsync(s => s.OwnerId == actor.UserId && s.Name.ToLower() == lower && s.Id != item.Id))
                throw new AppError("conflict", $"You already have a filter called “{newName}”.");
            item.Name = newName;
        }
        if (query is not null)
        {
            (item.Query, project) = await ValidatedAsync(db, actor, query);
            item.ProjectId = project?.Id;
        }
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return SavedOut(item, project);
    }

    public static async Task DeleteSavedAsync(PlanwiseDb db, Actor actor, Guid filterId)
    {
        db.SavedFilters.Remove(await OwnAsync(db, actor, filterId));
        await db.SaveChangesAsync();
    }
}
