using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Per-project statuses and labels (architecture.md A9). Every project keeps at least one
/// status in To Do and one in Done. A status can only be deleted once its items have moved
/// (the caller may name a status to move them to).
/// </summary>
public static class Workflow
{
    public static readonly string[] LabelColors = ["gray", "red", "orange", "yellow", "green", "teal", "blue", "purple", "pink"];
    public static readonly Dictionary<string, string> CategoryNames = new()
    {
        ["todo"] = "To Do", ["in_progress"] = "In Progress", ["done"] = "Done",
    };

    /// <summary>
    /// Serialises issue numbers, ranks, status changes and sprint changes (M23). Takes a row
    /// lock until the request's transaction ends, then re-reads the project under the lock.
    /// </summary>
    public static async Task<Project> LockProjectAsync(PlanwiseDb db, Guid projectId)
    {
        await db.EnsureTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM projects WHERE id = {projectId} FOR UPDATE");
        var tracked = db.ChangeTracker.Entries<Project>().FirstOrDefault(e => e.Entity.Id == projectId);
        if (tracked is not null)
        {
            // Keep changes made in this request; refresh only what others may have changed.
            if (tracked.State == EntityState.Unchanged) await tracked.ReloadAsync();
            return tracked.Entity;
        }
        return await db.Projects.SingleAsync(p => p.Id == projectId);
    }

