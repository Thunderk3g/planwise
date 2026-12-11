using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// The Reports area: project status, all projects, and time by person (port of
/// app/services/report_pages.py).
///
/// Every report is one structure of named tables. The page, the printout and the CSV all read
/// that structure, so a figure is worked out in one place.
///
/// Two kinds of figure, labelled wherever they are shown:
///   position  how things stand when the report is made (completion, overdue work, open bugs,
///             estimated hours, hours logged to date)
///   activity  what happened inside the chosen period (hours logged, tasks created and finished)
/// Planwise keeps no daily history of progress, so no report rebuilds the state of a past day.
///
/// Who sees what:
///   project status  any member of the project; the CSV is for its project admins
///   all projects    the projects the reader can see; the CSV holds the ones they administer
///   time by person  everyone's hours in projects the reader administers, and the reader's own
///                   hours in the other projects they can see; the CSV holds administered projects
///
/// Numbers keep the kind the Python API gave them, because the CSV writes them as Python's
/// str() did: counts and percentages are whole numbers ("20"), hours are floats ("12.0"), and a
/// sum over no rows at all is the whole number 0.
/// </summary>
public static class ReportPages
{
    public const int DefaultPeriodDays = 30;
    public const int MaxPeriodDays = 366;
    public const int OverdueShown = 50;
    public const int EntryLimit = 2000;

    private static readonly string[] HoursDefinitions =
    [
        "Logged: every hour entered in the period, whatever its approval state.",
        "Approved, Pending and Rejected add up to Logged.",
        "Billable: logged hours marked billable. Billable and approved: the part of those hours "
        + "that a project admin has approved.",
        "Hours stay counted when their task is deleted later.",
    ];

    // --- the period -----------------------------------------------------------------------------

    /// <summary>Whole days, both ends included, in the Planwise time zone.</summary>
    public sealed record Period(DateOnly Start, DateOnly End, Settings Settings)
    {
        public DateTime StartsAt => Settings.LocalToUtc(Start);

        /// <summary>The first moment after the period.</summary>
        public DateTime EndsAt => Settings.LocalToUtc(End.AddDays(1));

        public Dictionary<string, object?> Out() => new() { ["start_date"] = Start, ["end_date"] = End };
    }

    /// <summary>The chosen period; with nothing chosen, the last 30 days up to today.</summary>
    public static Period PeriodOf(Settings settings, DateOnly? start, DateOnly? end)
    {
        var last = end ?? settings.Today();
        var first = start ?? last.AddDays(-(DefaultPeriodDays - 1));
        if (last < first) throw AppError.Field("end_date", "The end date must be on or after the start date.");
        if (last.DayNumber - first.DayNumber >= MaxPeriodDays) throw AppError.Field("start_date", "Choose a period of one year or less.");
        return new Period(first, last, settings);
    }

    // --- building blocks ------------------------------------------------------------------------

    /// <summary>A stored amount as the float the API writes: two decimal places.</summary>
    private static double Num(decimal? value) => (double)Math.Round(value ?? 0m, 2, MidpointRounding.ToEven);

    private static int Percent(int done, int total) =>
        total > 0 ? (int)Math.Round(100.0 * done / total, MidpointRounding.ToEven) : 0;

    /// <summary>94.0 -> "94 h", 51.4 -> "51.4 h".</summary>
    private static string H(object value)
    {
        var text = Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("0.00", CultureInfo.InvariantCulture);
        return text.TrimEnd('0').TrimEnd('.') + " h";
    }

    /// <summary>1 project, 2 projects.</summary>
    private static string Count(int number, string one, string? many = null) =>
        $"{number.ToString(CultureInfo.InvariantCulture)} {(number == 1 ? one : many ?? one + "s")}";

    private static Dictionary<string, string> Column(string key, string label, string kind = "text") =>
        new() { ["key"] = key, ["label"] = label, ["kind"] = kind };

    private static Dictionary<string, object?> Table(
        string id,
        string title,
        string basis,
        List<Dictionary<string, string>> columns,
        List<Dictionary<string, object?>> rows,
        Dictionary<string, object?>? total = null,
        string note = "",
        string empty = "") => new()
        {
            ["id"] = id,
            ["title"] = title,
            ["basis"] = basis,
            ["columns"] = columns,
            ["rows"] = rows,
            ["total"] = total,
            ["note"] = note,
            ["empty"] = empty,
        };

    private static Dictionary<string, object?> Figure(string label, object value, string kind, string basis, string detail = "") =>
        new() { ["label"] = label, ["value"] = value, ["kind"] = kind, ["basis"] = basis, ["detail"] = detail };

    private static readonly string[] HoursNames = ["logged", "approved", "pending", "rejected", "billable", "billable_approved"];

    private static List<Dictionary<string, string>> HoursColumns() =>
    [
        Column("logged", "Logged", "hours"),
        Column("approved", "Approved", "hours"),
        Column("pending", "Pending", "hours"),
        Column("rejected", "Rejected", "hours"),
        Column("billable", "Billable", "hours"),
        Column("billable_approved", "Billable and approved", "hours"),
    ];

