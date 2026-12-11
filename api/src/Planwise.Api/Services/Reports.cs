using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Project dashboard, CSV export and the admin adoption panel (architecture.md 1, 4.1).
/// CSV export is streamed, starts with a UTF-8 BOM (so Excel reads Devanagari), and is
/// injection-safe: a cell starting with = + - @ tab or carriage return gets a leading quote.
/// Port of app/services/reports.py.
/// </summary>
public static class Reports
{
    public static readonly string[] CsvColumns =
    [
        "key", "project", "type", "title", "status", "status_category", "priority", "assignee",
        "reporter", "labels", "due_date", "story_points", "epic", "sprint", "created_at",
        "updated_at", "resolved_at", "description", "start_date", "estimate_hours", "logged_hours",
        "phase", "task_list", "parent_task",
    ];

    private static readonly Dictionary<int, string> PriorityNames = new()
    {
        [1] = "Highest", [2] = "High", [3] = "Medium", [4] = "Low", [5] = "Lowest",
    };

    private static readonly char[] FormulaStart = ['=', '+', '-', '@', '\t', '\r'];

    /// <summary>So Excel reads the file as UTF-8.</summary>
    public const string Bom = "\uFEFF";

    public static string SafeCell(string? value)
    {
        var text = value ?? "";
        return text.Length > 0 && FormulaStart.Contains(text[0]) ? "'" + text : text;
    }

    public static async Task<Dictionary<string, object?>> ProjectStatsAsync(PlanwiseDb db, Project project, Config.Settings settings)
    {
        // Today in the Planwise time zone, not the container's.
        var today = settings.Today();
        var projectId = project.Id;
        var byStatus = await db.Statuses.Where(s => s.ProjectId == projectId)
            .OrderBy(s => s.Position)
            .Select(s => new
            {
                id = s.Id,
                name = s.Name,
                category = s.Category,
                count = db.Issues.Count(i => i.StatusId == s.Id && i.DeletedAt == null),
            }).ToListAsync();

        var notDone =
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where i.ProjectId == projectId && i.DeletedAt == null && s.Category != "done"
            select i;

        var assigneeRows = await (
            from i in notDone
            join u in db.Users on i.AssigneeId equals (Guid?)u.Id into users
            from u in users.DefaultIfEmpty()
            group i by new { i.AssigneeId, DisplayName = u == null ? null : u.DisplayName } into g
            orderby g.Count() descending
            select new { g.Key.AssigneeId, g.Key.DisplayName, Count = g.Count() }).ToListAsync();
        var byAssignee = assigneeRows.Select(r => new Dictionary<string, object?>
        {
            ["user"] = r.AssigneeId is { } uid ? new { id = uid, display_name = r.DisplayName } : null,
            ["count"] = r.Count,
        }).ToList();

        var overdue = await notDone.Where(i => i.DueDate < today).OrderBy(i => i.DueDate).Take(20).ToListAsync();
        var weekAgo = DateTime.UtcNow.AddDays(-7);
        var created = await db.Issues.CountAsync(i => i.ProjectId == projectId && i.DeletedAt == null && i.CreatedAt >= weekAgo);
        var closed = await db.Issues.CountAsync(i => i.ProjectId == projectId && i.DeletedAt == null && i.ResolvedAt >= weekAgo);

        var plan = Json.ToNode(await Planning.OutlineAsync(db, project))!;
        var phases = new List<Dictionary<string, object?>>();
        foreach (var phase in plan["phases"]?.AsArray() ?? [])
        {
            if (phase is null) continue;
            var rollup = phase["rollup"];
            var row = new Dictionary<string, object?>
            {
                ["id"] = phase["id"]?.DeepClone(),
                ["name"] = phase["name"]?.DeepClone(),
                ["owner"] = phase["owner"]?.DeepClone(),
                ["start_date"] = (phase["start_date"] ?? rollup?["start_date"])?.DeepClone(),
                ["end_date"] = (phase["end_date"] ?? rollup?["end_date"])?.DeepClone(),
            };
            foreach (var name in new[] { "task_count", "done_count", "percent_complete", "estimate_hours", "logged_hours" })
                row[name] = rollup?[name]?.DeepClone();
            phases.Add(row);
        }

        return new Dictionary<string, object?>
        {
            ["by_status"] = byStatus,
            ["by_assignee"] = byAssignee,
            ["overdue"] = await Issues.IssuesOutAsync(db, overdue),
            ["open"] = assigneeRows.Sum(r => r.Count),
            ["created_last_7_days"] = created,
            ["closed_last_7_days"] = closed,
            ["rollup"] = plan["project"]?["rollup"]?.DeepClone(),
            ["phases"] = phases,
            ["hours_by_person"] = await Timelogs.HoursByPersonAsync(db, projectId),
            ["weekly"] = await Trends.WeeklyAsync(db, db.Projects.Where(p => p.Id == projectId).Select(p => p.Id), today, settings),
        };
    }

    // --- CSV ------------------------------------------------------------------------------------

