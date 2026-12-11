using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>The Kanban board and card moves (architecture.md 8, B1, M22). Port of app/services/board.py.</summary>
public static class Board
{
    public const int ColumnLimit = 200;
    public const int MaxRankLength = 48;

    public static async Task<Sprint?> ActiveSprintAsync(PlanwiseDb db, Project project)
    {
        if (!project.SprintsEnabled) return null;
        return await db.Sprints.FirstOrDefaultAsync(s => s.ProjectId == project.Id && s.State == "active");
    }

    /// <summary>
    /// Issues on the board: not hidden, in the active sprint (if any), and Done ones only for the
    /// project's done window.
    /// </summary>
    private static IQueryable<Issue> Visible(PlanwiseDb db, Project project, List<Status> statuses, Sprint? sprint)
    {
        var cutoff = DateTime.UtcNow.AddDays(-project.DoneWindowDays);
        var doneIds = statuses.Where(s => s.Category == "done").Select(s => s.Id).ToList();
        var projectId = project.Id;
        var query = db.Issues.Where(i => i.ProjectId == projectId && i.DeletedAt == null);
        if (sprint is not null)
        {
            var sprintId = sprint.Id;
            query = query.Where(i => i.SprintId == sprintId);
        }
        if (doneIds.Count > 0)
            query = query.Where(i => !doneIds.Contains(i.StatusId) || i.ResolvedAt == null || i.ResolvedAt >= cutoff);
        return query;
    }

    /// <summary>Returns (etag, body); body is null when the client's copy is current.</summary>
    public static async Task<(string ETag, Dictionary<string, object?>? Body)> BoardAsync(Ctx ctx, int columnLimit, bool showAll, string? ifNoneMatch)
    {
        var project = ctx.P;
        var db = ctx.Db;
        var statuses = await db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).ToListAsync();
        var sprint = showAll ? null : await ActiveSprintAsync(db, project);
        var visible = Visible(db, project, statuses, sprint);
        var count = await visible.CountAsync();
        var newest = await visible.MaxAsync(i => (DateTime?)i.UpdatedAt);
        var signature = string.Join("|", new[]
        {
            count.ToString(),
            newest is null ? "-" : newest.Value.ToString("O"),
            columnLimit.ToString(),
            sprint?.Id.ToString() ?? "-",
            project.DoneWindowDays.ToString(),
        }.Concat(statuses.Select(s => $"{s.Id}:{s.Name}:{s.Category}:{s.Position}")));
        var etag = "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature)))[..32] + "\"";
        if (!string.IsNullOrEmpty(ifNoneMatch) && ifNoneMatch.Trim() == etag) return (etag, null);

        var totals = await visible.GroupBy(i => i.StatusId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(r => r.Key, r => r.Count);
        var columns = new List<Dictionary<string, object?>>();
        var cards = new List<Issue>();
        foreach (var status in statuses)
        {
            var statusId = status.Id;
            var rows = await visible.Where(i => i.StatusId == statusId).OrderBy(i => i.Rank).Take(columnLimit).ToListAsync();
            cards.AddRange(rows);
            var column = Workflow.StatusOut(status);
            column["issue_ids"] = rows.Select(r => r.Id).ToList();
            column["total"] = totals.GetValueOrDefault(status.Id, 0);
            columns.Add(column);
        }
        return (etag, new Dictionary<string, object?>
        {
            ["columns"] = columns,
            ["issues"] = await Issues.IssuesOutAsync(db, cards),
            ["sprint"] = sprint is null ? null : new { id = sprint.Id, name = sprint.Name, end_date = sprint.EndDate },
            ["done_window_days"] = project.DoneWindowDays,
        });
    }

    private static async Task<Issue> NeighbourAsync(PlanwiseDb db, Guid projectId, Guid issueId, Issue moving, string field)
    {
        var other = await db.Issues.FindAsync(issueId);
        if (other is null || other.ProjectId != projectId || other.Id == moving.Id)
            throw AppError.Field(field, "Choose a card from this project.");
        return other;
    }