    /// <summary>One time log split into the six hours columns, so the database can add them up.</summary>
    private sealed class SplitLog
    {
        public Guid UserId { get; init; }
        public Guid ProjectId { get; init; }
        public decimal Logged { get; init; }
        public decimal Approved { get; init; }
        public decimal Pending { get; init; }
        public decimal Rejected { get; init; }
        public decimal Billable { get; init; }
        public decimal BillableApproved { get; init; }
    }

    /// <summary>Six sums over time logs, in the order of <see cref="HoursNames"/>.</summary>
    private sealed class HoursSum
    {
        public Guid UserId { get; init; }
        public Guid ProjectId { get; init; }
        public decimal Logged { get; init; }
        public decimal Approved { get; init; }
        public decimal Pending { get; init; }
        public decimal Rejected { get; init; }
        public decimal Billable { get; init; }
        public decimal BillableApproved { get; init; }

        public decimal[] Values => [Logged, Approved, Pending, Rejected, Billable, BillableApproved];
    }

    private static IQueryable<SplitLog> Split(IQueryable<TimeLog> logs) => logs.Select(t => new SplitLog
    {
        UserId = t.UserId,
        ProjectId = t.ProjectId,
        // "Logged" leaves rejected time out; it has its own column (B-02).
        Logged = t.Approval != "rejected" ? t.Hours : 0m,
        Approved = t.Approval == "approved" ? t.Hours : 0m,
        Pending = t.Approval == "pending" ? t.Hours : 0m,
        Rejected = t.Approval == "rejected" ? t.Hours : 0m,
        Billable = t.IsBillable && t.Approval != "rejected" ? t.Hours : 0m,
        BillableApproved = t.IsBillable && t.Approval == "approved" ? t.Hours : 0m,
    });

    private static void PutHours(Dictionary<string, object?> row, decimal[] values)
    {
        for (var n = 0; n < HoursNames.Length; n++) row[HoursNames[n]] = Num(values[n]);
    }

    /// <summary>
    /// The sum of a column over the rows, rounded to two places. As in Python, whole numbers add
    /// up to a whole number and no rows at all add up to the whole number 0.
    /// </summary>
    private static object Add(IReadOnlyList<Dictionary<string, object?>> rows, string name)
    {
        if (rows.Count == 0 || rows.All(row => row[name] is int)) return rows.Sum(row => (int)row[name]!);
        var sum = rows.Sum(row => Convert.ToDecimal(row[name], CultureInfo.InvariantCulture));
        return (double)Math.Round(sum, 2, MidpointRounding.ToEven);
    }

    private static Dictionary<string, object?> AddHours(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var total = new Dictionary<string, object?>();
        foreach (var name in HoursNames) total[name] = Add(rows, name);
        return total;
    }

    private static Dictionary<string, object?> With(Dictionary<string, object?> first, Dictionary<string, object?> rest)
    {
        foreach (var (key, value) in rest) first[key] = value;
        return first;
    }

    private static string Person(User? user)
    {
        if (user is null) return "Someone";
        return user.IsActive ? user.DisplayName : $"{user.DisplayName} (deactivated)";
    }

    /// <summary>Lower case, compared by code unit: the order Python's sorted() gives text.</summary>
    private static string SortKey(object? text) => ((string)text!).ToLowerInvariant();

    private static double Logged(Dictionary<string, object?> row) => Convert.ToDouble(row["logged"], CultureInfo.InvariantCulture);

