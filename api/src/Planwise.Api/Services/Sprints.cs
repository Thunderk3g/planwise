using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Sprints (architecture.md 8, M23, A8): planned -> active -> completed. A planned sprint can
/// be deleted; a completed one is final; at most one is active per project. Completing carries
/// every unfinished item (status category not Done at that moment) to a chosen planned sprint
/// or back to the backlog, each with a history entry. Nothing happens automatically when the
/// end date passes. Port of app/services/sprints.py.
/// </summary>
public static class Sprints
{
    public sealed class SprintIn
    {
        [MaxLength(200)] public required string Name { get; set; }
        [MaxLength(2000), System.Diagnostics.CodeAnalysis.DisallowNull] public string? Goal { get; set; } = "";
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
    }

    public sealed class SprintPatch
    {
        [MaxLength(200)] public string? Name { get; set; }
        [MaxLength(2000)] public string? Goal { get; set; }
        public DateOnly? StartDate { get; set; }
        public DateOnly? EndDate { get; set; }
    }

    public sealed class CompleteIn
    {
        public Guid? CarryTo { get; set; }
    }

    public static Dictionary<string, object?> SprintOut(Sprint sprint, int total = 0, int done = 0, int points = 0) => new()
    {
        ["id"] = sprint.Id,
        ["name"] = sprint.Name,
        ["goal"] = sprint.Goal,
        ["state"] = sprint.State,
        ["start_date"] = sprint.StartDate,
        ["end_date"] = sprint.EndDate,
        ["started_at"] = sprint.StartedAt,
        ["completed_at"] = sprint.CompletedAt,
        ["issue_count"] = total,
        ["done_count"] = done,
        ["points"] = points,
    };

    public static async Task<List<Dictionary<string, object?>>> ListSprintsAsync(PlanwiseDb db, Guid projectId)
    {
        var counts = await (
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where i.ProjectId == projectId && i.DeletedAt == null && i.SprintId != null
            group new { i.StoryPoints, s.Category } by i.SprintId into g
            select new
            {
                SprintId = g.Key!.Value,
                Total = g.Count(),
                Done = g.Count(x => x.Category == "done"),
                Points = g.Sum(x => (int?)x.StoryPoints) ?? 0,
            }).ToDictionaryAsync(r => r.SprintId);
        var sprints = await db.Sprints.Where(s => s.ProjectId == projectId)
            .OrderBy(s => s.State == "active" ? 0 : s.State == "planned" ? 1 : s.State == "completed" ? 2 : 3)
            .ThenBy(s => s.StartDate == null).ThenBy(s => s.StartDate)
            .ThenByDescending(s => s.CompletedAt)
            .ThenBy(s => s.CreatedAt)
            .ToListAsync();
        return sprints.Select(s => counts.TryGetValue(s.Id, out var row)
            ? SprintOut(s, row.Total, row.Done, row.Points)
            : SprintOut(s)).ToList();
    }

    private static void CheckDates(DateOnly? start, DateOnly? end)
    {
        if (start is not null && end is not null && end < start)
            throw AppError.Field("end_date", "The end date must be on or after the start date.");
    }

    private static void RequireEnabled(Ctx ctx)
    {
        if (!ctx.P.SprintsEnabled)
            throw new AppError("conflict", "Sprints are turned off for this project. Turn them on in Settings.");
    }

    private static string Cap(string value, int max)
    {
        var runes = value.EnumerateRunes().ToList();
        return runes.Count <= max ? value : string.Concat(runes.Take(max).Select(r => r.ToString()));
    }

    public static async Task<Dictionary<string, object?>> CreateSprintAsync(Ctx ctx, SprintIn data)
    {
        RequireEnabled(ctx);
        var name = Text.CleanLine(data.Name ?? "");
        if (name.Length == 0) throw AppError.Field("name", "Give the sprint a name.");
        CheckDates(data.StartDate, data.EndDate);
        var sprint = new Sprint
        {
            ProjectId = ctx.P.Id,
            Name = Cap(name, 80),
            Goal = Cap(Text.Clean(data.Goal ?? ""), 2000),
            StartDate = data.StartDate,
            EndDate = data.EndDate,
        };
        ctx.Db.Sprints.Add(sprint);
        await ctx.Db.SaveChangesAsync();
        return SprintOut(sprint);
    }