    /// <summary>Python's datetime.isoformat() for an aware UTC value.</summary>
    private static string IsoFormat(DateTime value)
    {
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        var micro = utc.Ticks % TimeSpan.TicksPerSecond / 10;
        return utc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
            + (micro == 0 ? "" : "." + micro.ToString("D6", CultureInfo.InvariantCulture))
            + "+00:00";
    }

    private static string Cell(object? value) => value switch
    {
        null => "",
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>One CSV row the way Python's csv.writer writes it (QUOTE_MINIMAL, \r\n).</summary>
    public static void WriteRow(StringBuilder buffer, IEnumerable<string> cells)
    {
        var first = true;
        var start = buffer.Length;
        foreach (var cell in cells)
        {
            if (!first) buffer.Append(',');
            first = false;
            if (cell.IndexOfAny([',', '"', '\r', '\n']) >= 0)
                buffer.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
            else
                buffer.Append(cell);
        }
        // A row of one empty cell is written as "", so it is not read back as a blank line.
        if (!first && buffer.Length == start) buffer.Append("\"\"");
        buffer.Append("\r\n");
    }

    /// <summary>Writes the export to <paramref name="output"/>, reading in its own short session.</summary>
    public static async Task WriteExportAsync(PlanwiseDb db, Guid? projectId, Stream output, CancellationToken cancel = default)
    {
        var encoding = new UTF8Encoding(false);
        var buffer = new StringBuilder(Bom);
        WriteRow(buffer, CsvColumns);

        var labels = new Dictionary<Guid, List<string>>();
        foreach (var row in await (from il in db.IssueLabels join l in db.Labels on il.LabelId equals l.Id select new { il.IssueId, l.Name }).ToListAsync(cancel))
        {
            if (!labels.TryGetValue(row.IssueId, out var list)) labels[row.IssueId] = list = [];
            list.Add(row.Name);
        }
        var names = await db.Users.ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancel);
        var statuses = await db.Statuses.ToDictionaryAsync(s => s.Id, cancel);
        var sprints = await db.Sprints.ToDictionaryAsync(s => s.Id, s => s.Name, cancel);
        var projects = await db.Projects.ToDictionaryAsync(p => p.Id, cancel);
        var epics = await db.Issues.Where(i => i.Type == "epic").ToDictionaryAsync(i => i.Id, i => i.Number, cancel);
        var phases = await db.Phases.ToDictionaryAsync(p => p.Id, p => p.Name, cancel);
        var taskLists = await db.TaskLists.ToDictionaryAsync(t => t.Id, cancel);
        var logged = await db.TimeLogs.Where(t => t.Approval != "rejected").GroupBy(t => t.IssueId)
            .Select(g => new { g.Key, Hours = g.Sum(t => t.Hours) })
            .ToDictionaryAsync(r => r.Key, r => r.Hours, cancel);
        var numbers = await db.Issues
            .Where(i => db.Issues.Any(c => c.ParentTaskId == i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Number, cancel);

        var query = db.Issues.AsNoTracking().Where(i => i.DeletedAt == null);
        if (projectId is { } pid) query = query.Where(i => i.ProjectId == pid);
        await foreach (var issue in query.OrderBy(i => i.ProjectId).ThenBy(i => i.Number).AsAsyncEnumerable().WithCancellation(cancel))
        {
            var project = projects[issue.ProjectId];
            var status = statuses[issue.StatusId];
            int? epicNumber = issue.ParentId is { } eid && epics.TryGetValue(eid, out var en) ? en : null;
            var taskList = issue.TaskListId is { } tid ? taskLists.GetValueOrDefault(tid) : null;
            int? parentNumber = issue.ParentTaskId is { } ptid && numbers.TryGetValue(ptid, out var pn) ? pn : null;
            var issueLabels = labels.GetValueOrDefault(issue.Id) ?? [];
            issueLabels.Sort(string.CompareOrdinal);
            object?[] values =
            [
                $"{project.Key}-{issue.Number}",
                project.Name,
                issue.Type,
                issue.Title,
                status.Name,
                status.Category,
                PriorityNames.TryGetValue(issue.Priority, out var priority) ? priority : issue.Priority,
                issue.AssigneeId is { } aid ? names.GetValueOrDefault(aid, "") : "",
                names.GetValueOrDefault(issue.ReporterId, ""),
                string.Join(", ", issueLabels),
                issue.DueDate,
                issue.StoryPoints,
                epicNumber is { } e ? $"{project.Key}-{e}" : "",
                issue.SprintId is { } sid ? sprints.GetValueOrDefault(sid, "") : "",
                IsoFormat(issue.CreatedAt),
                IsoFormat(issue.UpdatedAt),
                issue.ResolvedAt is { } resolved ? IsoFormat(resolved) : "",
                issue.DescriptionMd,
                issue.StartDate,
                issue.EstimateHours,
                logged.TryGetValue(issue.Id, out var hours) ? hours : "",
                taskList?.PhaseId is { } phid ? phases.GetValueOrDefault(phid, "") : "",
                taskList?.Name ?? "",
                parentNumber is { } p ? $"{project.Key}-{p}" : "",
            ];
            WriteRow(buffer, values.Select(v => SafeCell(Cell(v))));
            if (buffer.Length > 64 * 1024)
            {
                await output.WriteAsync(encoding.GetBytes(buffer.ToString()), cancel);
                buffer.Clear();
            }
        }
        await output.WriteAsync(encoding.GetBytes(buffer.ToString()), cancel);
    }

    // --- adoption -------------------------------------------------------------------------------

    /// <summary>Per team (project): weekly active share, items created and closed per week (M1).</summary>
    public static async Task<Dictionary<string, object?>> AdoptionAsync(PlanwiseDb db)
    {
        var now = DateTime.UtcNow;
        var weekAgoDay = DateOnly.FromDateTime(now.AddDays(-7));
        // A fixed handful of questions for all teams together; asked team by team this was ten
        // round trips for each project.
        var projects = await db.Projects.Where(p => !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
        var members = projects.ToDictionary(p => p.Id, _ => new HashSet<Guid>());
        var memberships = await (
            from m in db.ProjectMembers
            join u in db.Users on m.UserId equals u.Id
            where u.IsActive
            select new { m.ProjectId, m.UserId }).ToListAsync();
        foreach (var membership in memberships)
            if (members.TryGetValue(membership.ProjectId, out var people)) people.Add(membership.UserId);
        var seen = (await db.UserActivityDays.Where(a => a.Day >= weekAgoDay).Select(a => a.UserId).Distinct().ToListAsync()).ToHashSet();
        var spans = Enumerable.Range(0, 4).Select(back => (Start: now.AddDays(-7 * (back + 1)), End: now.AddDays(-7 * back))).ToList();
        DateTime s0 = spans[0].Start, e0 = spans[0].End, s1 = spans[1].Start, e1 = spans[1].End,
            s2 = spans[2].Start, e2 = spans[2].End, s3 = spans[3].Start, e3 = spans[3].End;
        var created = (await db.Issues.Where(i => i.DeletedAt == null && i.CreatedAt >= s3 && i.CreatedAt < now)
                .GroupBy(i => i.ProjectId)
                .Select(g => new
                {
                    g.Key,
                    W0 = g.Count(i => i.CreatedAt >= s0 && i.CreatedAt < e0),
                    W1 = g.Count(i => i.CreatedAt >= s1 && i.CreatedAt < e1),
                    W2 = g.Count(i => i.CreatedAt >= s2 && i.CreatedAt < e2),
                    W3 = g.Count(i => i.CreatedAt >= s3 && i.CreatedAt < e3),
                }).ToListAsync())
            .ToDictionary(r => r.Key, r => new[] { r.W0, r.W1, r.W2, r.W3 });
        var closed = (await db.Issues.Where(i => i.DeletedAt == null && i.ResolvedAt >= s3 && i.ResolvedAt < now)
                .GroupBy(i => i.ProjectId)
                .Select(g => new
                {
                    g.Key,
                    W0 = g.Count(i => i.ResolvedAt >= s0 && i.ResolvedAt < e0),
                    W1 = g.Count(i => i.ResolvedAt >= s1 && i.ResolvedAt < e1),
                    W2 = g.Count(i => i.ResolvedAt >= s2 && i.ResolvedAt < e2),
                    W3 = g.Count(i => i.ResolvedAt >= s3 && i.ResolvedAt < e3),
                }).ToListAsync())
            .ToDictionary(r => r.Key, r => new[] { r.W0, r.W1, r.W2, r.W3 });
        int[] nothing = [0, 0, 0, 0];
        var rows = new List<Dictionary<string, object?>>();
        foreach (var project in projects)
        {
            var people = members[project.Id];
            var active = people.Count(seen.Contains);
            rows.Add(new Dictionary<string, object?>
            {
                ["project"] = new { key = project.Key, name = project.Name },
                ["members"] = people.Count,
                ["active_last_7_days"] = active,
                ["active_share"] = people.Count > 0 ? Math.Round((double)active / people.Count, 2) : 0.0,
                ["weeks"] = spans.Select((span, back) => new Dictionary<string, object?>
                {
                    ["week_ending"] = DateOnly.FromDateTime(span.End),
                    ["created"] = created.GetValueOrDefault(project.Id, nothing)[back],
                    ["closed"] = closed.GetValueOrDefault(project.Id, nothing)[back],
                }).ToList(),
            });
        }

        Dictionary<string, object?>? feedback = null;
        var feed = await db.Projects.FirstOrDefaultAsync(p => p.Key == Templates.FeedbackProject);
        if (feed is not null)
        {
            Task<int> Count(string template, bool done) => (
                from i in db.Issues
                join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
                where i.ProjectId == feed.Id && i.DeletedAt == null && i.TemplateKey == template
                    && (done ? s.Category == "done" : s.Category != "done")
                select i).CountAsync();
            feedback = new Dictionary<string, object?>
            {
                ["use_cases_closed"] = await Count("use_case", true),
                ["use_cases_open"] = await Count("use_case", false),
                ["missing_open"] = await Count("missing", false),
            };
        }
        return new Dictionary<string, object?> { ["projects"] = rows, ["feedback"] = feedback };
    }
}
