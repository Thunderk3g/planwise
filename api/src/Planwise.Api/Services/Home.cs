using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>The home dashboard: one person's view across every project they can see (port of app/services/home.py).</summary>
public static class Home
{
    /// <summary>History entries shown on the home page.</summary>
    public const int Recent = 12;

    public static async Task<Dictionary<string, object?>> HomeAsync(PlanwiseDb db, Actor actor, Settings settings)
    {
        var today = settings.Today();
        var visible = Policy.VisibleProjectIds(db, actor);
        var mine = Timelogs.MyOpenTasks(db, actor);

        var open = await mine.CountAsync();
        var overdue = await mine.CountAsync(i => i.DueDate < today);
        var weekEnd = today.AddDays(7);
        var dueThisWeek = await mine.CountAsync(i => i.DueDate >= today && i.DueDate <= weekEnd);
        var tasks = await Timelogs.DueFirst(mine).Take(8).ToListAsync();

        var monday = Timelogs.WeekStart(today);
        var days = Enumerable.Range(0, 7).Select(n => monday.AddDays(n)).ToList();
        var first = days[0];
        var last = days[^1];
        var logged = (await db.TimeLogs
                .Where(t => t.UserId == actor.UserId && t.LogDate >= first && t.LogDate <= last && visible.Contains(t.ProjectId) && t.Approval != "rejected")
                .GroupBy(t => t.LogDate)
                .Select(g => new { Day = g.Key, Hours = g.Sum(t => t.Hours) })
                .ToListAsync())
            .ToDictionary(r => r.Day, r => (double)r.Hours);

        var administered = Timelogs.Administered(db, actor);
        var pending = await db.TimeLogs.CountAsync(t => administered.Contains(t.ProjectId) && t.Approval == "pending");

        var horizon = today.AddDays(21);
        var phases = await (
            from ph in db.Phases
            join p in db.Projects on ph.ProjectId equals p.Id
            where visible.Contains(ph.ProjectId) && !p.IsArchived && ph.EndDate >= today && ph.EndDate <= horizon
            orderby ph.EndDate
            select new { Phase = ph, p.Key, p.Name }).Take(6).ToListAsync();

        // The newest history entries: the newest few of each project, then the newest of those.
        // Sorting every entry of every visible project took most of this page's time, and the
        // history only grows.
        var recentIds = await db.Projects.Where(p => visible.Contains(p.Id))
            .SelectMany(p => (
                from e in db.IssueEvents
                join i in db.Issues on e.IssueId equals i.Id
                where e.ProjectId == p.Id && i.DeletedAt == null
                orderby e.CreatedAt descending
                select new { e.Id, e.CreatedAt }).Take(Recent))
            .OrderByDescending(e => e.CreatedAt).Take(Recent).Select(e => e.Id).ToListAsync();
        var events = await (
            from e in db.IssueEvents
            join i in db.Issues on e.IssueId equals i.Id
            join p in db.Projects on i.ProjectId equals p.Id
            join u in db.Users on e.ActorId equals u.Id into us
            from u in us.DefaultIfEmpty()
            where recentIds.Contains(e.Id)
            orderby e.CreatedAt descending
            select new { e.Id, e.Kind, e.Field, e.CreatedAt, i.Number, i.Title, p.Key, ActorName = u == null ? null : u.DisplayName })
            .ToListAsync();

        var projects = (await Projects.ListProjectsAsync(db, actor, false))
            .OrderBy(p => -Convert.ToInt64(p["open_issues"] ?? 0))
            .ThenBy(p => ((string?)p["name"] ?? "").ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();

        return new Dictionary<string, object?>
        {
            ["today"] = today,
            ["counts"] = new Dictionary<string, object?>
            {
                ["open"] = open,
                ["overdue"] = overdue,
                ["due_this_week"] = dueThisWeek,
                ["projects"] = projects.Count,
                ["pending_approvals"] = pending,
            },
            ["my_tasks"] = await Issues.IssuesOutAsync(db, tasks),
            ["projects"] = projects.Take(8).ToList(),
            ["week"] = new Dictionary<string, object?>
            {
                ["start"] = monday,
                ["days"] = days.Select(d => new { date = d, hours = Math.Round(logged.GetValueOrDefault(d), 2) }).ToList(),
                // Nothing logged this week adds up to a whole 0, as the Python API wrote it.
                ["total"] = logged.Count == 0 ? (object)0 : Math.Round(logged.Values.Sum(), 2),
            },
            ["trends"] = new Dictionary<string, object?>
            {
                ["weekly"] = await Trends.WeeklyAsync(db, visible, today, settings),
                ["by_project"] = await Trends.ByProjectAsync(db, visible, today),
            },
            ["upcoming_phases"] = phases.Select(r => new
            {
                id = r.Phase.Id,
                name = r.Phase.Name,
                end_date = r.Phase.EndDate,
                project = new { key = r.Key, name = r.Name },
            }).ToList(),
            ["recent"] = events.Select(r => new
            {
                id = r.Id,
                kind = r.Kind,
                field = r.Field,
                created_at = r.CreatedAt,
                actor = r.ActorName,
                issue = new { key = $"{r.Key}-{r.Number}", title = r.Title },
            }).ToList(),
        };
    }
}
