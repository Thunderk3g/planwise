using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TaskHub.Core;
using TaskHub.Data;

namespace TaskHub.Services;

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

    public static string SafeCell(string? value)
    {
        var text = value ?? "";
        return text.Length > 0 && FormulaStart.Contains(text[0]) ? "'" + text : text;
    }

    public static async Task<Dictionary<string, object?>> ProjectStatsAsync(TaskHubDb db, Project project)
    {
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

        var today = DateOnly.FromDateTime(DateTime.Now);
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
            ["hours_by_person"] = await HoursByPersonAsync(db, projectId),
        };
    }

    /// <summary>Logged hours per person, for the project dashboard (timelogs.hours_by_person).</summary>
    private static async Task<List<Dictionary<string, object?>>> HoursByPersonAsync(TaskHubDb db, Guid projectId)
    {
        var logs = await db.TimeLogs.Where(t => t.ProjectId == projectId)
            .Select(t => new { t.UserId, t.Hours, t.IsBillable }).ToListAsync();
        var totals = new Dictionary<Guid, double[]>();
        foreach (var log in logs)
        {
            if (!totals.TryGetValue(log.UserId, out var entry)) totals[log.UserId] = entry = [0.0, 0.0];
            entry[0] += (double)log.Hours;
            if (log.IsBillable) entry[1] += (double)log.Hours;
        }
        var users = await Common.UsersByIdAsync(db, totals.Keys);
        return totals
            .Select(kv => new Dictionary<string, object?>
            {
                ["user"] = Common.UserBrief(users.GetValueOrDefault(kv.Key)),
                ["hours"] = Math.Round(kv.Value[0], 2),
                ["billable_hours"] = Math.Round(kv.Value[1], 2),
            })
            .OrderByDescending(row => (double)row["hours"]!)
            .ToList();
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
    private static void WriteRow(StringBuilder buffer, IEnumerable<string> cells)
    {
        var first = true;
        foreach (var cell in cells)
        {
            if (!first) buffer.Append(',');
            first = false;
            if (cell.IndexOfAny([',', '"', '\r', '\n']) >= 0)
                buffer.Append('"').Append(cell.Replace("\"", "\"\"")).Append('"');
            else
                buffer.Append(cell);
        }
        buffer.Append("\r\n");
    }

    /// <summary>Writes the export to <paramref name="output"/>, reading in its own short session.</summary>
    public static async Task WriteExportAsync(TaskHubDb db, Guid? projectId, Stream output, CancellationToken cancel = default)
    {
        var encoding = new UTF8Encoding(false);
        var buffer = new StringBuilder("﻿");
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
        var logged = await db.TimeLogs.GroupBy(t => t.IssueId)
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
    public static async Task<Dictionary<string, object?>> AdoptionAsync(TaskHubDb db)
    {
        var now = DateTime.UtcNow;
        var weekAgoDay = DateOnly.FromDateTime(now.AddDays(-7));
        var rows = new List<Dictionary<string, object?>>();
        var projects = await db.Projects.Where(p => !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
        foreach (var project in projects)
        {
            var members = await (
                from m in db.ProjectMembers
                join u in db.Users on m.UserId equals u.Id
                where m.ProjectId == project.Id && u.IsActive
                select m.UserId).Distinct().ToListAsync();
            var active = members.Count == 0 ? 0 : await db.UserActivityDays
                .Where(a => members.Contains(a.UserId) && a.Day >= weekAgoDay)
                .Select(a => a.UserId).Distinct().CountAsync();
            var weeks = new List<Dictionary<string, object?>>();
            for (var back = 0; back < 4; back++)
            {
                var start = now.AddDays(-7 * (back + 1));
                var end = now.AddDays(-7 * back);
                var pid = project.Id;
                weeks.Add(new Dictionary<string, object?>
                {
                    ["week_ending"] = DateOnly.FromDateTime(end),
                    ["created"] = await db.Issues.CountAsync(i => i.ProjectId == pid && i.DeletedAt == null && i.CreatedAt >= start && i.CreatedAt < end),
                    ["closed"] = await db.Issues.CountAsync(i => i.ProjectId == pid && i.DeletedAt == null && i.ResolvedAt >= start && i.ResolvedAt < end),
                });
            }
            rows.Add(new Dictionary<string, object?>
            {
                ["project"] = new { key = project.Key, name = project.Name },
                ["members"] = members.Count,
                ["active_last_7_days"] = active,
                ["active_share"] = members.Count > 0 ? Math.Round((double)active / members.Count, 2) : 0.0,
                ["weeks"] = weeks,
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
