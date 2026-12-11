using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Figures over time and across projects, for the charts on the home and project dashboards
/// (port of app/services/trends.py).
///
/// Weeks start on Monday in Planwise's time zone. Hours count only time that was not rejected.
/// </summary>
public static class Trends
{
    public const int Weeks = 8;

    private static List<DateOnly> WeekStarts(DateOnly today, int count = Weeks)
    {
        var thisWeek = Timelogs.WeekStart(today);
        return Enumerable.Range(0, count).Select(n => thisWeek.AddDays(-7 * (count - 1 - n))).ToList();
    }

    /// <summary>For each of the last <see cref="Weeks"/> weeks: items created, items finished, and hours logged.</summary>
    public static async Task<List<Dictionary<string, object?>>> WeeklyAsync(PlanwiseDb db, IQueryable<Guid> projectIds, DateOnly today, Settings settings)
    {
        var weeks = WeekStarts(today);
        var first = weeks[0];
        var since = settings.LocalToUtc(first);
        var created = weeks.ToDictionary(w => w, _ => 0);
        var finished = weeks.ToDictionary(w => w, _ => 0);
        var hours = weeks.ToDictionary(w => w, _ => 0.0);

        DateOnly? Bucket(DateOnly day)
        {
            var week = Timelogs.WeekStart(day);
            return created.ContainsKey(week) ? week : null;
        }

        var live = db.Issues.Where(i => projectIds.Contains(i.ProjectId) && i.DeletedAt == null);
        foreach (var at in await live.Where(i => i.CreatedAt >= since).Select(i => i.CreatedAt).ToListAsync())
            if (Bucket(DateOnly.FromDateTime(settings.ToLocal(at))) is { } week) created[week] += 1;
        foreach (var at in await live.Where(i => i.ResolvedAt >= since).Select(i => i.ResolvedAt!.Value).ToListAsync())
            if (Bucket(DateOnly.FromDateTime(settings.ToLocal(at))) is { } week) finished[week] += 1;
        var logged = await db.TimeLogs
            .Where(t => projectIds.Contains(t.ProjectId) && t.LogDate >= first && t.Approval != "rejected")
            .GroupBy(t => t.LogDate)
            .Select(g => new { Day = g.Key, Hours = g.Sum(t => t.Hours) })
            .ToListAsync();
        foreach (var row in logged)
            if (Bucket(row.Day) is { } week) hours[week] += (double)row.Hours;
        return weeks.Select(week => new Dictionary<string, object?>
        {
            ["week"] = week,
            ["created"] = created[week],
            ["finished"] = finished[week],
            ["hours"] = Math.Round(hours[week], 2),
        }).ToList();
    }

    private sealed class ProjectRow
    {
        public required string Key { get; init; }
        public required string Name { get; init; }
        public long Todo { get; set; }
        public long InProgress { get; set; }
        public long Done { get; set; }
        public long Overdue { get; set; }
        public double Hours30Days { get; set; }
    }

    /// <summary>
    /// Each live project's items by status group, items overdue, and hours in the last 30 days:
    /// the projects with the most open work first.
    /// </summary>
    public static async Task<List<Dictionary<string, object?>>> ByProjectAsync(PlanwiseDb db, IQueryable<Guid> projectIds, DateOnly today, int limit = 8)
    {
        var projects = await db.Projects.Where(p => projectIds.Contains(p.Id) && !p.IsArchived).ToListAsync();
        var rows = projects.ToDictionary(p => p.Id, p => new ProjectRow { Key = p.Key, Name = p.Name });
        if (rows.Count == 0) return [];
        var ids = rows.Keys.ToList();
        var joined =
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where ids.Contains(i.ProjectId) && i.DeletedAt == null
            select new { i.ProjectId, s.Category, i.DueDate };
        var byCategory = await joined.GroupBy(r => new { r.ProjectId, r.Category })
            .Select(g => new { g.Key.ProjectId, g.Key.Category, Count = g.LongCount() }).ToListAsync();
        foreach (var row in byCategory)
        {
            var target = rows[row.ProjectId];
            if (row.Category == "todo") target.Todo += row.Count;
            else if (row.Category == "in_progress") target.InProgress += row.Count;
            else if (row.Category == "done") target.Done += row.Count;
        }
        var overdue = await joined.Where(r => r.Category != "done" && r.DueDate < today)
            .GroupBy(r => r.ProjectId).Select(g => new { ProjectId = g.Key, Count = g.LongCount() }).ToListAsync();
        foreach (var row in overdue) rows[row.ProjectId].Overdue = row.Count;
        var since = today.AddDays(-30);
        var hours = await db.TimeLogs.Where(t => ids.Contains(t.ProjectId) && t.LogDate > since && t.Approval != "rejected")
            .GroupBy(t => t.ProjectId).Select(g => new { ProjectId = g.Key, Hours = g.Sum(t => t.Hours) }).ToListAsync();
        foreach (var row in hours) rows[row.ProjectId].Hours30Days = Math.Round((double)row.Hours, 2);
        return rows.Values
            .OrderBy(r => -(r.Todo + r.InProgress)).ThenBy(r => -r.Done).ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .Take(limit)
            .Select(r => new Dictionary<string, object?>
            {
                ["key"] = r.Key,
                ["name"] = r.Name,
                ["todo"] = r.Todo,
                ["in_progress"] = r.InProgress,
                ["done"] = r.Done,
                ["overdue"] = r.Overdue,
                ["hours_30_days"] = r.Hours30Days,
            }).ToList();
    }
}
