using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Planning: phases, task lists, the project outline with roll-up, dependencies and the
/// project's documents (port of app/services/planning.py).
///
/// Roll-up is computed on read and stored nowhere. The rule is the same everywhere:
/// progress = finished leaf tasks / leaf tasks, where a leaf is a task with no live sub-tasks.
/// Hours and dates roll up from sub-task to task, task list, phase and project.
/// </summary>
public static partial class Planning
{
    public const int OutlineLimit = 500;

    // --- roll-up ----------------------------------------------------------------------------
    /// <summary>The facts of one serialised task that roll-up needs.</summary>
    public sealed record TaskFacts(
        Guid Id, int SubtaskTotal, string Category, Guid? ParentTaskId, double? EstimateHours,
        DateOnly? StartDate, DateOnly? DueDate, double LoggedHours, Guid? TaskListId);

    public static TaskFacts Facts(Issue issue, Issues.Lookup lookup) => new(
        issue.Id,
        lookup.Subtasks.TryGetValue(issue.Id, out var sub) ? sub.Total : 0,
        lookup.Statuses[issue.StatusId].Category,
        issue.ParentTaskId is { } p && lookup.Parents.ContainsKey(p) ? p : null,
        issue.EstimateHours is { } e ? (double)e : null,
        issue.StartDate,
        issue.DueDate,
        (double)lookup.Logged.GetValueOrDefault(issue.Id),
        issue.TaskListId is { } t && lookup.TaskLists.ContainsKey(t) ? t : null);

    /// <summary>Progress, hours and dates for a set of tasks.</summary>
    public static Dictionary<string, object?> Rollup(IEnumerable<TaskFacts> source)
    {
        var tasks = source.ToList();
        var leaves = tasks.Where(t => t.SubtaskTotal == 0).ToList();
        var done = leaves.Count(t => t.Category == "done");
        // A parent's own estimate counts only when none of its sub-tasks carries one.
        var covered = tasks.Where(t => t.ParentTaskId is not null && t.EstimateHours is > 0 or < 0)
            .Select(t => t.ParentTaskId!.Value).ToHashSet();
        var estimated = tasks.Where(t => t.EstimateHours is > 0 or < 0 && !covered.Contains(t.Id)).ToList();
        var estimate = estimated.Sum(t => t.EstimateHours!.Value);
        var dated = tasks.Where(t => t.StartDate is not null || t.DueDate is not null).ToList();
        var starts = dated.Select(t => (t.StartDate ?? t.DueDate)!.Value).ToList();
        var ends = dated.Select(t => (t.DueDate ?? t.StartDate)!.Value).ToList();
        return new Dictionary<string, object?>
        {
            ["task_count"] = leaves.Count,
            ["done_count"] = done,
            ["percent_complete"] = leaves.Count > 0 ? (int)Math.Round(100.0 * done / leaves.Count, MidpointRounding.ToEven) : 0,
            // With nothing to add up the total is a whole 0, not 0.0, as the Python API wrote it.
            ["estimate_hours"] = estimated.Count == 0 ? (object)0 : Math.Round(estimate, 2),
            ["logged_hours"] = tasks.Count == 0 ? (object)0 : Math.Round(tasks.Sum(t => t.LoggedHours), 2),
            ["start_date"] = starts.Count > 0 ? starts.Min() : null,
            ["end_date"] = ends.Count > 0 ? ends.Max() : null,
        };
    }

