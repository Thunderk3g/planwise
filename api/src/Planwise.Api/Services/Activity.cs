using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// The activity log (admins only): who did what, newest first, across every project. Port of
/// app/services/activity.py.
///
/// It reads the records Planwise already keeps, so nothing new is written per action:
/// - task history (issue_events): created, changed, moved, commented, files, deleted, restored;
/// - time entries (time_logs): time logged, and an admin's approval or rejection of it;
/// - the audit trail (audit_events): sign-in, invites, role changes, exports and other admin actions.
/// Nothing is deleted from these records, so the log goes back to the first day Planwise ran.
/// </summary>
public static class Activity
{
    /// <summary>Rows shown on the page.</summary>
    public const int PageLimit = 500;
    /// <summary>Rows in a download.</summary>
    public const int ExportLimit = 50_000;

    public static readonly string[] Columns = ["When", "Who", "Project", "Item", "Area", "What happened"];

    private static readonly Dictionary<string, string> FieldLabel = new()
    {
        ["title"] = "the title",
        ["description"] = "the description",
        ["status"] = "the status",
        ["assignee"] = "the assignee",
        ["priority"] = "the priority",
        ["due_date"] = "the due date",
        ["labels"] = "the labels",
        ["type"] = "the type",
        ["parent"] = "the epic",
        ["sprint"] = "the sprint",
        ["story_points"] = "the story points",
        ["start_date"] = "the start date",
        ["estimate_hours"] = "the estimate (hours)",
        ["task_list"] = "the task list",
        ["parent_task"] = "the parent task",
        ["repeat"] = "the repeat",
        ["dependency"] = "a dependency",
        // Help desk tickets (docs/ticketing.md, docs/support-operations.md)
        ["client"] = "the client",
        ["level"] = "the support level",
        ["satisfaction"] = "the satisfaction rating",
    };

    private static readonly Dictionary<long, string> Priority = new()
    {
        [1] = "Highest", [2] = "High", [3] = "Medium", [4] = "Low", [5] = "Lowest",
    };

    public sealed record Filters(Guid? UserId = null, Guid? ProjectId = null, DateOnly? Start = null, DateOnly? End = null);

    /// <summary>The entries as the API returns them, and the same rows as the downloads show them.</summary>
    public sealed record Log(List<Dictionary<string, object?>> Entries, bool More, int Limit, List<string[]> Table)
    {
        public object Out => new { entries = Entries, more = More, limit = Limit };
    }

    private sealed record Entry(
        string Id, DateTime At, Guid? ActorId, object? Project, object? Item, string Area, string What,
        Guid? TargetUserId, string? ProjectName, string? ItemText)
    {
        public string What { get; set; } = What;
    }

    // ---- values as Python's str() shows them (the texts must match the Python release) ---------

    private static JsonValueKind KindOf(JsonNode? node) => node?.GetValueKind() ?? JsonValueKind.Null;

    private static bool Truthy(JsonNode? node) => KindOf(node) switch
    {
        JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.True => true,
        JsonValueKind.String => node!.GetValue<string>().Length > 0,
        JsonValueKind.Array => node!.AsArray().Count > 0,
        JsonValueKind.Object => node!.AsObject().Count > 0,
        _ => node!.ToJsonString() is not ("0" or "0.0" or "-0" or "-0.0"),
    };

    private static string NumberText(JsonNode node, bool isFloat = false)
    {
        var raw = node.ToJsonString();
        if (!isFloat && raw.IndexOfAny(['.', 'e', 'E']) < 0) return raw; // an int
        var value = double.Parse(raw, CultureInfo.InvariantCulture);
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E')) return text.Replace("E+", "e+").Replace("E-", "e-");
        return text.Contains('.') ? text : text + ".0";
    }

    private static string Quoted(string value)
    {
        var quote = value.Contains('\'') && !value.Contains('"') ? '"' : '\'';
        var text = new StringBuilder().Append(quote);
        foreach (var ch in value)
        {
            if (ch == '\\') text.Append(@"\\");
            else if (ch == quote) text.Append('\\').Append(ch);
            else if (ch == '\n') text.Append(@"\n");
            else if (ch == '\r') text.Append(@"\r");
            else if (ch == '\t') text.Append(@"\t");
            else text.Append(ch);
        }
        return text.Append(quote).ToString();
    }

    /// <summary>Python's repr(): what str() shows for values inside a list or dict.</summary>
    private static string Repr(JsonNode? node) => KindOf(node) switch
    {
        JsonValueKind.String => Quoted(node!.GetValue<string>()),
        _ => Str(node),
    };