    private static async Task<Dictionary<string, object?>> FinishAsync(
        Dictionary<string, object?> report, PlanwiseDb db, Actor actor, Settings settings, Period period, long started, int projects, ILogger? log)
    {
        var user = await db.Users.FindAsync(actor.UserId);
        report["generated_at"] = DateTime.UtcNow;
        report["generated_by"] = user?.DisplayName ?? "";
        report["timezone"] = settings.Tz;
        report["period"] = period.Out();
        log?.LogInformation(
            "report built {Report} {Projects} {StartDate} {EndDate} {Rows} {Ms}",
            report["report"],
            projects,
            Cell(period.Start),
            Cell(period.End),
            Tables(report).Sum(table => Rows(table).Count),
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return report;
    }

    // --- project status -------------------------------------------------------------------------

    private sealed record PhaseTasks(int Leaves, int Done, decimal Estimate, int NoEstimate);

    public static async Task<Dictionary<string, object?>> ProjectStatusAsync(
        PlanwiseDb db, Actor actor, Settings settings, Project project, string? role, DateOnly? start, DateOnly? end, ILogger? log = null)
    {
        var started = Stopwatch.GetTimestamp();
        var period = PeriodOf(settings, start, end);
        var today = settings.Today();
        var projectId = project.Id;
        var live =
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where i.ProjectId == projectId && i.DeletedAt == null
            select new { Issue = i, Status = s };

        // Position: tasks and estimates per phase. Tasks in a list outside any phase, or in no
        // list at all, come back under no phase (kept here under the empty id). A leaf has no
        // live sub-task: progress counts leaves. A task's own estimate counts unless one of its
        // live sub-tasks carries an estimate.
        var tasksByPhase = await (
            from r in live
            join l in db.TaskLists on r.Issue.TaskListId equals (Guid?)l.Id into lists
            from l in lists.DefaultIfEmpty()
            select new
            {
                PhaseId = l == null ? null : l.PhaseId,
                Done = r.Status.Category == "done",
                r.Issue.EstimateHours,
                IsLeaf = !db.Issues.Any(c => c.ParentTaskId == r.Issue.Id && c.DeletedAt == null),
                OwnEstimate = !db.Issues.Any(c => c.ParentTaskId == r.Issue.Id && c.DeletedAt == null && c.EstimateHours > 0),
            }
            into t
            group t by t.PhaseId
            into g
            select new
            {
                PhaseId = g.Key,
                Leaves = g.Count(t => t.IsLeaf),
                Done = g.Count(t => t.IsLeaf && t.Done),
                Estimate = g.Sum(t => t.OwnEstimate ? t.EstimateHours ?? 0m : 0m),
                NoEstimate = g.Count(t => t.IsLeaf && t.EstimateHours == null),
            }).ToDictionaryAsync(r => r.PhaseId ?? Guid.Empty, r => new PhaseTasks(r.Leaves, r.Done, r.Estimate, r.NoEstimate));
        var loggedByPhase = await (
            from t in db.TimeLogs
            join i in db.Issues on t.IssueId equals i.Id
            join l in db.TaskLists on i.TaskListId equals (Guid?)l.Id into lists
            from l in lists.DefaultIfEmpty()
            where t.ProjectId == projectId && t.Approval != "rejected"
            group t.Hours by l == null ? null : l.PhaseId
            into g
            select new { PhaseId = g.Key, Hours = g.Sum() }).ToDictionaryAsync(r => r.PhaseId ?? Guid.Empty, r => r.Hours);
        var phases = await db.Phases.Where(p => p.ProjectId == projectId).OrderBy(p => p.Position).ThenBy(p => p.Name).ToListAsync();
        var owners = await Common.UsersByIdAsync(db, phases.Select(p => p.OwnerId));

        Dictionary<string, object?> PhaseRow(string name, Guid phaseId, string owner = "", DateOnly? startDate = null, DateOnly? endDate = null)
        {
            var tasks = tasksByPhase.GetValueOrDefault(phaseId) ?? new PhaseTasks(0, 0, 0m, 0);
            return new Dictionary<string, object?>
            {
                ["phase"] = name,
                ["owner"] = owner,
                ["start_date"] = startDate,
                ["end_date"] = endDate,
                ["done"] = tasks.Done,
                ["tasks"] = tasks.Leaves,
                ["percent"] = Percent(tasks.Done, tasks.Leaves),
                ["estimated"] = Num(tasks.Estimate),
                ["logged"] = Num(loggedByPhase.GetValueOrDefault(phaseId)),
            };
        }

        var phaseRows = phases.Select(phase => PhaseRow(
            phase.Name,
            phase.Id,
            phase.OwnerId is { } ownerId && owners.TryGetValue(ownerId, out var owner) ? Person(owner) : "",
            phase.StartDate,
            phase.EndDate)).ToList();
        if (tasksByPhase.ContainsKey(Guid.Empty) || loggedByPhase.ContainsKey(Guid.Empty))
            phaseRows.Add(PhaseRow("Outside any phase", Guid.Empty));
        var taskCount = (int)Add(phaseRows, "tasks");
        var doneCount = (int)Add(phaseRows, "done");
        var estimated = Add(phaseRows, "estimated");
        var loggedToDate = Add(phaseRows, "logged");
        var noEstimate = tasksByPhase.Values.Sum(t => t.NoEstimate);

        // Position: overdue work.
        var overdue = live.Where(r => r.Status.Category != "done" && r.Issue.DueDate < today);
        var overdueCount = await overdue.CountAsync();
        var overdueRows = (await (
            from r in overdue
            join u in db.Users on r.Issue.AssigneeId equals (Guid?)u.Id into users
            from u in users.DefaultIfEmpty()
            orderby r.Issue.DueDate, r.Issue.Number
            select new { r.Issue.Number, r.Issue.Title, Assignee = u == null ? null : u.DisplayName, Status = r.Status.Name, r.Issue.DueDate })
            .Take(OverdueShown).ToListAsync())
            .Select(r => new Dictionary<string, object?>
            {
                ["key"] = $"{project.Key}-{r.Number.ToString(CultureInfo.InvariantCulture)}",
                ["title"] = r.Title,
                ["assignee"] = string.IsNullOrEmpty(r.Assignee) ? "Unassigned" : r.Assignee,
                ["status"] = r.Status,
                ["due_date"] = r.DueDate,
                ["days_late"] = today.DayNumber - r.DueDate!.Value.DayNumber,
            }).ToList();

        // Bugs (position and activity) and tasks created and finished (activity), in one pass.
        var from = period.StartsAt;
        var until = period.EndsAt;
        var counts = await (
            from r in live
            select new
            {
                IsBug = r.Issue.Type == "bug",
                Open = r.Status.Category != "done",
                Urgent = r.Issue.Priority <= 2,
                Created = r.Issue.CreatedAt >= @from && r.Issue.CreatedAt < until,
                Finished = r.Status.Category == "done" && r.Issue.ResolvedAt >= @from && r.Issue.ResolvedAt < until,
            }
            into c
            group c by 1
            into g
            select new
            {
                OpenBugs = g.Count(c => c.IsBug && c.Open),
                UrgentBugs = g.Count(c => c.IsBug && c.Open && c.Urgent),
                BugsOpened = g.Count(c => c.IsBug && c.Created),
                BugsFixed = g.Count(c => c.IsBug && c.Finished),
                Created = g.Count(c => c.Created),
                Finished = g.Count(c => c.Finished),
            }).FirstOrDefaultAsync();

        // Activity: hours logged in the period, per person.
        var peopleHours = await (
            from t in Split(db.TimeLogs.Where(t => t.ProjectId == projectId && t.LogDate >= period.Start && t.LogDate <= period.End))
            group t by t.UserId
            into g
            select new HoursSum
            {
                UserId = g.Key,
                Logged = g.Sum(t => t.Logged),
                Approved = g.Sum(t => t.Approved),
                Pending = g.Sum(t => t.Pending),
                Rejected = g.Sum(t => t.Rejected),
                Billable = g.Sum(t => t.Billable),
                BillableApproved = g.Sum(t => t.BillableApproved),
            }).ToListAsync();
        var people = await Common.UsersByIdAsync(db, peopleHours.Select(r => r.UserId));
        var hoursRows = peopleHours.Select(r =>
            {
                var row = new Dictionary<string, object?> { ["person"] = Person(people.GetValueOrDefault(r.UserId)) };
                PutHours(row, r.Values);
                return row;
            })
            .OrderByDescending(Logged).ThenBy(row => SortKey(row["person"]), StringComparer.Ordinal).ToList();
        var hoursTotal = AddHours(hoursRows);

        var report = new Dictionary<string, object?>
        {
            ["report"] = "project_status",
            ["title"] = $"Project status: {project.Name}",
            ["project"] = new Dictionary<string, object?> { ["key"] = project.Key, ["name"] = project.Name },
            ["scope"] = $"{project.Key} · {project.Name}",
            ["can_export"] = role == "admin",
            ["summary"] = new List<Dictionary<string, object?>>
            {
                Figure("Complete", Percent(doneCount, taskCount), "percent", "position", $"{doneCount} of {taskCount} tasks done"),
                Figure("Overdue tasks", overdueCount, "number", "position"),
                Figure("Open bugs", counts?.OpenBugs ?? 0, "number", "position", $"{counts?.UrgentBugs ?? 0} high priority"),
                Figure("Estimated hours", estimated, "hours", "position", $"{Count(noEstimate, "task")} with no estimate"),
                Figure("Hours logged to date", loggedToDate, "hours", "position"),
                Figure("Hours logged", hoursTotal["logged"]!, "hours", "activity", $"{H(hoursTotal["approved"]!)} approved, {H(hoursTotal["pending"]!)} pending"),
                Figure("Tasks created", counts?.Created ?? 0, "number", "activity"),
                Figure("Tasks finished", counts?.Finished ?? 0, "number", "activity"),
                Figure("Bugs opened", counts?.BugsOpened ?? 0, "number", "activity"),
                Figure("Bugs fixed", counts?.BugsFixed ?? 0, "number", "activity"),
            },
            ["tables"] = new List<Dictionary<string, object?>>
            {
                Table(
                    "phases",
                    "Phases",
                    "position",
                    [
                        Column("phase", "Phase"),
                        Column("owner", "Owner"),
                        Column("start_date", "Start", "date"),
                        Column("end_date", "End", "date"),
                        Column("done", "Done", "number"),
                        Column("tasks", "Tasks", "number"),
                        Column("percent", "Complete", "percent"),
                        Column("estimated", "Estimated", "hours"),
                        Column("logged", "Logged to date", "hours"),
                    ],
                    phaseRows,
                    total: new Dictionary<string, object?>
                    {
                        ["phase"] = "Whole project",
                        ["done"] = doneCount,
                        ["tasks"] = taskCount,
                        ["percent"] = Percent(doneCount, taskCount),
                        ["estimated"] = estimated,
                        ["logged"] = loggedToDate,
                    },
                    empty: "This project has no tasks yet."),
                Table(
                    "overdue",
                    "Overdue tasks",
                    "position",
                    [
                        Column("key", "Key", "issue"),
                        Column("title", "Task"),
                        Column("assignee", "Assigned to"),
                        Column("status", "Status"),
                        Column("due_date", "Due", "date"),
                        Column("days_late", "Days late", "number"),
                    ],
                    overdueRows,
                    note: overdueCount > overdueRows.Count ? $"The {OverdueShown} most overdue of {overdueCount}." : "",
                    empty: "Nothing is overdue."),
                Table(
                    "hours",
                    "Hours by person",
                    "activity",
                    [Column("person", "Person"), .. HoursColumns()],
                    hoursRows,
                    total: hoursRows.Count > 0 ? With(new Dictionary<string, object?> { ["person"] = "Total" }, hoursTotal) : null,
                    empty: "No hours were logged in this period."),
            },
            ["definitions"] = (List<string>)
            [
                "Complete: finished tasks out of all tasks, where a task with sub-tasks is counted "
                + "through its sub-tasks. Bugs and other item types count as tasks.",
                "Overdue: not finished and due before today.",
                "Estimated: the sum of task estimates. A task's own estimate is left out when its "
                + "sub-tasks carry estimates. Tasks with no estimate add nothing.",
                "Tasks finished and bugs fixed: items that are finished now and were finished "
                + "inside the period. An item reopened since then is not counted.",
                .. HoursDefinitions,
            ],
        };
        return await FinishAsync(report, db, actor, settings, period, started, 1, log);
    }

    // --- all projects ---------------------------------------------------------------------------

    public static async Task<Dictionary<string, object?>> AllProjectsAsync(
        PlanwiseDb db, Actor actor, Settings settings, DateOnly? start, DateOnly? end, bool administeredOnly = false, ILogger? log = null)
    {
        var started = Stopwatch.GetTimestamp();
        var period = PeriodOf(settings, start, end);
        var today = settings.Today();
        var administers = await Timelogs.Administered(db, actor).AnyAsync();
        var wanted = administeredOnly ? Timelogs.Administered(db, actor) : Policy.VisibleProjectIds(db, actor);
        var projects = await db.Projects.Where(p => wanted.Contains(p.Id) && !p.IsArchived).OrderBy(p => p.Name.ToLower()).ToListAsync();
        var ids = projects.Select(p => p.Id).ToList();
        var described = await Projects.DescribeAsync(db, projects);

        var issueCounts = new Dictionary<Guid, (int Overdue, int Bugs, decimal Estimate)>();
        var logged = new Dictionary<Guid, decimal>();
        var inPeriod = new Dictionary<Guid, (decimal Hours, decimal Approved)>();
        if (ids.Count > 0)
        {
            var counted = await (
                from i in db.Issues
                join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
                where ids.Contains(i.ProjectId) && i.DeletedAt == null
                select new
                {
                    i.ProjectId,
                    Open = s.Category != "done",
                    Late = i.DueDate < today,
                    IsBug = i.Type == "bug",
                    i.EstimateHours,
                    OwnEstimate = !db.Issues.Any(c => c.ParentTaskId == i.Id && c.DeletedAt == null && c.EstimateHours > 0),
                }
                into t
                group t by t.ProjectId
                into g
                select new
                {
                    ProjectId = g.Key,
                    Overdue = g.Count(t => t.Open && t.Late),
                    Bugs = g.Count(t => t.Open && t.IsBug),
                    Estimate = g.Sum(t => t.OwnEstimate ? t.EstimateHours ?? 0m : 0m),
                }).ToListAsync();
            foreach (var row in counted) issueCounts[row.ProjectId] = (row.Overdue, row.Bugs, row.Estimate);
            logged = await db.TimeLogs.Where(t => ids.Contains(t.ProjectId) && t.Approval != "rejected")
                .GroupBy(t => t.ProjectId).Select(g => new { g.Key, Hours = g.Sum(t => t.Hours) })
                .ToDictionaryAsync(r => r.Key, r => r.Hours);
            var sums = await (
                from t in Split(db.TimeLogs.Where(t => ids.Contains(t.ProjectId) && t.LogDate >= period.Start && t.LogDate <= period.End))
                group t by t.ProjectId
                into g
                select new { ProjectId = g.Key, Hours = g.Sum(t => t.Logged), Approved = g.Sum(t => t.Approved) }).ToListAsync();
            foreach (var row in sums) inPeriod[row.ProjectId] = (row.Hours, row.Approved);
        }

        var rows = new List<Dictionary<string, object?>>();
        foreach (var project in projects)
        {
            var extra = Json.ToNode(described[project.Id])!;
            var (overdue, bugs, estimate) = issueCounts.GetValueOrDefault(project.Id);
            var (hours, approved) = inPeriod.GetValueOrDefault(project.Id);
            rows.Add(new Dictionary<string, object?>
            {
                ["key"] = project.Key,
                ["project"] = project.Name,
                ["group"] = (string?)extra["group"]?["name"] ?? "",
                ["owner"] = (string?)extra["owner"]?["display_name"] ?? "",
                ["start_date"] = project.StartDate,
                ["end_date"] = project.EndDate,
                ["done"] = (int)extra["done_count"]!,
                ["tasks"] = (int)extra["task_count"]!,
                ["percent"] = (int)extra["percent_complete"]!,
                ["overdue"] = overdue,
                ["open_bugs"] = bugs,
                ["estimated"] = Num(estimate),
                ["logged"] = Num(logged.GetValueOrDefault(project.Id)),
                ["period_hours"] = Num(hours),
                ["period_approved"] = Num(approved),
            });
        }

        var totalTasks = (int)Add(rows, "tasks");
        var totalDone = (int)Add(rows, "done");
        var count = rows.Count;
        var scope = administeredOnly
            ? $"{Count(count, "project")} you administer. Archived projects are left out."
            : $"{Count(count, "project")} you can see. Archived projects are left out.";
        var report = new Dictionary<string, object?>
        {
            ["report"] = "all_projects",
            ["title"] = "All projects",
            ["scope"] = scope,
            ["can_export"] = administers,
            ["summary"] = new List<Dictionary<string, object?>>
            {
                Figure("Projects", count, "number", "position"),
                Figure("Complete", Percent(totalDone, totalTasks), "percent", "position", $"{totalDone} of {totalTasks} tasks done"),
                Figure("Overdue tasks", Add(rows, "overdue"), "number", "position"),
                Figure("Open bugs", Add(rows, "open_bugs"), "number", "position"),
                Figure("Hours logged", Add(rows, "period_hours"), "hours", "activity", $"{H(Add(rows, "period_approved"))} approved"),
            },
            ["tables"] = new List<Dictionary<string, object?>>
            {
                Table(
                    "projects",
                    "Projects",
                    "position",
                    [
                        Column("key", "Key", "project"),
                        Column("project", "Project"),
                        Column("group", "Group"),
                        Column("owner", "Owner"),
                        Column("start_date", "Start", "date"),
                        Column("end_date", "End", "date"),
                        Column("done", "Done", "number"),
                        Column("tasks", "Tasks", "number"),
                        Column("percent", "Complete", "percent"),
                        Column("overdue", "Overdue", "number"),
                        Column("open_bugs", "Open bugs", "number"),
                        Column("estimated", "Estimated", "hours"),
                        Column("logged", "Logged to date", "hours"),
                        Column("period_hours", "Logged in period", "hours"),
                        Column("period_approved", "Approved in period", "hours"),
                    ],
                    rows,
                    total: rows.Count > 0
                        ? new Dictionary<string, object?>
                        {
                            ["key"] = "",
                            ["project"] = $"Total, {Count(count, "project")}",
                            ["done"] = totalDone,
                            ["tasks"] = totalTasks,
                            ["percent"] = Percent(totalDone, totalTasks),
                            ["overdue"] = Add(rows, "overdue"),
                            ["open_bugs"] = Add(rows, "open_bugs"),
                            ["estimated"] = Add(rows, "estimated"),
                            ["logged"] = Add(rows, "logged"),
                            ["period_hours"] = Add(rows, "period_hours"),
                            ["period_approved"] = Add(rows, "period_approved"),
                        }
                        : null,
                    note: "Logged in period and Approved in period follow the chosen period. "
                        + "Every other column shows the position now.",
                    empty: "There are no projects to show."),
            },
            ["definitions"] = (List<string>)
            [
                "The totals cover only the projects listed here, not the whole organisation.",
                "Complete: finished tasks out of all tasks, where a task with sub-tasks is counted "
                + "through its sub-tasks.",
                "Overdue: not finished and due before today. Open bugs: bugs that are not finished.",
                "Estimated: the sum of task estimates; tasks with no estimate add nothing.",
                "Hours stay counted when their task is deleted later.",
            ],
        };
        return await FinishAsync(report, db, actor, settings, period, started, count, log);
    }

    // --- time by person -------------------------------------------------------------------------

    public static async Task<Dictionary<string, object?>> TimeByPersonAsync(
        PlanwiseDb db,
        Actor actor,
        Settings settings,
        DateOnly? start,
        DateOnly? end,
        string? projectKey = null,
        Guid? person = null,
        bool administeredOnly = false,
        ILogger? log = null)
    {
        var started = Stopwatch.GetTimestamp();
        var period = PeriodOf(settings, start, end);
        var administered = Timelogs.Administered(db, actor);
        var administeredCount = await administered.CountAsync();
        var visible = Policy.VisibleProjectIds(db, actor);
        var me = actor.UserId;
        var logs = db.TimeLogs.Where(t => t.LogDate >= period.Start && t.LogDate <= period.End);
        logs = administeredOnly
            ? logs.Where(t => administered.Contains(t.ProjectId))
            : logs.Where(t => administered.Contains(t.ProjectId) || (t.UserId == me && visible.Contains(t.ProjectId)));
        Project? chosen = null;
        if (!string.IsNullOrEmpty(projectKey))
        {
            var key = projectKey.Trim().ToUpperInvariant();
            chosen = await db.Projects.FirstOrDefaultAsync(p => p.Key == key && visible.Contains(p.Id)) ?? throw new AppError("not_found");
            var chosenId = chosen.Id;
            logs = logs.Where(t => t.ProjectId == chosenId);
        }
        User? chosenPerson = null;
        if (person is { } personId)
        {
            chosenPerson = await db.Users.FindAsync(personId) ?? throw new AppError("not_found");
            logs = logs.Where(t => t.UserId == personId);
        }

        var found = await (
            from t in Split(logs)
            group t by new { t.UserId, t.ProjectId }
            into g
            select new HoursSum
            {
                UserId = g.Key.UserId,
                ProjectId = g.Key.ProjectId,
                Logged = g.Sum(t => t.Logged),
                Approved = g.Sum(t => t.Approved),
                Pending = g.Sum(t => t.Pending),
                Rejected = g.Sum(t => t.Rejected),
                Billable = g.Sum(t => t.Billable),
                BillableApproved = g.Sum(t => t.BillableApproved),
            }).ToListAsync();
        var users = await Common.UsersByIdAsync(db, found.Select(r => r.UserId));
        var projectIds = found.Select(r => r.ProjectId).Distinct().ToList();
        var projects = projectIds.Count > 0
            ? await db.Projects.Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id)
            : [];
        var detailed = found.Select(r =>
            {
                var row = new Dictionary<string, object?>
                {
                    ["person"] = Person(users.GetValueOrDefault(r.UserId)),
                    ["key"] = projects[r.ProjectId].Key,
                    ["project"] = projects[r.ProjectId].Name,
                };
                PutHours(row, r.Values);
                return (r.UserId, Row: row);
            })
            .OrderBy(r => SortKey(r.Row["person"]), StringComparer.Ordinal).ThenBy(r => (string)r.Row["key"]!, StringComparer.Ordinal).ToList();
        var detail = detailed.Select(r => r.Row).ToList();
        // One row per person, in the order each person first appears above; the sort below is
        // stable, so people with the same hours and name keep that order.
        var byPerson = new List<List<Dictionary<string, object?>>>();
        var place = new Dictionary<Guid, int>();
        foreach (var (userId, row) in detailed)
        {
            if (!place.TryGetValue(userId, out var at))
            {
                place[userId] = at = byPerson.Count;
                byPerson.Add([]);
            }
            byPerson[at].Add(row);
        }
        var people = byPerson.Select(rows => With(
                new Dictionary<string, object?> { ["person"] = rows[0]["person"], ["projects"] = rows.Count }, AddHours(rows)))
            .OrderByDescending(Logged).ThenBy(row => SortKey(row["person"]), StringComparer.Ordinal).ToList();
        var total = AddHours(detail);

        string scope;
        if (actor.IsAdmin) scope = "Everyone's hours in every project.";
        else if (administeredOnly) scope = $"Everyone's hours in the {Count(administeredCount, "project")} you administer.";
        else if (administeredCount > 0)
            scope = $"Everyone's hours in the {Count(administeredCount, "project")} you administer, "
                + "and your own hours in the other projects you can see.";
        else scope = "Your own hours. Project admins see everyone's hours for their projects.";
        if (chosen is not null) scope = $"{chosen.Key} · {chosen.Name}. {scope}";
        if (chosenPerson is not null) scope = $"{chosenPerson.DisplayName} only. {scope}";
        var (entries, more) = await TimeEntriesAsync(db, logs, settings);

        var report = new Dictionary<string, object?>
        {
            ["report"] = "time_by_person",
            ["title"] = "Time by person",
            ["project"] = chosen is null ? null : new Dictionary<string, object?> { ["key"] = chosen.Key, ["name"] = chosen.Name },
            ["scope"] = scope,
            ["can_export"] = administeredCount > 0,
            ["summary"] = new List<Dictionary<string, object?>>
            {
                Figure("Hours logged", total["logged"]!, "hours", "activity", Count(people.Count, "person", "people")),
                Figure("Approved", total["approved"]!, "hours", "activity"),
                Figure("Pending approval", total["pending"]!, "hours", "activity"),
                Figure("Rejected", total["rejected"]!, "hours", "activity"),
                Figure("Billable", total["billable"]!, "hours", "activity", $"{H(total["billable_approved"]!)} approved"),
            },
            ["tables"] = new List<Dictionary<string, object?>>
            {
                Table(
                    "people",
                    "By person",
                    "activity",
                    [Column("person", "Person"), Column("projects", "Projects", "number"), .. HoursColumns()],
                    people,
                    total: people.Count > 0 ? With(new Dictionary<string, object?> { ["person"] = "Total" }, total) : null,
                    empty: "No hours were logged in this period."),
                Table(
                    "detail",
                    "By person and project",
                    "activity",
                    [Column("person", "Person"), Column("key", "Key", "project"), Column("project", "Project"), .. HoursColumns()],
                    detail,
                    total: detail.Count > 0 ? With(new Dictionary<string, object?> { ["person"] = "Total" }, total) : null,
                    empty: "No hours were logged in this period."),
                Table(
                    "entries",
                    "Time entries: who worked on what, and when",
                    "activity",
                    [
                        Column("log_date", "Date", "date"),
                        Column("work_time", "Time", "time"),
                        Column("person", "Person"),
                        Column("project", "Project"),
                        Column("key", "Key", "issue"),
                        Column("task", "Task"),
                        Column("hours", "Hours", "hours"),
                        Column("billable", "Billable"),
                        Column("approval", "Approval"),
                        Column("note", "Note"),
                        Column("logged_at", "Entered at", "time"),
                    ],
                    entries,
                    note: more
                        ? $"Showing the latest {EntryLimit.ToString("N0", CultureInfo.InvariantCulture)} entries. Choose a shorter period, a "
                            + "project or a person to see the rest."
                        : "Time: when on the day the work was done, as the person entered it. "
                            + "Entered at: when they logged it in Planwise. Rejected entries are listed "
                            + "but not counted in the hours above.",
                    empty: "No hours were logged in this period."),
            },
            ["definitions"] = (List<string>)
            [
                "A person's total covers only the projects named in the line under the title.",
                .. HoursDefinitions,
                "Planwise records hours, not rates, so this report shows no money.",
            ],
        };
        return await FinishAsync(report, db, actor, settings, period, started, projectIds.Count, log);
    }