    public static Dictionary<string, object?> StatusOut(Status status, int? count = null)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = status.Id,
            ["name"] = status.Name,
            ["category"] = status.Category,
            ["position"] = status.Position,
        };
        if (count is not null) output["issue_count"] = count;
        return output;
    }

    public static async Task<List<Dictionary<string, object?>>> ListStatusesAsync(PlanwiseDb db, Guid projectId, bool counts = false)
    {
        var statuses = await db.Statuses.Where(s => s.ProjectId == projectId).OrderBy(s => s.Position).ToListAsync();
        if (!counts) return statuses.Select(s => StatusOut(s)).ToList();
        var numbers = await db.Issues.Where(i => i.ProjectId == projectId && i.DeletedAt == null)
            .GroupBy(i => i.StatusId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        return statuses.Select(s => StatusOut(s, numbers.GetValueOrDefault(s.Id))).ToList();
    }

    private static async Task CheckUniqueStatusAsync(PlanwiseDb db, Guid projectId, string name, Guid? skip)
    {
        var lowered = name.ToLower();
        var exists = await db.Statuses.AnyAsync(s => s.ProjectId == projectId && s.Name.ToLower() == lowered && (skip == null || s.Id != skip));
        if (exists) throw new AppError("conflict", $"There is already one called “{name}”.");
    }

    private static async Task CheckUniqueLabelAsync(PlanwiseDb db, Guid projectId, string name, Guid? skip)
    {
        var lowered = name.ToLower();
        var exists = await db.Labels.AnyAsync(s => s.ProjectId == projectId && s.Name.ToLower() == lowered && (skip == null || s.Id != skip));
        if (exists) throw new AppError("conflict", $"There is already one called “{name}”.");
    }

    private static async Task<Dictionary<string, int>> CategoryCountsAsync(PlanwiseDb db, Guid projectId) =>
        await db.Statuses.Where(s => s.ProjectId == projectId).GroupBy(s => s.Category)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);

    public static async Task<Dictionary<string, object?>> CreateStatusAsync(Ctx ctx, string name, string category)
    {
        var project = ctx.P;
        await LockProjectAsync(ctx.Db, project.Id);
        name = Projects.CheckName(name, maxLength: 40);
        await CheckUniqueStatusAsync(ctx.Db, project.Id, name, null);
        var position = await ctx.Db.Statuses.Where(s => s.ProjectId == project.Id).MaxAsync(s => (int?)s.Position) ?? -1;
        var status = new Status { ProjectId = project.Id, Name = name, Category = category, Position = position + 1 };
        ctx.Db.Statuses.Add(status);
        await ctx.Db.SaveChangesAsync();
        return StatusOut(status, 0);
    }

    public static async Task<Dictionary<string, object?>> UpdateStatusAsync(Ctx ctx, string? name, bool hasName, string? newCategory)
    {
        var status = ctx.Res<Status>();
        var project = ctx.P;
        await LockProjectAsync(ctx.Db, project.Id);
        if (hasName && name is not null)
        {
            name = Projects.CheckName(name, maxLength: 40);
            await CheckUniqueStatusAsync(ctx.Db, project.Id, name, status.Id);
            status.Name = name;
        }
        if (!string.IsNullOrEmpty(newCategory) && newCategory != status.Category)
        {
            var counts = await CategoryCountsAsync(ctx.Db, project.Id);
            if (status.Category is "todo" or "done" && counts.GetValueOrDefault(status.Category) <= 1)
                throw new AppError("conflict", $"Every project needs a {CategoryNames[status.Category]} status.");
            var now = DateTime.UtcNow;
            if (newCategory == "done")
            {
                await ctx.Db.Issues.Where(i => i.StatusId == status.Id && i.ResolvedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.ResolvedAt, now).SetProperty(i => i.UpdatedAt, now));
            }
            else if (status.Category == "done")
            {
                await ctx.Db.Issues.Where(i => i.StatusId == status.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.ResolvedAt, (DateTime?)null).SetProperty(i => i.UpdatedAt, now));
            }
            status.Category = newCategory;
        }
        await ctx.Db.SaveChangesAsync();
        return StatusOut(status);
    }

    public static async Task<List<Dictionary<string, object?>>> ReorderStatusesAsync(Ctx ctx, IList<Guid> statusIds)
    {
        var project = ctx.P;
        await LockProjectAsync(ctx.Db, project.Id);
        var statuses = await ctx.Db.Statuses.Where(s => s.ProjectId == project.Id).ToDictionaryAsync(s => s.Id);
        if (!statusIds.ToHashSet().SetEquals(statuses.Keys) || statusIds.Count != statuses.Count)
            throw AppError.Field("status_ids", "List every status of this project exactly once.");
        for (var position = 0; position < statusIds.Count; position++)
            statuses[statusIds[position]].Position = position;
        await ctx.Db.SaveChangesAsync();
        return await ListStatusesAsync(ctx.Db, project.Id, counts: true);
    }

    public static async Task DeleteStatusAsync(Ctx ctx, Guid? moveTo)
    {
        var status = ctx.Res<Status>();
        var project = ctx.P;
        await LockProjectAsync(ctx.Db, project.Id);
        var counts = await CategoryCountsAsync(ctx.Db, project.Id);
        if (status.Category is "todo" or "done" && counts.GetValueOrDefault(status.Category) <= 1)
            throw new AppError("conflict", $"Every project needs at least one {CategoryNames[status.Category]} status.");
        var inUse = await ctx.Db.Issues.Where(i => i.StatusId == status.Id).ToListAsync();
        if (inUse.Count > 0)
        {
            if (moveTo is null)
                throw new AppError("conflict", $"{inUse.Count} items use this status. Choose where to move them first.",
                    new Dictionary<string, object?> { ["issue_count"] = inUse.Count });
            var target = await ctx.Db.Statuses.FindAsync(moveTo.Value);
            if (target is null || target.ProjectId != project.Id || target.Id == status.Id)
                throw AppError.Field("move_to", "Choose another status from this project.");
            var now = DateTime.UtcNow;
            foreach (var issue in inUse)
            {
                issue.StatusId = target.Id;
                issue.ResolvedAt = target.Category == "done" ? issue.ResolvedAt ?? now : null;
                ctx.Db.IssueEvents.Add(new IssueEvent
                {
                    ProjectId = project.Id,
                    IssueId = issue.Id,
                    ActorId = ctx.Actor.UserId,
                    Kind = "field_changed",
                    Field = "status",
                    OldValue = new JsonObject { ["id"] = status.Id.ToString(), ["name"] = status.Name },
                    NewValue = new JsonObject { ["id"] = target.Id.ToString(), ["name"] = target.Name },
                });
            }
            await ctx.Db.SaveChangesAsync();
        }
        ctx.Db.Statuses.Remove(status);
        await ctx.Db.SaveChangesAsync();
        var remaining = await ctx.Db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).ToListAsync();
        for (var position = 0; position < remaining.Count; position++) remaining[position].Position = position;
        await ctx.Db.SaveChangesAsync();
    }

    // --- labels -----------------------------------------------------------------------------
    public static Dictionary<string, object?> LabelOut(Label label, int? count = null)
    {
        var output = new Dictionary<string, object?> { ["id"] = label.Id, ["name"] = label.Name, ["color"] = label.Color };
        if (count is not null) output["issue_count"] = count;
        return output;
    }

    public static async Task<List<Dictionary<string, object?>>> ListLabelsAsync(PlanwiseDb db, Guid projectId)
    {
        var counts = await (from il in db.IssueLabels
                            join i in db.Issues on il.IssueId equals i.Id
                            where il.ProjectId == projectId && i.DeletedAt == null
                            group il by il.LabelId into g
                            select new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count);
        var labels = await db.Labels.Where(l => l.ProjectId == projectId).OrderBy(l => l.Name.ToLower()).ToListAsync();
        return labels.Select(l => LabelOut(l, counts.GetValueOrDefault(l.Id))).ToList();
    }

    private static string Color(string? value)
    {
        var color = string.IsNullOrEmpty(value) ? "gray" : value;
        if (!LabelColors.Contains(color)) throw AppError.Field("color", "Choose one of the listed colours.");
        return color;
    }

    public static async Task<Dictionary<string, object?>> CreateLabelAsync(Ctx ctx, string name, string? color)
    {
        var project = ctx.P;
        name = Projects.CheckName(name, maxLength: 40);
        await CheckUniqueLabelAsync(ctx.Db, project.Id, name, null);
        var label = new Label { ProjectId = project.Id, Name = name, Color = Color(color) };
        ctx.Db.Labels.Add(label);
        await ctx.Db.SaveChangesAsync();
        return LabelOut(label, 0);
    }

    public static async Task<Dictionary<string, object?>> UpdateLabelAsync(Ctx ctx, string? name, string? color)
    {
        var label = ctx.Res<Label>();
        if (name is not null)
        {
            name = Projects.CheckName(name, maxLength: 40);
            await CheckUniqueLabelAsync(ctx.Db, ctx.P.Id, name, label.Id);
            label.Name = name;
        }
        if (color is not null) label.Color = Color(color);
        await ctx.Db.SaveChangesAsync();
        return LabelOut(label);
    }

    public static async Task DeleteLabelAsync(Ctx ctx)
    {
        ctx.Db.Labels.Remove(ctx.Res<Label>());
        await ctx.Db.SaveChangesAsync();
    }
}