    /// <summary>Python's str() of a JSON value.</summary>
    private static string Str(JsonNode? node) => KindOf(node) switch
    {
        JsonValueKind.Null => "None",
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        JsonValueKind.String => node!.GetValue<string>(),
        JsonValueKind.Number => NumberText(node!),
        JsonValueKind.Array => "[" + string.Join(", ", node!.AsArray().Select(Repr)) + "]",
        _ => "{" + string.Join(", ", node!.AsObject().Select(kv => $"{Quoted(kv.Key)}: {Repr(kv.Value)}")) + "}",
    };

    private static JsonNode? Get(JsonNode? node, string name) =>
        node is JsonObject obj && obj.TryGetPropertyValue(name, out var value) ? value : null;

    private static string Show(string? field, JsonNode? value)
    {
        var kind = KindOf(value);
        if (kind == JsonValueKind.Null
            || (kind == JsonValueKind.Array && value!.AsArray().Count == 0)
            || (kind == JsonValueKind.String && value!.GetValue<string>().Length == 0))
            return "none";
        if (field == "priority" && kind == JsonValueKind.Number && value!.ToJsonString().IndexOfAny(['.', 'e', 'E']) < 0)
            return long.TryParse(value.ToJsonString(), out var level) && Priority.TryGetValue(level, out var name) ? name : Str(value);
        // The Python release records estimates as floats, so a whole number reads "4.0".
        if (field == "estimate_hours" && kind == JsonValueKind.Number) return NumberText(value!, isFloat: true);
        if (field == "repeat" && kind == JsonValueKind.Object)
        {
            if (Truthy(Get(value, "repeats"))) return $"repeat of {Str(Get(value, "repeats"))}";
            var every = value!.AsObject().ContainsKey("interval") ? Get(value, "interval") : JsonValue.Create(1);
            var unit = value.AsObject().ContainsKey("unit") ? Str(Get(value, "unit")) : "";
            return KindOf(every) == JsonValueKind.Number && every!.ToJsonString() is "1" or "1.0"
                ? $"every {unit}" : $"every {Str(every)} {unit}s";
        }
        if (kind == JsonValueKind.Array) return string.Join(", ", value!.AsArray().Select(v => Show(null, v)));
        if (kind == JsonValueKind.Object)
        {
            if (Truthy(Get(value, "key")))
            {
                var title = Get(value, "title");
                return $"{Str(Get(value, "key"))} {(Truthy(title) ? Str(title) : "")}".Trim();
            }
            var named = Truthy(Get(value, "name")) ? Get(value, "name") : Get(value, "display_name");
            return Truthy(named) ? Str(named) : "";
        }
        return Str(value);
    }