    public static async Task<Dictionary<string, object?>> UpdateSprintAsync(Ctx ctx, Patch<SprintPatch> patch)
    {
        var sprint = ctx.Res<Sprint>();
        var data = patch.Value;
        if (sprint.State == "completed") throw new AppError("conflict", "A completed sprint can't be changed.");
        if (patch.Has("name") && data.Name is not null)
        {
            var name = Text.CleanLine(data.Name);
            if (name.Length == 0) throw AppError.Field("name", "Give the sprint a name.");
            sprint.Name = Cap(name, 80);
        }
        if (patch.Has("goal")) sprint.Goal = Cap(Text.Clean(data.Goal ?? ""), 2000);
        if (patch.Has("start_date")) sprint.StartDate = data.StartDate;
        if (patch.Has("end_date")) sprint.EndDate = data.EndDate;
        CheckDates(sprint.StartDate, sprint.EndDate);
        await ctx.Db.SaveChangesAsync();
        return SprintOut(sprint);
    }

    /// <summary>
    /// The sprint as it is now, read under the project lock. The copy the permission check
    /// loaded may be out of date by the time the lock is granted (someone else started,
    /// completed or deleted the sprint while this request waited).
    /// </summary>
    private static async Task<Sprint> LockedSprintAsync(Ctx ctx)
    {
        await Workflow.LockProjectAsync(ctx.Db, ctx.P.Id);
        var sprint = ctx.Res<Sprint>();
        var entry = ctx.Db.Entry(sprint);
        if (entry.State == EntityState.Detached)
            return await ctx.Db.Sprints.FirstOrDefaultAsync(s => s.Id == sprint.Id) ?? throw new AppError("not_found");
        await entry.ReloadAsync();
        // A row that is gone leaves the entity detached.
        if (entry.State == EntityState.Detached) throw new AppError("not_found");
        return sprint;
    }

    public static async Task<Dictionary<string, object?>> StartSprintAsync(Ctx ctx)
    {
        RequireEnabled(ctx);
        var sprint = await LockedSprintAsync(ctx);
        if (sprint.State != "planned") throw new AppError("conflict", "Only a planned sprint can be started.");
        var projectId = ctx.P.Id;
        var active = await ctx.Db.Sprints.FirstOrDefaultAsync(s => s.ProjectId == projectId && s.State == "active");
        if (active is not null)
            throw new AppError("conflict", $"Complete “{active.Name}” before starting another sprint.");
        sprint.State = "active";
        sprint.StartedAt = DateTime.UtcNow;
        sprint.StartDate ??= ctx.Settings.Today();
        await ctx.Db.SaveChangesAsync();
        return SprintOut(sprint);
    }

    public static async Task<Dictionary<string, object?>> CompleteSprintAsync(Ctx ctx, Guid? carryTo)
    {
        var db = ctx.Db;
        var sprint = await LockedSprintAsync(ctx);
        if (sprint.State != "active") throw new AppError("conflict", "Only the active sprint can be completed.");
        Sprint? target = null;
        if (carryTo is not null)
        {
            target = await db.Sprints.FindAsync(carryTo.Value);
            if (target is null || target.ProjectId != ctx.P.Id || target.State != "planned")
                throw AppError.Field("carry_to", "Choose a planned sprint from this project, or the backlog.");
        }
        var unfinished = await (
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where i.SprintId == sprint.Id && i.DeletedAt == null && s.Category != "done"
            select i).ToListAsync();
        foreach (var issue in unfinished)
        {
            issue.SprintId = target?.Id;
            Issues.Event(db, issue, ctx.Actor.UserId, "sprint_carried_over", "sprint",
                new JsonObject { ["id"] = sprint.Id.ToString(), ["name"] = sprint.Name },
                target is null
                    ? new JsonObject { ["id"] = null, ["name"] = "the backlog" }
                    : new JsonObject { ["id"] = target.Id.ToString(), ["name"] = target.Name });
        }
        sprint.State = "completed";
        sprint.CompletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        var output = SprintOut(sprint);
        output["carried_over"] = unfinished.Count;
        return output;
    }

    public static async Task DeleteSprintAsync(Ctx ctx)
    {
        var sprint = await LockedSprintAsync(ctx);
        if (sprint.State != "planned") throw new AppError("conflict", "Only a planned sprint can be deleted.");
        var now = DateTime.UtcNow;
        await ctx.Db.Issues.Where(i => i.SprintId == sprint.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.SprintId, (Guid?)null).SetProperty(i => i.UpdatedAt, now));
        ctx.Db.Sprints.Remove(sprint);
        await ctx.Db.SaveChangesAsync();
    }
}
