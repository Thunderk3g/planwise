using System.Text.Json.Nodes;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Issues: create, read, edit by field with conflict detection, hide/restore, history and
/// filtered lists (architecture.md 5, 8). Port of app/services/issues.py.
/// SIGNATURES ARE FIXED: other services call these. Bodies are being ported.
/// </summary>
public static partial class Issues
{
    public const int MaxTitle = 255;
    public const int MaxText = 100_000;

    public static string IssueKey(Project project, Issue issue) => $"{project.Key}-{issue.Number}";

    /// <summary>Adds an issue_events row (history). Does not save.</summary>
    public static void Event(PlanwiseDb db, Issue issue, Guid? actorId, string kind, string? field = null, JsonNode? old = null, JsonNode? @new = null) =>
        db.IssueEvents.Add(new IssueEvent
        {
            ProjectId = issue.ProjectId,
            IssueId = issue.Id,
            ActorId = actorId,
            Kind = kind,
            Field = field,
            OldValue = old,
            NewValue = @new,
        });

    public static void RequireLive(Issue issue)
    {
        if (issue.DeletedAt is not null)
            throw new AppError("conflict", "This item was deleted. A project admin can restore it first.");
    }

    /// <summary>
    /// Validates and inserts one issue with its labels and "created" history entry, then saves.
    /// The caller holds the project lock (Workflow.LockProjectAsync), which serialises numbering.
    /// </summary>
    public static partial Task<Issue> InsertIssueAsync(PlanwiseDb db, Project project, Guid actorId, IssueInput data);

    /// <summary>The list shape of many issues (loads lookups in a few queries).</summary>
    public static partial Task<List<Dictionary<string, object?>>> IssuesOutAsync(PlanwiseDb db, IReadOnlyList<Issue> issues);

    /// <summary>The detail shape of one issue (GET /issues/{key}).</summary>
    public static partial Task<Dictionary<string, object?>> IssueDetailAsync(PlanwiseDb db, Issue issue, Actor? actor = null);

    /// <summary>Visible, not deleted issues matching the filters (no ordering).</summary>
    public static partial IQueryable<Issue> Filtered(PlanwiseDb db, Actor actor, IssueFilters filters);

    /// <summary>A page of issues: { items, next_cursor }.</summary>
    public static partial Task<Dictionary<string, object?>> ListIssuesAsync(PlanwiseDb db, Actor actor, IssueFilters filters, string sort = "updated", string? cursor = null, int limit = 50);
}