    private static string ApprovalLabel(string approval) => approval switch
    {
        "approved" => "Approved",
        "pending" => "Pending",
        "rejected" => "Rejected",
        _ => approval,
    };

    /// <summary>11 Dec 2026, 14:05.</summary>
    private static string Entered(DateTime when) =>
        when.Day.ToString(CultureInfo.InvariantCulture) + when.ToString(" MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// One row per time entry, newest first: the day and time of the work, who, which project
    /// and task, how long, the entry's note, and when it was entered.
    /// </summary>
    private static async Task<(List<Dictionary<string, object?>> Entries, bool More)> TimeEntriesAsync(
        PlanwiseDb db, IQueryable<TimeLog> logs, Settings settings)
    {
        var rows = await (
            from t in logs
            join i in db.Issues on t.IssueId equals i.Id
            join p in db.Projects on t.ProjectId equals p.Id
            join u in db.Users on t.UserId equals u.Id
            orderby t.LogDate descending, t.StartTime == null, t.StartTime descending, t.CreatedAt descending
            select new
            {
                t.LogDate,
                t.StartTime,
                t.EndTime,
                t.Hours,
                t.IsBillable,
                t.Approval,
                t.Note,
                t.CreatedAt,
                i.Number,
                i.Title,
                p.Key,
                ProjectName = p.Name,
                u.DisplayName,
            }).Take(EntryLimit + 1).ToListAsync();
        var entries = rows.Take(EntryLimit).Select(r => new Dictionary<string, object?>
        {
            ["log_date"] = Cell(r.LogDate),
            ["work_time"] = Timelogs.WorkTime(r.StartTime, r.EndTime),
            ["person"] = r.DisplayName,
            ["project"] = r.ProjectName,
            ["key"] = $"{r.Key}-{r.Number.ToString(CultureInfo.InvariantCulture)}",
            ["task"] = r.Title,
            ["hours"] = Num(r.Hours),
            ["billable"] = r.IsBillable ? "Yes" : "No",
            ["approval"] = ApprovalLabel(r.Approval),
            ["note"] = r.Note,
            ["logged_at"] = Entered(settings.ToLocal(r.CreatedAt)),
        }).ToList();
        return (entries, rows.Count > EntryLimit);
    }

    // --- CSV ------------------------------------------------------------------------------------

    private static List<Dictionary<string, object?>> Tables(Dictionary<string, object?> report) =>
        (List<Dictionary<string, object?>>)report["tables"]!;

    private static List<Dictionary<string, object?>> Rows(Dictionary<string, object?> table) =>
        (List<Dictionary<string, object?>>)table["rows"]!;

    /// <summary>A float as Python's repr() writes it: 12.0, 3.5, 1e+16.</summary>
    public static string PythonFloat(double value) => Json.PythonFloat(value);

    /// <summary>A value as Python's str() writes it into a CSV cell.</summary>
    public static string Cell(object? value) => value switch
    {
        null => "",
        string text => text,
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double number => PythonFloat(number),
        bool flag => flag ? "True" : "False",
        IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    private static string Basis(object? basis) => (string?)basis == "position" ? "As of now" : "In the period";

    /// <summary>
    /// The whole report as one CSV file: a heading, then each table under its own title.
    /// No report writes a negative number, so the formula guard never changes a figure.
    /// </summary>
    public static string ToCsv(Dictionary<string, object?> report)
    {
        var buffer = new StringBuilder(Reports.Bom);
        void Line(params object?[] cells) => Reports.WriteRow(buffer, cells.Select(cell => Reports.SafeCell(Cell(cell))));

        var span = (Dictionary<string, object?>)report["period"]!;
        Line(report["title"]);
        Line("Period", span["start_date"], span["end_date"]);
        Line("Generated", ((DateTime)report["generated_at"]!).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC", report["generated_by"]);
        Line("Covers", report["scope"]);
        Line();
        Line("Summary", "Value", "Basis", "Note");
        foreach (var figure in (List<Dictionary<string, object?>>)report["summary"]!)
            Line(figure["label"], figure["value"], Basis(figure["basis"]), figure["detail"]);
        foreach (var table in Tables(report))
        {
            var columns = (List<Dictionary<string, string>>)table["columns"]!;
            Line();
            Line(table["title"], Basis(table["basis"]));
            Line(columns.Select(column => (object?)column["label"]).ToArray());
            var rows = Rows(table).AsEnumerable();
            if (table["total"] is Dictionary<string, object?> total) rows = rows.Append(total);
            foreach (var row in rows)
                Line(columns.Select(column => row.GetValueOrDefault(column["key"])).ToArray());
        }
        return buffer.ToString();
    }

    public static string CsvName(Dictionary<string, object?> report)
    {
        var span = (Dictionary<string, object?>)report["period"]!;
        var name = ((string)report["report"]!).Replace('_', '-');
        if (report.GetValueOrDefault("project") is Dictionary<string, object?> project)
            name += "-" + ((string)project["key"]!).ToLowerInvariant();
        return $"planwise-{name}-{Cell(span["start_date"])}-to-{Cell(span["end_date"])}.csv";
    }
}
