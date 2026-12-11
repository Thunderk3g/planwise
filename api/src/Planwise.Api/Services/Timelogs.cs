using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Time logs, the weekly timesheet and timesheet approval (port of app/services/timelogs.py).
/// People log their own hours against a task. A project admin approves or rejects them; an
/// approved log can no longer be changed by its author.
/// </summary>
public static class Timelogs
{
    public const int MaxNote = 500;

    public sealed class TimeLogIn
    {
        /// <summary>Or worked out from the times.</summary>
        [Range(0d, 24d, MinimumIsExclusive = true)] public double? Hours { get; set; }
        public DateOnly? LogDate { get; set; }
        public TimeOnly? StartTime { get; set; }
        public TimeOnly? EndTime { get; set; }
        public bool IsBillable { get; set; } = true;
        [MaxLength(500)] public string Note { get; set; } = "";
    }

    public sealed class TimeLogPatch
    {
        [Range(0d, 24d, MinimumIsExclusive = true)] public double? Hours { get; set; }
        public DateOnly? LogDate { get; set; }
        public TimeOnly? StartTime { get; set; }
        public TimeOnly? EndTime { get; set; }
        public bool? IsBillable { get; set; }
        [MaxLength(500)] public string? Note { get; set; }
    }

    public sealed class DayIn
    {
        public required DateOnly LogDate { get; set; }
        [Range(0d, 24d)] public required double Hours { get; set; }
    }