    /// <summary>Python's str.capitalize(): the first character upper-cased, the rest lower-cased.</summary>
    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..].ToLowerInvariant();

    /// <summary>(area, what happened) for one task-history entry.</summary>
    public static (string Area, string What) DescribeEvent(string kind, string? field, JsonNode? old, JsonNode? @new)
    {
        switch (kind)
        {
            case "created": return ("Task", "Created the item");
            case "deleted": return ("Task", "Deleted the item");
            case "restored": return ("Task", "Restored the item");
            case "attachment_added":
            {
                var filename = Get(@new, "filename");
                return ("File", $"Attached {(Truthy(filename) ? Str(filename) : "a file")}");
            }
            case "attachment_removed":
            {
                var filename = Get(old, "filename");
                return ("File", $"Removed the file {(Truthy(filename) ? Str(filename) : "")}".Trim());
            }
            case "sprint_carried_over": return ("Task", $"Carried over to {Show("sprint", @new)}");
        }
        if (kind.StartsWith("comment_", StringComparison.Ordinal))
            return ("Comment", kind switch
            {
                "comment_added" => "Commented",
                "comment_edited" => "Edited a comment",
                _ => "Deleted a comment",
            });
        if (kind == "field_changed")
        {
            switch (field)
            {
                case "status": return ("Status", $"Moved from {Show(field, old)} to {Show(field, @new)}");
                case "description": return ("Task", "Updated the description");
                case "title": return ("Task", $"Renamed from “{Show(field, old)}” to “{Show(field, @new)}”");
                case "dependency":
                    return Truthy(@new)
                        ? ("Task", $"Made it wait for {Show(null, @new)}")
                        : ("Task", $"Removed the wait for {Show(null, old)}");
            }
            var label = string.IsNullOrEmpty(field) ? "a field" : FieldLabel.GetValueOrDefault(field, field);
            return ("Task", $"Changed {label} from {Show(field, old)} to {Show(field, @new)}");
        }
        return ("Task", Capitalize(kind.Replace('_', ' ')));
    }

    public static string DescribeAudit(string action, JsonObject? details)
    {
        var text = action.Replace('.', ' ').Replace('_', ' ');
        if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text[1..];
        var shown = new List<string>();
        foreach (var (key, value) in details ?? [])
        {
            var kind = KindOf(value);
            // Python: v not in (None, "", [], {}) -- and 0 and False are kept.
            if (kind == JsonValueKind.Null
                || (kind == JsonValueKind.String && value!.GetValue<string>().Length == 0)
                || (kind == JsonValueKind.Array && value!.AsArray().Count == 0)
                || (kind == JsonValueKind.Object && value!.AsObject().Count == 0))
                continue;
            var display = kind == JsonValueKind.Array ? string.Join(", ", value!.AsArray().Select(Str)) : Str(value);
            shown.Add($"{key.Replace('_', ' ')}: {display}");
        }
        return shown.Count > 0 ? $"{text} ({string.Join("; ", shown)})" : text;
    }

    /// <summary>The date range read in the Planwise time zone (both ends included).</summary>
    private static (DateTime? From, DateTime? Before) Window(Filters filters, Settings settings) => (
        filters.Start is { } start ? settings.LocalToUtc(start) : null,
        filters.End is { } end ? settings.LocalToUtc(end.AddDays(1)) : null);

    /// <summary>The newest <paramref name="limit"/> entries matching the filters, and whether there were more.</summary>
    public static async Task<Log> ActivityAsync(PlanwiseDb db, Filters filters, Settings settings, int limit = PageLimit)
    {
        var (from, before) = Window(filters, settings);
        var rows = new List<Entry>();

        // Task history.
        var events = from issueEvent in db.IssueEvents
                     join issue in db.Issues on issueEvent.IssueId equals issue.Id
                     join project in db.Projects on issueEvent.ProjectId equals project.Id
                     select new { issueEvent, issue.Number, issue.Title, project.Key, project.Name };
        if (filters.UserId is { } eventActor) events = events.Where(r => r.issueEvent.ActorId == eventActor);
        if (filters.ProjectId is { } eventProject) events = events.Where(r => r.issueEvent.ProjectId == eventProject);
        if (from is { } eventsFrom) events = events.Where(r => r.issueEvent.CreatedAt >= eventsFrom);
        if (before is { } eventsBefore) events = events.Where(r => r.issueEvent.CreatedAt < eventsBefore);
        foreach (var r in await events.OrderByDescending(r => r.issueEvent.CreatedAt).Take(limit + 1).ToListAsync())
        {
            var (area, what) = DescribeEvent(r.issueEvent.Kind, r.issueEvent.Field, r.issueEvent.OldValue, r.issueEvent.NewValue);
            rows.Add(new Entry($"e-{r.issueEvent.Id}", r.issueEvent.CreatedAt, r.issueEvent.ActorId,
                new { key = r.Key, name = r.Name }, new { key = $"{r.Key}-{r.Number}", title = r.Title },
                area, what, null, r.Name, $"{r.Key}-{r.Number} {r.Title}"));
        }

        // Time logged, and approval decisions on it.
        foreach (var decided in new[] { false, true })
        {
            var logs = from log in db.TimeLogs
                       join issue in db.Issues on log.IssueId equals issue.Id
                       join project in db.Projects on log.ProjectId equals project.Id
                       select new { log, issue.Number, issue.Title, project.Key, project.Name };
            if (decided)
            {
                logs = logs.Where(r => r.log.DecidedAt != null && r.log.Approval != "pending");
                if (filters.UserId is { } decider) logs = logs.Where(r => r.log.DecidedBy == decider);
                if (from is { } logsFrom) logs = logs.Where(r => r.log.DecidedAt >= logsFrom);
                if (before is { } logsBefore) logs = logs.Where(r => r.log.DecidedAt < logsBefore);
                logs = logs.OrderByDescending(r => r.log.DecidedAt);
            }
            else
            {
                if (filters.UserId is { } logger) logs = logs.Where(r => r.log.UserId == logger);
                if (from is { } logsFrom) logs = logs.Where(r => r.log.CreatedAt >= logsFrom);
                if (before is { } logsBefore) logs = logs.Where(r => r.log.CreatedAt < logsBefore);
                logs = logs.OrderByDescending(r => r.log.CreatedAt);
            }
            if (filters.ProjectId is { } logProject) logs = logs.Where(r => r.log.ProjectId == logProject);
            foreach (var r in await logs.Take(limit + 1).ToListAsync())
            {
                var log = r.log;
                var hours = $"{Timelogs.HoursText(log.Hours)} h";
                if (log.StartTime is not null) hours += $" ({Timelogs.WorkTime(log)})";
                var day = log.LogDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var what = decided
                    ? $"{(log.Approval == "approved" ? "Approved" : "Rejected")} {hours} logged by {{person}} for {day}"
                    : $"Logged {hours} for {day}";
                rows.Add(new Entry($"t{(decided ? "d" : "")}-{log.Id}", decided ? log.DecidedAt!.Value : log.CreatedAt,
                    decided ? log.DecidedBy : log.UserId,
                    new { key = r.Key, name = r.Name }, new { key = $"{r.Key}-{r.Number}", title = r.Title },
                    "Time", what, decided ? log.UserId : null, r.Name, $"{r.Key}-{r.Number} {r.Title}"));
            }
        }

        // Admin and security actions.
        var audits = from entry in db.AuditEvents
                     join p in db.Projects on new { Type = entry.TargetType, Id = entry.TargetId }
                         equals new { Type = (string?)"project", Id = (Guid?)p.Id } into projects
                     from project in projects.DefaultIfEmpty()
                     select new { entry, Key = (string?)project.Key, Name = (string?)project.Name };
        if (filters.UserId is { } auditActor) audits = audits.Where(r => r.entry.ActorId == auditActor);
        if (filters.ProjectId is { } auditProject)
            audits = audits.Where(r => r.entry.TargetType == "project" && r.entry.TargetId == auditProject);
        if (from is { } auditsFrom) audits = audits.Where(r => r.entry.CreatedAt >= auditsFrom);
        if (before is { } auditsBefore) audits = audits.Where(r => r.entry.CreatedAt < auditsBefore);
        foreach (var r in await audits.OrderByDescending(r => r.entry.CreatedAt).Take(limit + 1).ToListAsync())
        {
            rows.Add(new Entry($"a-{r.entry.Id}", r.entry.CreatedAt, r.entry.ActorId,
                string.IsNullOrEmpty(r.Key) ? null : new { key = r.Key, name = r.Name }, null,
                "Admin", DescribeAudit(r.entry.Action, r.entry.Details), null,
                string.IsNullOrEmpty(r.Key) ? null : r.Name, null));
        }

        rows = rows.OrderByDescending(r => r.At).ThenByDescending(r => r.Id, StringComparer.Ordinal).ToList();
        var more = rows.Count > limit;
        if (more) rows = rows[..limit];
        var wanted = rows.Select(r => r.ActorId).Concat(rows.Select(r => r.TargetUserId))
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var users = await db.Users.Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var entries = new List<Dictionary<string, object?>>(rows.Count);
        var table = new List<string[]>(rows.Count);
        foreach (var row in rows)
        {
            var user = row.ActorId is { } actorId ? users.GetValueOrDefault(actorId) : null;
            var target = row.TargetUserId is { } targetId ? users.GetValueOrDefault(targetId) : null;
            if (row.What.Contains("{person}", StringComparison.Ordinal))
                row.What = row.What.Replace("{person}", target?.DisplayName ?? "someone");
            entries.Add(new Dictionary<string, object?>
            {
                ["id"] = row.Id,
                ["at"] = row.At,
                ["project"] = row.Project,
                ["item"] = row.Item,
                ["area"] = row.Area,
                ["what"] = row.What,
                ["actor"] = user is null ? null : new { id = user.Id, display_name = user.DisplayName },
            });
            table.Add(
            [
                settings.ToLocal(row.At).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                user?.DisplayName ?? "Planwise",
                row.ProjectName ?? "",
                row.ItemText ?? "",
                row.Area,
                row.What,
            ]);
        }
        return new Log(entries, more, limit, table);
    }

    public static string ToCsv(Log log)
    {
        var buffer = new StringBuilder(Reports.Bom);
        Reports.WriteRow(buffer, Columns);
        foreach (var row in log.Table) Reports.WriteRow(buffer, row.Select(Reports.SafeCell));
        return buffer.ToString();
    }

    public static byte[] ToXlsx(Log log) =>
        Xlsx.Workbook("Activity log", Columns, log.Table.Select(row => (IReadOnlyList<object?>)row));
}