    // --- phases and task lists ----------------------------------------------------------------
    public static Dictionary<string, object?> PhaseOut(Phase phase, User? owner = null, Dictionary<string, object?>? rollup = null)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = phase.Id,
            ["name"] = phase.Name,
            ["owner"] = Common.UserBrief(owner),
            ["start_date"] = phase.StartDate,
            ["end_date"] = phase.EndDate,
            ["position"] = phase.Position,
        };
        if (rollup is not null) output["rollup"] = rollup;
        return output;
    }

    public static Dictionary<string, object?> TaskListOut(TaskList taskList, Dictionary<string, object?>? rollup = null)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = taskList.Id,
            ["name"] = taskList.Name,
            ["phase_id"] = taskList.PhaseId,
            ["position"] = taskList.Position,
        };
        if (rollup is not null) output["rollup"] = rollup;
        return output;
    }

    private static async Task<Guid?> OwnerAsync(PlanwiseDb db, Guid projectId, Guid? userId)
    {
        if (userId is not null && !await Projects.IsMemberAsync(db, projectId, userId.Value))
            throw AppError.Field("owner_id", "Choose someone who is a member of this project.");
        return userId;
    }

    public sealed class PhaseIn
    {
        [System.ComponentModel.DataAnnotations.MaxLength(120)] public required string Name { get; set; }
        public Guid? OwnerId { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
    }

    public sealed class PhasePatch
    {
        [System.ComponentModel.DataAnnotations.MaxLength(120)] public string? Name { get; set; }
        public Guid? OwnerId { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
    }

    public sealed class TaskListIn
    {
        [System.ComponentModel.DataAnnotations.MaxLength(120)] public required string Name { get; set; }
        public Guid? PhaseId { get; set; }
    }

    public sealed class TaskListPatch
    {
        [System.ComponentModel.DataAnnotations.MaxLength(120)] public string? Name { get; set; }
        public Guid? PhaseId { get; set; }
    }

    public static async Task<Dictionary<string, object?>> CreatePhaseAsync(Ctx ctx, PhaseIn data)
    {
        var ownerId = await OwnerAsync(ctx.Db, ctx.P.Id, data.OwnerId);
        var phase = await InsertPhaseAsync(ctx.Db, ctx.P.Id, data.Name, ownerId, data.StartDate, data.EndDate);
        return PhaseOut(phase, ownerId is { } o ? await ctx.Db.Users.FindAsync(o) : null);
    }

    public static async Task<Dictionary<string, object?>> UpdatePhaseAsync(Ctx ctx, Patch<PhasePatch> patch)
    {
        var phase = ctx.Res<Phase>();
        var data = patch.Value;
        if (patch.Has("name") && data.Name is not null) phase.Name = CheckName(data.Name, "phase");
        if (patch.Has("owner_id")) phase.OwnerId = await OwnerAsync(ctx.Db, ctx.P.Id, data.OwnerId);
        if (patch.Has("start_date")) phase.StartDate = data.StartDate;
        if (patch.Has("end_date")) phase.EndDate = data.EndDate;
        CheckDates(phase.StartDate, phase.EndDate);
        phase.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return PhaseOut(phase, phase.OwnerId is { } o ? await ctx.Db.Users.FindAsync(o) : null);
    }

    /// <summary>The phase's task lists stay, outside any phase.</summary>
    public static async Task DeletePhaseAsync(Ctx ctx)
    {
        var phase = ctx.Res<Phase>();
        var now = DateTime.UtcNow;
        await ctx.Db.TaskLists.Where(t => t.PhaseId == phase.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.PhaseId, (Guid?)null).SetProperty(t => t.UpdatedAt, now));
        foreach (var tracked in ctx.Db.ChangeTracker.Entries<TaskList>().Where(e => e.Entity.PhaseId == phase.Id))
            tracked.Entity.PhaseId = null;
        ctx.Db.Phases.Remove(phase);
        await ctx.Db.SaveChangesAsync();
    }

    private static async Task<Guid?> PhaseIdAsync(PlanwiseDb db, Guid projectId, Guid? phaseId)
    {
        if (phaseId is null) return null;
        var phase = await db.Phases.FindAsync(phaseId.Value);
        if (phase is null || phase.ProjectId != projectId)
            throw AppError.Field("phase_id", "Choose a phase from this project.");
        return phase.Id;
    }

    public static async Task<Dictionary<string, object?>> CreateTaskListAsync(Ctx ctx, TaskListIn data)
    {
        var phaseId = await PhaseIdAsync(ctx.Db, ctx.P.Id, data.PhaseId);
        return TaskListOut(await InsertTaskListAsync(ctx.Db, ctx.P.Id, data.Name, phaseId));
    }

    public static async Task<Dictionary<string, object?>> UpdateTaskListAsync(Ctx ctx, Patch<TaskListPatch> patch)
    {
        var taskList = ctx.Res<TaskList>();
        if (patch.Has("name") && patch.Value.Name is not null) taskList.Name = CheckName(patch.Value.Name, "task list");
        if (patch.Has("phase_id")) taskList.PhaseId = await PhaseIdAsync(ctx.Db, ctx.P.Id, patch.Value.PhaseId);
        taskList.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return TaskListOut(taskList);
    }

    /// <summary>The list's tasks stay in the project, outside any list.</summary>
    public static async Task DeleteTaskListAsync(Ctx ctx)
    {
        var taskList = ctx.Res<TaskList>();
        var now = DateTime.UtcNow;
        await ctx.Db.Issues.Where(i => i.TaskListId == taskList.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.TaskListId, (Guid?)null).SetProperty(i => i.UpdatedAt, now));
        foreach (var tracked in ctx.Db.ChangeTracker.Entries<Issue>().Where(e => e.Entity.TaskListId == taskList.Id))
            tracked.Entity.TaskListId = null;
        ctx.Db.TaskLists.Remove(taskList);
        await ctx.Db.SaveChangesAsync();
    }

    // --- outline ----------------------------------------------------------------------------
    public static async partial Task<Dictionary<string, object?>> OutlineAsync(PlanwiseDb db, Project project)
    {
        var phases = await db.Phases.Where(p => p.ProjectId == project.Id).OrderBy(p => p.Position).ThenBy(p => p.Name).ToListAsync();
        var taskLists = await db.TaskLists.Where(t => t.ProjectId == project.Id).OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync();
        var issues = await db.Issues.Where(i => i.ProjectId == project.Id && i.DeletedAt == null)
            .OrderBy(i => i.Rank).Take(OutlineLimit + 1).ToListAsync();
        var truncated = issues.Count > OutlineLimit;
        var page = issues.Take(OutlineLimit).ToList();
        var lookup = await Issues.LoadLookupAsync(db, page);
        var tasks = page.Select(i => Issues.IssueOut(i, lookup)).ToList();
        var facts = page.Select(i => Facts(i, lookup)).ToList();
        var shown = page.Select(i => i.Id).ToHashSet();
        var links = await db.IssueDependencies.Where(d => d.ProjectId == project.Id)
            .Select(d => new { d.PredecessorId, d.SuccessorId }).ToListAsync();
        var dependencies = links.Where(l => shown.Contains(l.PredecessorId) && shown.Contains(l.SuccessorId))
            .Select(l => new { predecessor_id = l.PredecessorId, successor_id = l.SuccessorId }).ToList();
        var owners = await Common.UsersByIdAsync(db, phases.Select(p => p.OwnerId));
        var byList = facts.Where(f => f.TaskListId is not null).ToLookup(f => f.TaskListId!.Value);
        var listsByPhase = taskLists.Where(t => t.PhaseId is not null).ToLookup(t => t.PhaseId!.Value);

        IEnumerable<TaskFacts> PhaseTasks(Guid phaseId) => listsByPhase[phaseId].SelectMany(tl => byList[tl.Id]);

        return new Dictionary<string, object?>
        {
            ["project"] = new Dictionary<string, object?>
            {
                ["key"] = project.Key,
                ["start_date"] = project.StartDate,
                ["end_date"] = project.EndDate,
                ["rollup"] = Rollup(facts),
            },
            ["phases"] = phases.Select(p => PhaseOut(p, p.OwnerId is { } o ? owners.GetValueOrDefault(o) : null, Rollup(PhaseTasks(p.Id)))).ToList(),
            ["task_lists"] = taskLists.Select(t => TaskListOut(t, Rollup(byList[t.Id]))).ToList(),
            ["tasks"] = tasks,
            ["dependencies"] = dependencies,
            ["truncated"] = truncated,
        };
    }

    // --- dependencies -----------------------------------------------------------------------
    /// <summary>True when <paramref name="target"/> is <paramref name="start"/> or comes somewhere before it.</summary>
    private static async Task<bool> ReachesAsync(PlanwiseDb db, Guid projectId, Guid start, Guid target)
    {
        var edges = (await db.IssueDependencies.Where(d => d.ProjectId == projectId)
                .Select(d => new { d.PredecessorId, d.SuccessorId }).ToListAsync())
            .ToLookup(d => d.SuccessorId, d => d.PredecessorId);
        var seen = new HashSet<Guid>();
        var queue = new Stack<Guid>([start]);
        while (queue.Count > 0)
        {
            var current = queue.Pop();
            if (current == target) return true;
            if (!seen.Add(current)) continue;
            foreach (var before in edges[current]) queue.Push(before);
        }
        return false;
    }

    /// <summary>This task waits for another: the other must finish before this one starts.</summary>
    public static async Task<Issue> AddDependencyAsync(Ctx ctx, string predecessorKey)
    {
        var db = ctx.Db;
        var project = ctx.P;
        var issue = ctx.Res<Issue>();
        Issues.RequireLive(issue);
        var parsed = Text.ParseIssueKey(predecessorKey ?? "");
        Issue? predecessor = null;
        if (parsed is { } p && p.Key == project.Key)
            predecessor = await db.Issues.FirstOrDefaultAsync(i => i.ProjectId == project.Id && i.Number == p.Number && i.DeletedAt == null);
        if (predecessor is null)
            throw AppError.Field("predecessor_key", $"Choose a task from this project, like {project.Key}-12.");
        if (predecessor.Id == issue.Id)
            throw AppError.Field("predecessor_key", "A task can't wait for itself.");
        if (await db.IssueDependencies.FindAsync(predecessor.Id, issue.Id) is not null)
            throw AppError.Field("predecessor_key", "That link is already there.");
        if (await ReachesAsync(db, project.Id, predecessor.Id, issue.Id))
            throw AppError.Field("predecessor_key",
                $"{Issues.IssueKey(project, predecessor)} already waits for this task, so this would go in a circle.");
        db.IssueDependencies.Add(new IssueDependency { ProjectId = project.Id, PredecessorId = predecessor.Id, SuccessorId = issue.Id });
        Issues.Event(db, issue, ctx.Actor.UserId, "field_changed", "dependency", null,
            new JsonObject { ["key"] = Issues.IssueKey(project, predecessor), ["title"] = predecessor.Title });
        issue.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return issue;
    }

    public static async Task<Issue> RemoveDependencyAsync(Ctx ctx, Guid predecessorId)
    {
        var db = ctx.Db;
        var project = ctx.P;
        var issue = ctx.Res<Issue>();
        var link = await db.IssueDependencies.FindAsync(predecessorId, issue.Id);
        if (link is null || link.ProjectId != project.Id)
            throw new AppError("not_found", "That link is no longer there.");
        var predecessor = await db.Issues.FindAsync(predecessorId);
        db.IssueDependencies.Remove(link);
        Issues.Event(db, issue, ctx.Actor.UserId, "field_changed", "dependency",
            predecessor is null ? null : new JsonObject { ["key"] = Issues.IssueKey(project, predecessor), ["title"] = predecessor.Title },
            null);
        issue.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return issue;
    }

    // --- documents --------------------------------------------------------------------------
    /// <summary>Every file attached to a task or comment in the project, newest first.</summary>
    public static async Task<List<Dictionary<string, object?>>> DocumentsAsync(PlanwiseDb db, Project project)
    {
        var rows = await (
            from a in db.Attachments
            join i in db.Issues on a.IssueId equals i.Id
            where a.ProjectId == project.Id && a.State == "attached" && i.DeletedAt == null
            orderby a.CreatedAt descending
            select new { Attachment = a, Issue = i }).Take(500).ToListAsync();
        var users = await Common.UsersByIdAsync(db, rows.Select(r => r.Attachment.UploadedBy));
        return rows.Select(r =>
        {
            var output = Attachments.AttachmentOut(r.Attachment, users.GetValueOrDefault(r.Attachment.UploadedBy));
            output["issue"] = new { key = Issues.IssueKey(project, r.Issue), title = r.Issue.Title };
            return output;
        }).ToList();
    }
}
