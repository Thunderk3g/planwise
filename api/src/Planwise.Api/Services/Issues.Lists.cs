using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

public static partial class Issues
{
    public static readonly string[] Sorts = ["updated", "created", "key", "priority", "due", "title", "status", "rank"];

    /// <summary>Issues the actor may see, with the filters applied. Every list starts here.</summary>
    public static partial IQueryable<Issue> Filtered(PlanwiseDb db, Actor actor, IssueFilters filters)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        var query = db.Issues.Where(i => visible.Contains(i.ProjectId) && i.DeletedAt == null);
        if (filters.ProjectId is { } projectId) query = query.Where(i => i.ProjectId == projectId);
        if (filters.StatusIds.Count > 0) query = query.Where(i => filters.StatusIds.Contains(i.StatusId));
        if (filters.Categories.Count > 0)
            query = query.Where(i => db.Statuses.Any(s => s.Id == i.StatusId && s.ProjectId == i.ProjectId && filters.Categories.Contains(s.Category)));
        if (filters.NotDone)
            query = query.Where(i => db.Statuses.Any(s => s.Id == i.StatusId && s.ProjectId == i.ProjectId && s.Category != "done"));
        if (filters.Assignee == "me") query = query.Where(i => i.AssigneeId == actor.UserId);
        else if (filters.Assignee == "none") query = query.Where(i => i.AssigneeId == null);
        else if (!string.IsNullOrEmpty(filters.Assignee))
        {
            var assignee = Text.ParseGuid(filters.Assignee) ?? throw AppError.Field("assignee", "Choose a person.");
            query = query.Where(i => i.AssigneeId == assignee);
        }
        if (filters.ReporterMe) query = query.Where(i => i.ReporterId == actor.UserId);
        if (filters.LabelIds.Count > 0)
            query = query.Where(i => db.IssueLabels.Any(il => il.IssueId == i.Id && filters.LabelIds.Contains(il.LabelId)));
        if (filters.Types.Count > 0) query = query.Where(i => filters.Types.Contains(i.Type));
        if (filters.Priorities.Count > 0)
        {
            var priorities = filters.Priorities.Select(p => (short)p).ToList();
            query = query.Where(i => priorities.Contains(i.Priority));
        }
        if (filters.DueFrom is { } dueFrom) query = query.Where(i => i.DueDate >= dueFrom);
        if (filters.DueTo is { } dueTo) query = query.Where(i => i.DueDate <= dueTo);
        if (filters.ParentId is { } parentId) query = query.Where(i => i.ParentId == parentId);
        if (filters.TaskListId is { } taskListId) query = query.Where(i => i.TaskListId == taskListId);
        if (filters.PhaseId is { } phaseId)
            query = query.Where(i => db.TaskLists.Any(t => t.Id == i.TaskListId && t.PhaseId == phaseId));
        if (filters.Sprint == "none") query = query.Where(i => i.SprintId == null);
        else if (filters.Sprint == "active") query = query.Where(i => db.Sprints.Any(s => s.Id == i.SprintId && s.State == "active"));
        else if (!string.IsNullOrEmpty(filters.Sprint))
        {
            var sprintId = Text.ParseGuid(filters.Sprint) ?? throw AppError.Field("sprint", "Choose a sprint.");
            query = query.Where(i => i.SprintId == sprintId);
        }
        return query;
    }

    private sealed class Keyed<TKey>
    {
        public required Issue Issue { get; init; }
        public required TKey Key { get; init; }
    }

    private static Expression<Func<T, TResult>> Compose<T, TKey, TResult>(
        Expression<Func<T, TKey>> key, Expression<Func<T, TKey, TResult>> template)
    {
        var body = ReplacingExpressionVisitor.Replace(template.Parameters[1], key.Body,
            ReplacingExpressionVisitor.Replace(template.Parameters[0], key.Parameters[0], template.Body));
        return Expression.Lambda<Func<T, TResult>>(body, key.Parameters[0]);
    }

    private static async Task<Dictionary<string, object?>> PageAsync<TKey>(
        PlanwiseDb db, IQueryable<Issue> query, string sort, Expression<Func<Issue, TKey>> key, bool ascending,
        string? cursor, int limit)
    {
        if (!string.IsNullOrEmpty(cursor))
        {
            var (value, lastId) = DecodeCursor<TKey>(cursor, sort);
            Expression<Func<Issue, TKey, bool>> after = ascending
                ? (i, k) => EF.Functions.GreaterThan(ValueTuple.Create(k, i.Id), ValueTuple.Create(value, lastId))
                : (i, k) => EF.Functions.LessThan(ValueTuple.Create(k, i.Id), ValueTuple.Create(value, lastId));
            query = query.Where(Compose(key, after));
        }
        var ordered = ascending
            ? query.OrderBy(key).ThenBy(i => i.Id)
            : query.OrderByDescending(key).ThenByDescending(i => i.Id);
        var rows = await ordered.Select(Compose<Issue, TKey, Keyed<TKey>>(key, (i, k) => new Keyed<TKey> { Issue = i, Key = k }))
            .Take(limit + 1).ToListAsync();
        var page = rows.Take(limit).ToList();
        string? next = null;
        if (rows.Count > limit) next = EncodeCursor(sort, page[^1].Key, page[^1].Issue.Id);
        return new Dictionary<string, object?>
        {
            ["items"] = await IssuesOutAsync(db, page.Select(r => r.Issue).ToList()),
            ["next_cursor"] = next,
        };
    }

    public static string EncodeCursor<TKey>(string sort, TKey value, Guid issueId)
    {
        var payload = JsonSerializer.Serialize(new object?[] { sort, value, issueId.ToString() });
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// The cursor comes back from the browser, so its value is checked like any other input: a
    /// cursor this list did not make (wrong sort, wrong type, a number or text the database
    /// cannot take) is a 422 on <c>cursor</c>, never an error from the database.
    /// </summary>
    public static (TKey Value, Guid Id) DecodeCursor<TKey>(string cursor, string sort)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var array = JsonSerializer.Deserialize<JsonElement[]>(Convert.FromBase64String(padded))!;
            if (array.Length != 3 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != sort)
                throw new FormatException("sort changed");
            var id = array[2].ValueKind == JsonValueKind.String && Guid.TryParse(array[2].GetString(), out var parsed)
                ? parsed
                : throw new FormatException("not an id");
            return ((TKey)DecodeValue(typeof(TKey), array[1]), id);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException or NullReferenceException or InvalidCastException or OverflowException)
        {
            throw AppError.Field("cursor", "This list changed. Reload the page.");
        }
    }

    /// <summary>The cursor's value as the sort key's type; a FormatException for anything else.</summary>
    private static object DecodeValue(Type type, JsonElement raw)
    {
        if (type == typeof(int) || type == typeof(short))
        {
            // A whole number that fits the database's integer (true, 1.5 and "1" are not numbers here).
            if (raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out var number)) throw new FormatException("wrong type");
            if (type == typeof(int)) return number;
            // Priority is a smallint: a number past its range is not one this list produced.
            if (number is < short.MinValue or > short.MaxValue) throw new FormatException("out of range");
            return (short)number;
        }
        if (raw.ValueKind != JsonValueKind.String) throw new FormatException("wrong type");
        var text = raw.GetString()!;
        if (type == typeof(string))
        {
            if (text.Contains('\0') || Text.CodePoints(text) > 1000) throw new FormatException("not a value this list produced");
            return text;
        }
        if (type == typeof(DateOnly))
            return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (type == typeof(DateTime))
        {
            var moment = raw.GetDateTime();
            return DateTime.SpecifyKind(moment.ToUniversalTime(), DateTimeKind.Utc);
        }
        throw new FormatException("unknown sort key");
    }

    public static partial Task<Dictionary<string, object?>> ListIssuesAsync(PlanwiseDb db, Actor actor, IssueFilters filters, string sort, string? cursor, int limit)
    {
        var query = Filtered(db, actor, filters);
        return sort switch
        {
            "updated" => PageAsync(db, query, sort, i => i.UpdatedAt, false, cursor, limit),
            "created" => PageAsync(db, query, sort, i => i.CreatedAt, false, cursor, limit),
            "key" => PageAsync(db, query, sort, i => i.Number, false, cursor, limit),
            "priority" => PageAsync(db, query, sort, i => i.Priority, true, cursor, limit),
            "due" => PageAsync(db, query, sort, i => i.DueDate ?? new DateOnly(9999, 12, 31), true, cursor, limit),
            "title" => PageAsync(db, query, sort, i => i.Title.ToLower(), true, cursor, limit),
            "status" => PageAsync(db, query, sort, i => db.Statuses.Where(s => s.Id == i.StatusId).Select(s => s.Position).First(), true, cursor, limit),
            "rank" => PageAsync(db, query, sort, i => i.Rank, true, cursor, limit),
            _ => throw AppError.Field("sort", "Choose a sort order from the list."),
        };
    }
}
