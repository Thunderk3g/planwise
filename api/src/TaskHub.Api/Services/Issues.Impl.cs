using TaskHub.Authz;
using TaskHub.Data;

namespace TaskHub.Services;

// Temporary bodies: replaced by the full port.
public static partial class Issues
{
    public static partial Task<Issue> InsertIssueAsync(TaskHubDb db, Project project, Guid actorId, IssueInput data) => throw new NotImplementedException();
    public static partial Task<List<Dictionary<string, object?>>> IssuesOutAsync(TaskHubDb db, IReadOnlyList<Issue> issues) => throw new NotImplementedException();
    public static partial Task<Dictionary<string, object?>> IssueDetailAsync(TaskHubDb db, Issue issue, Actor? actor) => throw new NotImplementedException();
    public static partial IQueryable<Issue> Filtered(TaskHubDb db, Actor actor, IssueFilters filters) => throw new NotImplementedException();
    public static partial Task<Dictionary<string, object?>> ListIssuesAsync(TaskHubDb db, Actor actor, IssueFilters filters, string sort, string? cursor, int limit) => throw new NotImplementedException();
}