    private static Task<string?> NextAfterAsync(PlanwiseDb db, Guid projectId, string? rank, Guid exclude)
    {
        var query = db.Issues.Where(i => i.ProjectId == projectId && i.Id != exclude);
        if (rank is not null) query = query.Where(i => string.Compare(i.Rank, rank) > 0);
        return query.MinAsync(i => (string?)i.Rank);
    }

    private static Task<string?> PreviousBeforeAsync(PlanwiseDb db, Guid projectId, string rank, Guid exclude) =>
        db.Issues.Where(i => i.ProjectId == projectId && i.Id != exclude && string.Compare(i.Rank, rank) < 0)
            .MaxAsync(i => (string?)i.Rank);

    /// <summary>Give every issue a short key again, keeping the order (architecture.md 8).</summary>
    public static async Task RebalanceAsync(PlanwiseDb db, Guid projectId)
    {
        await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS uq_issues_project_id_rank DEFERRED");
        var issues = await db.Issues.Where(i => i.ProjectId == projectId).OrderBy(i => i.Rank).ToListAsync();
        var keys = Rank.KeysAfter(null, issues.Count);
        for (var n = 0; n < issues.Count; n++) issues[n].Rank = keys[n];
        await db.SaveChangesAsync();
    }

    private static async Task<string> RankForAsync(PlanwiseDb db, Guid projectId, Issue issue, Guid statusId, Guid? afterId, Guid? beforeId)
    {
        string? low, high;
        if (afterId is { } after)
        {
            low = (await NeighbourAsync(db, projectId, after, issue, "after_id")).Rank;
            high = await NextAfterAsync(db, projectId, low, issue.Id);
            if (beforeId is { } before)
            {
                var beforeRank = (await NeighbourAsync(db, projectId, before, issue, "before_id")).Rank;
                if (high is null || string.CompareOrdinal(beforeRank, high) < 0) high = beforeRank;
            }
        }
        else if (beforeId is { } before)
        {
            high = (await NeighbourAsync(db, projectId, before, issue, "before_id")).Rank;
            low = await PreviousBeforeAsync(db, projectId, high, issue.Id);
        }
        else
        {
            // Bottom of the column (or of the project when the column is empty).
            low = await db.Issues.Where(i => i.ProjectId == projectId && i.StatusId == statusId && i.Id != issue.Id).MaxAsync(i => (string?)i.Rank);
            if (string.IsNullOrEmpty(low))
                low = await db.Issues.Where(i => i.ProjectId == projectId && i.Id != issue.Id).MaxAsync(i => (string?)i.Rank);
            high = await NextAfterAsync(db, projectId, low, issue.Id);
        }
        if (low is not null && high is not null && string.CompareOrdinal(low, high) >= 0)
            throw new AppError("conflict", "The board changed while you were moving the card. It has been refreshed.");
        return Rank.KeyBetween(low, high);
    }

    public static async Task<Issue> MoveAsync(Ctx ctx, Guid statusId, Guid? afterId, Guid? beforeId)
    {
        var project = ctx.P;
        var db = ctx.Db;
        await Workflow.LockProjectAsync(db, project.Id);
        var issue = await Issues.LockIssueAsync(db, ctx.Res<Issue>());
        Issues.RequireLive(issue);
        var newStatus = await db.Statuses.FindAsync(statusId);
        if (newStatus is null || newStatus.ProjectId != project.Id)
            throw AppError.Field("status_id", "Choose a status from this project.");
        var rank = await RankForAsync(db, project.Id, issue, newStatus.Id, afterId, beforeId);
        if (rank.Length > MaxRankLength)
        {
            await RebalanceAsync(db, project.Id);
            rank = await RankForAsync(db, project.Id, issue, newStatus.Id, afterId, beforeId);
        }
        issue.Rank = rank;
        if (newStatus.Id != issue.StatusId)
            await Issues.ApplyStatusAsync(db, ctx.Settings, project, issue, newStatus, ctx.Actor.UserId, ctx.Actor.DisplayName);
        issue.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return issue;
    }
}