    private static decimal CheckHours(double value)
    {
        decimal hours;
        try
        {
            hours = Math.Round(decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture), 2, MidpointRounding.ToEven);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw AppError.Field("hours", "Enter the hours as a number, like 1.5.");
        }
        if (hours <= 0 || hours > 24) throw AppError.Field("hours", "Enter between 0.25 and 24 hours.");
        return hours;
    }

    private static DateOnly Day(DateOnly? value, DateOnly today)
    {
        if (value is null) return today;
        if (value > today.AddDays(1)) throw AppError.Field("log_date", "Time can't be logged for a day that hasn't happened yet.");
        return value.Value;
    }

    private static string Note(string? value)
    {
        var note = Text.CleanLine(value ?? "");
        return note.Length > MaxNote ? note[..MaxNote] : note;
    }

    private static decimal SpanHours(TimeOnly start, TimeOnly end)
    {
        var minutes = (long)(end - start).TotalSeconds / 60;
        return Math.Round(minutes / 60m, 2, MidpointRounding.ToEven);
    }

    /// <summary>Python's "%g" for an hours figure: 1.5, 3, 0.25.</summary>
    public static string HoursText(decimal hours) => ((double)hours).ToString("G6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Set the optional start and end time of the work. With both, the hours are the time
    /// between them unless the hours were given too (a break taken in between, say).
    /// </summary>
    private static void ApplyTimes(TimeLog log, bool hasStart, TimeOnly? start, bool hasEnd, TimeOnly? end, bool hoursGiven)
    {
        if (hasStart) log.StartTime = start;
        if (hasEnd) log.EndTime = end;
        if (log.EndTime is not null && log.StartTime is null)
            throw AppError.Field("start_time", "Give the start time too, or leave the end time empty.");
        if (log.StartTime is { } from && log.EndTime is { } to)
        {
            if (to <= from) throw AppError.Field("end_time", "The end time must be after the start time.");
            var span = SpanHours(from, to);
            if (!hoursGiven) log.Hours = span;
            else if (log.Hours > span)
                throw AppError.Field("hours", $"That is more than the {span.ToString("0.00", CultureInfo.InvariantCulture)} h between the start and end time.");
        }
    }

    private static string Clock(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The time of day of the work: start and end joined by a dash, "from 10:00", or "".</summary>
    public static string WorkTime(TimeLog log) => WorkTime(log.StartTime, log.EndTime);

    public static string WorkTime(TimeOnly? startTime, TimeOnly? endTime)
    {
        if (startTime is not { } start) return "";
        return endTime is { } end ? $"{Clock(start)}\u2013{Clock(end)}" : $"from {Clock(start)}";
    }

    public static Dictionary<string, object?> LogOut(TimeLog log, User? user = null, object? issue = null)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = log.Id,
            ["issue_id"] = log.IssueId,
            ["user"] = user is not null ? Common.UserBrief(user) : new { id = log.UserId },
            ["log_date"] = log.LogDate,
            ["start_time"] = log.StartTime is { } start ? Clock(start) : null,
            ["end_time"] = log.EndTime is { } end ? Clock(end) : null,
            ["hours"] = (double)log.Hours,
            ["is_billable"] = log.IsBillable,
            ["note"] = log.Note,
            ["approval"] = log.Approval,
            ["decided_at"] = log.DecidedAt,
            ["created_at"] = log.CreatedAt,
        };
        if (issue is not null) output["issue"] = issue;
        return output;
    }

    public static async Task<Dictionary<string, object?>> ListForIssueAsync(PlanwiseDb db, Issue issue)
    {
        var logs = await db.TimeLogs.Where(t => t.IssueId == issue.Id)
            .OrderByDescending(t => t.LogDate).ThenByDescending(t => t.CreatedAt).ToListAsync();
        var users = await Common.UsersByIdAsync(db, logs.Select(l => l.UserId));
        return new Dictionary<string, object?>
        {
            ["items"] = logs.Select(l => LogOut(l, users.GetValueOrDefault(l.UserId))).ToList(),
            // Rejected entries stay listed, as a record, but do not count as logged (B-02).
            ["total_hours"] = (double)logs.Where(l => l.Approval != "rejected").Sum(l => l.Hours),
            ["billable_hours"] = (double)logs.Where(l => l.Approval != "rejected" && l.IsBillable).Sum(l => l.Hours),
            ["rejected_hours"] = (double)logs.Where(l => l.Approval == "rejected").Sum(l => l.Hours),
        };
    }

    public static async Task<Dictionary<string, object?>> AddLogAsync(Ctx ctx, TimeLogIn data)
    {
        var issue = ctx.Res<Issue>();
        Issues.RequireLive(issue);
        var today = ctx.Settings.Today();
        var hoursGiven = data.Hours is not null;
        if (!hoursGiven && (data.StartTime is null || data.EndTime is null))
            throw AppError.Field("hours", "Enter the hours, or a start and an end time.");
        var log = new TimeLog
        {
            ProjectId = ctx.P.Id,
            IssueId = issue.Id,
            UserId = ctx.Actor.UserId,
            LogDate = Day(data.LogDate, today),
            Hours = hoursGiven ? CheckHours(data.Hours!.Value) : 0m,
            IsBillable = data.IsBillable,
            Note = Note(data.Note),
        };
        ApplyTimes(log, true, data.StartTime, true, data.EndTime, hoursGiven);
        if (log.Hours <= 0) throw AppError.Field("end_time", "The end time must be after the start time.");
        ctx.Db.TimeLogs.Add(log);
        await ctx.Db.SaveChangesAsync();
        return LogOut(log, await ctx.Db.Users.FindAsync(ctx.Actor.UserId));
    }

    /// <summary>Authors change their own logs until they are approved; project admins may change any.</summary>
    private static TimeLog OwnOpen(Ctx ctx)
    {
        var log = ctx.Res<TimeLog>();
        if (log.UserId != ctx.Actor.UserId && !ctx.IsProjectAdmin) throw ctx.Deny(403, "not_own_time_log");
        if (log.Approval == "approved" && !ctx.IsProjectAdmin)
            throw new AppError("conflict", "This time is approved, so it can't be changed.");
        return log;
    }

    public static async Task<Dictionary<string, object?>> UpdateLogAsync(Ctx ctx, Patch<TimeLogPatch> patch)
    {
        var log = OwnOpen(ctx);
        var data = patch.Value;
        var today = ctx.Settings.Today();
        if (patch.Has("hours") && data.Hours is { } hours) log.Hours = CheckHours(hours);
        if (patch.Has("log_date") && data.LogDate is { } day) log.LogDate = Day(day, today);
        if (patch.Has("is_billable") && data.IsBillable is { } billable) log.IsBillable = billable;
        var hoursGiven = data.Hours is not null;
        if (patch.Has("start_time") || patch.Has("end_time") || (hoursGiven && log.StartTime is not null))
            ApplyTimes(log, patch.Has("start_time"), data.StartTime, patch.Has("end_time"), data.EndTime, hoursGiven);
        // A start and end less than a rounding step apart come to no time at all.
        if (log.Hours <= 0) throw AppError.Field("end_time", "The end time must be after the start time.");
        if (patch.Has("note")) log.Note = Note(data.Note);
        if (log.Approval == "rejected")
        {
            log.Approval = "pending";
            log.DecidedBy = null;
            log.DecidedAt = null;
        }
        log.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return LogOut(log, await ctx.Db.Users.FindAsync(log.UserId));
    }

    public static async Task DeleteLogAsync(Ctx ctx)
    {
        ctx.Db.TimeLogs.Remove(OwnOpen(ctx));
        await ctx.Db.SaveChangesAsync();
    }

    /// <summary>One timesheet cell: the person's total for a task on a day. Zero clears the cell.</summary>
    public static async Task<Dictionary<string, object?>> SetDayAsync(Ctx ctx, DateOnly logDate, double hours)
    {
        var issue = ctx.Res<Issue>();
        Issues.RequireLive(issue);
        var day = Day(logDate, ctx.Settings.Today());
        var actorId = ctx.Actor.UserId;
        var existing = await ctx.Db.TimeLogs.Where(t => t.IssueId == issue.Id && t.UserId == actorId && t.LogDate == day).ToListAsync();
        if (existing.Any(l => l.Approval == "approved"))
            throw new AppError("conflict", "This time is approved, so it can't be changed.");
        var wanted = decimal.Parse(hours.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        var billable = existing.Count > 0 ? existing[0].IsBillable : true;
        var note = existing.Count > 0 ? existing[0].Note : "";
        ctx.Db.TimeLogs.RemoveRange(existing);
        await ctx.Db.SaveChangesAsync();
        if (wanted > 0)
        {
            ctx.Db.TimeLogs.Add(new TimeLog
            {
                ProjectId = ctx.P.Id,
                IssueId = issue.Id,
                UserId = actorId,
                LogDate = day,
                Hours = CheckHours(hours),
                IsBillable = billable,
                Note = note,
            });
            await ctx.Db.SaveChangesAsync();
        }
        return new Dictionary<string, object?>
        {
            ["issue_id"] = issue.Id,
            ["log_date"] = day,
            ["hours"] = wanted > 0 ? (double)wanted : 0.0,
        };
    }

    // --- the weekly timesheet -----------------------------------------------------------------
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)); // Monday

    private static object IssueBrief(Issue issue, Project project, Status status) => new
    {
        id = issue.Id,
        key = Issues.IssueKey(project, issue),
        title = issue.Title,
        project = new { key = project.Key, name = project.Name },
        status = new { id = status.Id, name = status.Name, category = status.Category },
    };

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Assigned open tasks in live projects, due first (timesheet and home).</summary>
    public static IQueryable<Issue> MyOpenTasks(PlanwiseDb db, Actor actor) =>
        Issues.Filtered(db, actor, new IssueFilters { Assignee = "me", NotDone = true })
            .Where(i => db.Projects.Any(p => p.Id == i.ProjectId && !p.IsArchived));

    public static IQueryable<Issue> DueFirst(IQueryable<Issue> query) =>
        query.OrderBy(i => i.DueDate == null).ThenBy(i => i.DueDate).ThenBy(i => i.Priority);

    /// <summary>The actor's own week: a row per task they logged time on or are working on.</summary>
    public static async Task<Dictionary<string, object?>> TimesheetAsync(PlanwiseDb db, Actor actor, DateOnly anyDay)
    {
        var monday = WeekStart(anyDay);
        var days = Enumerable.Range(0, 7).Select(n => monday.AddDays(n)).ToList();
        var visible = Policy.VisibleProjectIds(db, actor);
        var first = days[0];
        var last = days[^1];
        var logs = await db.TimeLogs.Where(t => t.UserId == actor.UserId && t.LogDate >= first && t.LogDate <= last && visible.Contains(t.ProjectId))
            .ToListAsync();
        var assigned = await DueFirst(MyOpenTasks(db, actor)).Take(40).Select(i => i.Id).ToListAsync();
        var issueIds = logs.Select(l => l.IssueId).Concat(assigned).ToHashSet();
        var rowsByIssue = new Dictionary<Guid, Dictionary<string, object?>>();
        var cellsByIssue = new Dictionary<Guid, Dictionary<string, Dictionary<string, object?>>>();
        var totals = new Dictionary<Guid, double>();
        if (issueIds.Count > 0)
        {
            var rows = await (
                from i in db.Issues
                join p in db.Projects on i.ProjectId equals p.Id
                join s in db.Statuses on i.StatusId equals s.Id
                where issueIds.Contains(i.Id) && i.DeletedAt == null
                orderby p.Key, i.Number
                select new { Issue = i, Project = p, Status = s }).ToListAsync();
            foreach (var r in rows)
            {
                var cells = new Dictionary<string, Dictionary<string, object?>>();
                cellsByIssue[r.Issue.Id] = cells;
                totals[r.Issue.Id] = 0.0;
                rowsByIssue[r.Issue.Id] = new Dictionary<string, object?>
                {
                    ["issue"] = IssueBrief(r.Issue, r.Project, r.Status),
                    ["can_log"] = !r.Project.IsArchived,
                    ["cells"] = cells,
                    ["total"] = 0.0,
                };
            }
        }
        var dayTotals = days.ToDictionary(Iso, _ => 0.0);
        foreach (var log in logs)
        {
            if (!rowsByIssue.TryGetValue(log.IssueId, out var row)) continue;
            var key = Iso(log.LogDate);
            var cells = cellsByIssue[log.IssueId];
            if (!cells.TryGetValue(key, out var cell))
                cells[key] = cell = new Dictionary<string, object?> { ["hours"] = 0.0, ["approval"] = log.Approval };
            cell["hours"] = Math.Round((double)cell["hours"]! + (double)log.Hours, 2);
            if (log.Approval == "approved" || (string?)cell["approval"] == "approved") cell["approval"] = "approved";
            else if (log.Approval == "rejected") cell["approval"] = "rejected";
            if (log.Approval == "rejected") continue; // shown in its cell, but not counted in the totals (B-02)
            totals[log.IssueId] = Math.Round(totals[log.IssueId] + (double)log.Hours, 2);
            row["total"] = totals[log.IssueId];
            dayTotals[key] = Math.Round(dayTotals[key] + (double)log.Hours, 2);
        }
        return new Dictionary<string, object?>
        {
            ["week_start"] = monday,
            ["days"] = days,
            ["rows"] = rowsByIssue.Values.ToList(),
            ["day_totals"] = dayTotals,
            ["total"] = Math.Round(dayTotals.Values.Sum(), 2),
        };
    }

    // --- approval ---------------------------------------------------------------------------
    /// <summary>Projects where the actor decides on time: every project for a global admin.</summary>
    public static IQueryable<Guid> Administered(PlanwiseDb db, Actor actor) => actor.IsAdmin
        ? db.Projects.Select(p => p.Id)
        : db.ProjectMembers.Where(m => m.UserId == actor.UserId && m.Role == "admin").Select(m => m.ProjectId);

    public static async Task<Dictionary<string, object?>> ApprovalsAsync(PlanwiseDb db, Actor actor, string state = "pending")
    {
        var administered = Administered(db, actor);
        var rows = await (
            from t in db.TimeLogs
            join i in db.Issues on t.IssueId equals i.Id
            join p in db.Projects on t.ProjectId equals p.Id
            join s in db.Statuses on i.StatusId equals s.Id
            where administered.Contains(t.ProjectId) && t.Approval == state
            orderby t.LogDate descending, t.CreatedAt descending
            select new { Log = t, Issue = i, Project = p, Status = s }).Take(200).ToListAsync();
        var users = await Common.UsersByIdAsync(db, rows.Select(r => r.Log.UserId));
        var items = rows.Select(r => LogOut(r.Log, users.GetValueOrDefault(r.Log.UserId), IssueBrief(r.Issue, r.Project, r.Status))).ToList();
        return new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total_hours"] = rows.Count == 0 ? (object)0 : Math.Round(rows.Sum(r => (double)r.Log.Hours), 2),
        };
    }

    public static async Task<Dictionary<string, object?>> DecideAsync(Ctx ctx, bool approve)
    {
        var log = ctx.Res<TimeLog>();
        log.Approval = approve ? "approved" : "rejected";
        log.DecidedBy = ctx.Actor.UserId;
        log.DecidedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return LogOut(log, await ctx.Db.Users.FindAsync(log.UserId));
    }

    /// <summary>Logged hours per person, for the project dashboard.</summary>
    public static async Task<List<Dictionary<string, object?>>> HoursByPersonAsync(PlanwiseDb db, Guid projectId)
    {
        // Summed in the database: a busy project has tens of thousands of entries.
        var totals = (await db.TimeLogs.Where(t => t.ProjectId == projectId && t.Approval != "rejected")
                .GroupBy(t => t.UserId)
                .Select(g => new
                {
                    UserId = g.Key,
                    Total = g.Sum(t => t.Hours),
                    Billable = g.Sum(t => t.IsBillable ? t.Hours : 0m),
                })
                .ToListAsync())
            .ToDictionary(r => r.UserId, r => (Total: (double)r.Total, Billable: (double)r.Billable));
        var users = await Common.UsersByIdAsync(db, totals.Keys);
        return totals.Select(kv => new Dictionary<string, object?>
            {
                ["user"] = Common.UserBrief(users.GetValueOrDefault(kv.Key)),
                ["hours"] = Math.Round(kv.Value.Total, 2),
                ["billable_hours"] = Math.Round(kv.Value.Billable, 2),
            })
            .OrderBy(r => -(double)r["hours"]!).ToList();
    }
}
