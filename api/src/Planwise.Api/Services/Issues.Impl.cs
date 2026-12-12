using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

public static partial class Issues
{
    public static readonly Dictionary<int, string> PriorityNames = new()
    {
        [1] = "Highest", [2] = "High", [3] = "Medium", [4] = "Low", [5] = "Lowest",
    };

    public static string TextHash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // --- serialising ------------------------------------------------------------------------
    /// <summary>Everything needed to describe a batch of issues, loaded in a few queries.</summary>
    public sealed class Lookup
    {
        public Dictionary<Guid, Project> Projects { get; set; } = [];
        public Dictionary<Guid, Status> Statuses { get; set; } = [];
        public Dictionary<Guid, User> Users { get; set; } = [];
        public Dictionary<Guid, List<Label>> Labels { get; } = [];
        public Dictionary<Guid, Issue> Parents { get; set; } = [];
        public Dictionary<Guid, HashSet<Guid>> Members { get; } = [];
        public Dictionary<Guid, TaskList> TaskLists { get; set; } = [];
        public Dictionary<Guid, Phase> Phases { get; set; } = [];
        public Dictionary<Guid, (int Total, int Done)> Subtasks { get; } = [];
        public Dictionary<Guid, decimal> Logged { get; set; } = [];
        /// <summary>For a copy made by a repeating task: the finished item's key.</summary>
        public Dictionary<Guid, string> RepeatOf { get; } = [];
    }

    public static async Task<Lookup> LoadLookupAsync(PlanwiseDb db, IReadOnlyList<Issue> issues)
    {
        var lookup = new Lookup();
        if (issues.Count == 0) return lookup;
        var projectIds = issues.Select(i => i.ProjectId).ToHashSet();
        var issueIds = issues.Select(i => i.Id).ToList();
        lookup.Projects = await db.Projects.Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        lookup.Statuses = await db.Statuses.Where(s => projectIds.Contains(s.ProjectId)).ToDictionaryAsync(s => s.Id);
        lookup.Users = await Common.UsersByIdAsync(db, issues.Select(i => i.AssigneeId).Concat(issues.Select(i => (Guid?)i.ReporterId)));
        var labelRows = await (
            from il in db.IssueLabels
            join l in db.Labels on il.LabelId equals l.Id
            where issueIds.Contains(il.IssueId)
            orderby l.Name.ToLower()
            select new { il.IssueId, Label = l }).ToListAsync();
        foreach (var row in labelRows)
        {
            if (!lookup.Labels.TryGetValue(row.IssueId, out var list)) lookup.Labels[row.IssueId] = list = [];
            list.Add(row.Label);
        }
        var parentIds = issues.Where(i => i.ParentId is not null).Select(i => i.ParentId!.Value)
            .Concat(issues.Where(i => i.ParentTaskId is not null).Select(i => i.ParentTaskId!.Value)).ToHashSet();
        if (parentIds.Count > 0)
            lookup.Parents = await db.Issues.Where(i => parentIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
        var memberRows = await (
            from m in db.ProjectMembers
            join u in db.Users on m.UserId equals u.Id
            where projectIds.Contains(m.ProjectId) && u.IsActive
            select new { m.ProjectId, m.UserId }).ToListAsync();
        foreach (var row in memberRows)
        {
            if (!lookup.Members.TryGetValue(row.ProjectId, out var set)) lookup.Members[row.ProjectId] = set = [];
            set.Add(row.UserId);
        }
        var listIds = issues.Where(i => i.TaskListId is not null).Select(i => i.TaskListId!.Value).ToHashSet();
        if (listIds.Count > 0)
        {
            lookup.TaskLists = await db.TaskLists.Where(t => listIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id);
            var phaseIds = lookup.TaskLists.Values.Where(t => t.PhaseId is not null).Select(t => t.PhaseId!.Value).ToHashSet();
            if (phaseIds.Count > 0)
                lookup.Phases = await db.Phases.Where(p => phaseIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        }
        var subtaskRows = await (
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where i.ParentTaskId != null && issueIds.Contains(i.ParentTaskId.Value) && i.DeletedAt == null
            group s by i.ParentTaskId into g
            select new { ParentId = g.Key!.Value, Total = g.Count(), Done = g.Count(x => x.Category == "done") }).ToListAsync();
        foreach (var row in subtaskRows) lookup.Subtasks[row.ParentId] = (row.Total, row.Done);
        // Time that counts as logged: everything except entries an admin rejected (B-02).
        lookup.Logged = await db.TimeLogs.Where(t => issueIds.Contains(t.IssueId) && t.Approval != "rejected")
            .GroupBy(t => t.IssueId)
            .Select(g => new { g.Key, Sum = g.Sum(t => t.Hours) })
            .ToDictionaryAsync(r => r.Key, r => r.Sum);
        // Copies made by a repeating task (Automation.SpawnNextAsync records which one) (B-01).
        var repeats = await db.IssueEvents.AsNoTracking().Where(e => issueIds.Contains(e.IssueId) && e.Field == "repeat")
            .Select(e => new { e.IssueId, e.NewValue }).ToListAsync();
        foreach (var row in repeats)
            if (row.NewValue is JsonObject value && value.TryGetPropertyValue("repeats", out var key) && key is not null)
                lookup.RepeatOf[row.IssueId] = key.GetValue<string>();
        return lookup;
    }

    private static double? Hours(decimal? value) => value is null ? null : (double)value.Value;

    public static Dictionary<string, object?> IssueOut(Issue issue, Lookup lookup)
    {
        var project = lookup.Projects[issue.ProjectId];
        var status = lookup.Statuses[issue.StatusId];
        var assignee = issue.AssigneeId is { } aid ? lookup.Users.GetValueOrDefault(aid) : null;
        var parent = issue.ParentId is { } pid ? lookup.Parents.GetValueOrDefault(pid) : null;
        Dictionary<string, object?>? assigneeOut = null;
        if (assignee is not null)
        {
            assigneeOut = new()
            {
                ["id"] = assignee.Id,
                ["display_name"] = assignee.DisplayName,
                ["is_active"] = assignee.IsActive,
                ["is_member"] = lookup.Members.TryGetValue(project.Id, out var members) && members.Contains(assignee.Id),
            };
        }
        var taskList = issue.TaskListId is { } tid ? lookup.TaskLists.GetValueOrDefault(tid) : null;
        var phase = taskList?.PhaseId is { } phid ? lookup.Phases.GetValueOrDefault(phid) : null;
        var parentTask = issue.ParentTaskId is { } ptid ? lookup.Parents.GetValueOrDefault(ptid) : null;
        var (subTotal, subDone) = lookup.Subtasks.GetValueOrDefault(issue.Id, (0, 0));
        var percent = subTotal > 0
            ? (int)Math.Round(100.0 * subDone / subTotal, MidpointRounding.ToEven)
            : status.Category == "done" ? 100 : 0;
        return new Dictionary<string, object?>
        {
            ["id"] = issue.Id,
            ["key"] = IssueKey(project, issue),
            ["number"] = issue.Number,
            ["project"] = new { id = project.Id, key = project.Key, name = project.Name },
            ["type"] = issue.Type,
            ["title"] = issue.Title,
            ["status"] = new { id = status.Id, name = status.Name, category = status.Category },
            ["priority"] = issue.Priority,
            ["assignee"] = assigneeOut,
            ["reporter"] = Common.UserBrief(lookup.Users.GetValueOrDefault(issue.ReporterId)),
            ["due_date"] = issue.DueDate,
            ["story_points"] = issue.StoryPoints,
            ["labels"] = lookup.Labels.GetValueOrDefault(issue.Id, []).Select(l => Workflow.LabelOut(l)).ToList(),
            ["parent"] = parent is null ? null : new { id = parent.Id, key = IssueKey(project, parent), title = parent.Title },
            ["sprint_id"] = issue.SprintId,
            ["start_date"] = issue.StartDate,
            ["estimate_hours"] = Hours(issue.EstimateHours),
            ["logged_hours"] = Hours(lookup.Logged.GetValueOrDefault(issue.Id)) ?? 0.0,
            ["task_list"] = taskList is null ? null : new
            {
                id = taskList.Id,
                name = taskList.Name,
                phase = phase is null ? null : new { id = phase.Id, name = phase.Name },
            },
            ["parent_task"] = parentTask is null ? null : new { id = parentTask.Id, key = IssueKey(project, parentTask), title = parentTask.Title },
            ["subtasks"] = new { total = subTotal, done = subDone },
            ["percent_complete"] = percent,
            ["custom_fields"] = issue.CustomFields ?? new JsonObject(),
            ["recurrence"] = issue.Recurrence,
            ["repeat_of"] = lookup.RepeatOf.GetValueOrDefault(issue.Id),
            ["rank"] = issue.Rank,
            ["created_at"] = issue.CreatedAt,
            ["updated_at"] = issue.UpdatedAt,
            ["resolved_at"] = issue.ResolvedAt,
            ["deleted_at"] = issue.DeletedAt,
        };
    }

    public static async partial Task<List<Dictionary<string, object?>>> IssuesOutAsync(PlanwiseDb db, IReadOnlyList<Issue> issues)
    {
        var lookup = await LoadLookupAsync(db, issues);
        return issues.Select(i => IssueOut(i, lookup)).ToList();
    }

    private static async Task<List<object>> DependencySideAsync(PlanwiseDb db, Issue issue, bool predecessors)
    {
        var otherIds = predecessors
            ? db.IssueDependencies.Where(d => d.SuccessorId == issue.Id).Select(d => d.PredecessorId)
            : db.IssueDependencies.Where(d => d.PredecessorId == issue.Id).Select(d => d.SuccessorId);
        var rows = await (
            from other in db.Issues
            join s in db.Statuses on other.StatusId equals s.Id
            join p in db.Projects on other.ProjectId equals p.Id
            where otherIds.Contains(other.Id) && other.DeletedAt == null
            orderby other.Number
            select new { Other = other, Status = s, p.Key }).ToListAsync();
        return rows.Select(r => (object)new
        {
            id = r.Other.Id,
            key = $"{r.Key}-{r.Other.Number}",
            title = r.Other.Title,
            status = new { id = r.Status.Id, name = r.Status.Name, category = r.Status.Category },
            start_date = r.Other.StartDate,
            due_date = r.Other.DueDate,
        }).ToList();
    }

    /// <summary>
    /// The copy a finished repeating task created (Automation.SpawnNextAsync records it on the
    /// copy's history), so the item's page and the board can say where it went.
    /// </summary>
    private static async Task<object?> NextOccurrenceAsync(PlanwiseDb db, Issue issue)
    {
        var project = await db.Projects.FindAsync(issue.ProjectId);
        if (project is null) return null;
        var key = IssueKey(project, issue);
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT e.issue_id AS "Value" FROM issue_events e
            JOIN issues i ON i.id = e.issue_id
            JOIN statuses s ON s.id = i.status_id
            WHERE e.project_id = {issue.ProjectId} AND e.field = 'repeat'
              AND e.new_value ->> 'repeats' = {key} AND i.deleted_at IS NULL
            ORDER BY e.created_at DESC LIMIT 1
            """).ToListAsync();
        if (ids.Count == 0) return null;
        var following = await db.Issues.FirstAsync(i => i.Id == ids[0]);
        var statusName = await db.Statuses.Where(s => s.Id == following.StatusId).Select(s => s.Name).FirstAsync();
        return new
        {
            key = IssueKey(project, following),
            due_date = following.DueDate,
            start_date = following.StartDate,
            status = statusName,
        };
    }

    public static async partial Task<Dictionary<string, object?>> IssueDetailAsync(PlanwiseDb db, Issue issue, Actor? actor)
    {
        var lookup = await LoadLookupAsync(db, [issue]);
        var output = IssueOut(issue, lookup);
        var mentioned = await Common.UsersByIdAsync(db, Markdown.MentionedUserIds(issue.DescriptionMd));
        output["description_md"] = issue.DescriptionMd;
        output["description_html"] = Markdown.Render(issue.DescriptionMd, mentioned.Values.ToDictionary(u => u.Id, u => u.DisplayName));
        output["description_hash"] = TextHash(issue.DescriptionMd);
        output["template_key"] = issue.TemplateKey;
        output["deleted_by"] = issue.DeletedBy is { } deletedBy ? Common.UserBrief(await db.Users.FindAsync(deletedBy)) : null;
        output["next_occurrence"] = await NextOccurrenceAsync(db, issue);
        if (issue.Type == "epic")
        {
            var children = await db.Issues.Where(i => i.ParentId == issue.Id && i.DeletedAt == null).OrderBy(i => i.Number).ToListAsync();
            output["children"] = await IssuesOutAsync(db, children);
        }
        var subtasks = await db.Issues.Where(i => i.ParentTaskId == issue.Id && i.DeletedAt == null).OrderBy(i => i.Number).ToListAsync();
        output["subtask_items"] = await IssuesOutAsync(db, subtasks);
        output["blocked_by"] = await DependencySideAsync(db, issue, predecessors: true);
        output["blocks"] = await DependencySideAsync(db, issue, predecessors: false);
        var followerIds = await db.IssueFollowers.Where(f => f.IssueId == issue.Id).Select(f => f.UserId).ToListAsync();
        var followers = await Common.UsersByIdAsync(db, followerIds);
        output["followers"] = followers.Values
            .OrderBy(u => u.DisplayName.ToLowerInvariant(), StringComparer.Ordinal)
            .Select(Common.UserBrief).ToList();
        output["is_following"] = actor is not null && followerIds.Contains(actor.UserId);
        output["ticket"] = await Tickets.TicketOutAsync(db, issue);
        return output;
    }

    // --- validation of IDs in request bodies (architecture.md 4.1) ----------------------------
    private static async Task<Status> StatusAsync(PlanwiseDb db, Guid projectId, Guid statusId)
    {
        var status = await db.Statuses.FindAsync(statusId);
        if (status is null || status.ProjectId != projectId)
            throw AppError.Field("status_id", "Choose a status from this project.");
        return status;
    }

    private static async Task<Guid?> AssigneeAsync(PlanwiseDb db, Guid projectId, Guid? userId)
    {
        if (userId is not null && !await Projects.IsMemberAsync(db, projectId, userId.Value))
            throw AppError.Field("assignee_id", "Choose someone who is a member of this project.");
        return userId;
    }

    private static async Task<Guid?> ParentAsync(PlanwiseDb db, Guid projectId, Guid? parentId, string issueType, Guid? ownId)
    {
        if (parentId is null) return null;
        var parent = await db.Issues.FindAsync(parentId.Value);
        if (parent is null || parent.ProjectId != projectId || parent.DeletedAt is not null)
            throw AppError.Field("parent_id", "Choose an epic from this project.");
        if (parent.Type != "epic" || parent.Id == ownId)
            throw AppError.Field("parent_id", "Only an epic can contain other items.");
        if (issueType == "epic")
            throw AppError.Field("parent_id", "An epic can't be inside another epic.");
        return parent.Id;
    }

    private static async Task<List<Label>> LabelsAsync(PlanwiseDb db, Guid projectId, IEnumerable<Guid> labelIds)
    {
        var wanted = labelIds.ToHashSet();
        var labels = await db.Labels.Where(l => wanted.Contains(l.Id) && l.ProjectId == projectId).ToListAsync();
        if (labels.Count != wanted.Count) throw AppError.Field("label_ids", "Choose labels from this project.");
        return labels;
    }

    private static async Task<Guid?> SprintAsync(PlanwiseDb db, Guid projectId, Guid? sprintId)
    {
        if (sprintId is null) return null;
        var sprint = await db.Sprints.FindAsync(sprintId.Value);
        if (sprint is null || sprint.ProjectId != projectId)
            throw AppError.Field("sprint_id", "Choose a sprint from this project.");
        if (sprint.State == "completed")
            throw AppError.Field("sprint_id", "That sprint is finished. Choose a planned or active sprint.");
        return sprint.Id;
    }

    private static async Task<TaskList?> TaskListAsync(PlanwiseDb db, Guid projectId, Guid? taskListId)
    {
        if (taskListId is null) return null;
        var taskList = await db.TaskLists.FindAsync(taskListId.Value);
        if (taskList is null || taskList.ProjectId != projectId)
            throw AppError.Field("task_list_id", "Choose a task list from this project.");
        return taskList;
    }

    /// <summary>Sub-tasks go one level deep: the parent is a live task that is not itself a sub-task.</summary>
    private static async Task<Issue?> ParentTaskAsync(PlanwiseDb db, Guid projectId, Guid? parentTaskId, Issue? own)
    {
        if (parentTaskId is null) return null;
        var parent = await db.Issues.FindAsync(parentTaskId.Value);
        if (parent is null || parent.ProjectId != projectId || parent.DeletedAt is not null)
            throw AppError.Field("parent_task_id", "Choose a task from this project.");
        if (own is not null && parent.Id == own.Id)
            throw AppError.Field("parent_task_id", "A task can't be its own sub-task.");
        if (parent.Type == "epic")
            throw AppError.Field("parent_task_id", "An epic holds items through the Epic field instead.");
        if (parent.ParentTaskId is not null)
            throw AppError.Field("parent_task_id", "Sub-tasks go one level deep. Choose a task that isn't a sub-task.");
        if (own is not null && await db.Issues.AnyAsync(i => i.ParentTaskId == own.Id && i.DeletedAt == null))
            throw AppError.Field("parent_task_id", "This task has sub-tasks of its own, so it can't become one.");
        return parent;
    }

    public static void CheckDates(Project project, DateOnly? start, DateOnly? due)
    {
        if (start is not null && due is not null && due < start)
            throw AppError.Field("due_date", "The due date must be on or after the start date.");
        if (!project.IsStrict) return;
        foreach (var (name, value) in new[] { ("start_date", start), ("due_date", due) })
        {
            if (value is null) continue;
            var tooEarly = project.StartDate is not null && value < project.StartDate;
            var tooLate = project.EndDate is not null && value > project.EndDate;
            if (tooEarly || tooLate)
            {
                var first = project.StartDate?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? "the start";
                var last = project.EndDate?.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) ?? "the end";
                throw AppError.Field(name, $"This is a strict project: task dates must fall between {first} and {last}.");
            }
        }
    }

    private static decimal? Estimate(double? value)
    {
        if (value is null) return null;
        var number = Math.Round(decimal.Parse(value.Value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture), 2, MidpointRounding.ToEven);
        if (number < 0 || number > 9999) throw AppError.Field("estimate_hours", "Enter between 0 and 9999 hours.");
        return number;
    }

    private static readonly string[] RecurUnits = ["day", "week", "month"];

    private static JsonObject? Recurrence(RecurrenceIn? value)
    {
        if (value is null) return null;
        if (!RecurUnits.Contains(value.Unit)) throw AppError.Field("recurrence", "Repeat every day, week or month.");
        if (value.Interval is < 1 or > 365) throw AppError.Field("recurrence", "Repeat every 1 to 365 days, weeks or months.");
        if (value.Remaining is < 1 or > 999) throw AppError.Field("recurrence", "End after 1 to 999 more times, or leave it open.");
        return new JsonObject { ["unit"] = value.Unit, ["interval"] = value.Interval, ["remaining"] = value.Remaining };
    }

    private static JsonNode? FieldValue(CustomField definition, JsonNode? raw)
    {
        if (raw is null) return null;
        if (raw is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() == "") return null;
        string RawText() => raw is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : raw.ToJsonString();
        if (definition.Kind == "number")
        {
            double number;
            if (raw is JsonValue nv && nv.GetValueKind() == JsonValueKind.Number) number = nv.GetValue<double>();
            else if (raw is JsonValue bv && bv.GetValueKind() is JsonValueKind.True or JsonValueKind.False) number = bv.GetValue<bool>() ? 1 : 0;
            else if (!double.TryParse(RawText().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) || double.IsNaN(number) || double.IsInfinity(number))
                throw AppError.Field("custom_fields", $"{definition.Name}: enter a number.");
            return number == Math.Floor(number) && Math.Abs(number) < 9e15 ? JsonValue.Create((long)number) : JsonValue.Create(number);
        }
        if (definition.Kind == "date")
        {
            if (!DateOnly.TryParseExact(RawText(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw AppError.Field("custom_fields", $"{definition.Name}: choose a date.");
            return JsonValue.Create(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        var text = Text.CleanLine(RawText());
        if (text.Length > 500) text = text[..500];
        if (definition.Kind == "select" && !definition.Options.Any(o => o is JsonValue ov && ov.GetValueKind() == JsonValueKind.String && ov.GetValue<string>() == text))
            throw AppError.Field("custom_fields", $"{definition.Name}: choose one of the options.");
        return text.Length == 0 ? null : JsonValue.Create(text);
    }

    /// <summary>Merge changed custom field values into the stored ones; returns (values, changes).</summary>
    private static async Task<(JsonObject Values, List<(string Name, JsonNode? Old, JsonNode? New)> Changes)> CustomFieldsAsync(
        PlanwiseDb db, Guid projectId, JsonObject? current, JsonObject changes)
    {
        var definitions = await db.CustomFields.Where(f => f.ProjectId == projectId).ToDictionaryAsync(f => f.Id.ToString());
        var result = (JsonObject)(current?.DeepClone() ?? new JsonObject());
        var changed = new List<(string, JsonNode?, JsonNode?)>();
        foreach (var (fieldId, raw) in changes)
        {
            var key = Text.ParseGuid(fieldId)?.ToString() ?? fieldId;
            if (!definitions.TryGetValue(key, out var definition))
                throw AppError.Field("custom_fields", "Choose a field from this project.");
            var value = FieldValue(definition, raw);
            var old = result[key]?.DeepClone();
            if (value is null) result.Remove(key);
            else result[key] = value.DeepClone();
            if (!JsonNode.DeepEquals(old, value)) changed.Add((definition.Name, old, value));
        }
        return (result, changed);
    }

    private static string CheckTitle(string? value)
    {
        var title = Text.CleanLine(value ?? "");
        if (title.Length == 0) throw AppError.Field("title", "Give it a short title.");
        if (Text.CodePoints(title) > MaxTitle) throw AppError.Field("title", $"Use at most {MaxTitle} characters.");
        return title;
    }

    private static string CheckDescription(string? value)
    {
        var text = Text.Clean(value ?? "");
        if (Encoding.UTF8.GetByteCount(text) > MaxText)
            throw AppError.Field("description_md", "The description is too long (100 KB at most).");
        return text;
    }

    private static string SearchBody(string? templateKey, string description) =>
        Text.ForSearch(Templates.StripUnchanged(templateKey, description));

    public static Dictionary<string, object?> Payload(Project project, Issue issue, Actor actor, string? where = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["issue_key"] = IssueKey(project, issue),
            ["issue_title"] = issue.Title,
            ["actor_name"] = actor.DisplayName,
        };
        if (where is not null) payload["where"] = where;
        return payload;
    }

    private static async Task NotifyMentionsAsync(Ctx ctx, Issue issue, string before, string after)
    {
        var newMentions = Markdown.MentionedUserIds(after);
        newMentions.ExceptWith(Markdown.MentionedUserIds(before));
        if (newMentions.Count > 0)
            await Notify.SendAsync(ctx.Db, ctx.Settings, "mentioned", newMentions.Select(id => (Guid?)id), ctx.Actor.UserId,
                ctx.P.Id, issue.Id, Payload(ctx.P, issue, ctx.Actor, where: "description"));
    }

    // --- create -----------------------------------------------------------------------------
    public static async partial Task<Issue> InsertIssueAsync(PlanwiseDb db, Project project, Guid actorId, IssueInput data)
    {
        var templateKey = string.IsNullOrEmpty(data.TemplateKey) ? null : data.TemplateKey;
        if (templateKey is not null && !Templates.ByKey.ContainsKey(templateKey))
            throw AppError.Field("template_key", "Choose one of the templates.");
        var issueType = !string.IsNullOrEmpty(data.Type) ? data.Type : templateKey is not null ? Templates.ByKey[templateKey].Type : "task";
        var title = CheckTitle(data.Title);
        var description = CheckDescription(data.DescriptionMd);
        Status status;
        if (data.StatusId is { } statusId)
            status = await StatusAsync(db, project.Id, statusId);
        else
            status = await db.Statuses.Where(s => s.ProjectId == project.Id)
                .OrderBy(s => s.Category != "todo").ThenBy(s => s.Position).FirstAsync();
        var assigneeId = await AssigneeAsync(db, project.Id, data.AssigneeId);
        var parentId = await ParentAsync(db, project.Id, data.ParentId, issueType, null);
        var labels = await LabelsAsync(db, project.Id, data.LabelIds ?? []);
        var sprintId = await SprintAsync(db, project.Id, data.SprintId);
        var parentTask = await ParentTaskAsync(db, project.Id, data.ParentTaskId, null);
        if (parentTask is not null && issueType == "epic")
            throw AppError.Field("parent_task_id", "An epic can't be a sub-task.");
        var taskList = await TaskListAsync(db, project.Id, data.TaskListId);
        var taskListId = taskList?.Id;
        if (taskListId is null && parentTask is not null) taskListId = parentTask.TaskListId; // a sub-task sits with its parent
        CheckDates(project, data.StartDate, data.DueDate);
        var (customFields, _) = await CustomFieldsAsync(db, project.Id, new JsonObject(), data.CustomFields ?? new JsonObject());

        var number = project.NextIssueNumber;
        project.NextIssueNumber = number + 1;
        var lastRank = await db.Issues.Where(i => i.ProjectId == project.Id).MaxAsync(i => (string?)i.Rank);
        var issue = new Issue
        {
            ProjectId = project.Id,
            Number = number,
            Type = issueType,
            TemplateKey = templateKey,
            Title = title,
            DescriptionMd = description,
            SearchBody = SearchBody(templateKey, description),
            StatusId = status.Id,
            Priority = (short)(data.Priority is > 0 ? data.Priority.Value : 3),
            AssigneeId = assigneeId,
            ReporterId = data.ReporterId ?? actorId,
            DueDate = data.DueDate,
            StoryPoints = (short?)data.StoryPoints,
            ParentId = parentId,
            SprintId = sprintId,
            TaskListId = taskListId,
            ParentTaskId = parentTask?.Id,
            StartDate = data.StartDate,
            EstimateHours = Estimate(data.EstimateHours),
            CustomFields = customFields,
            Recurrence = Recurrence(data.Recurrence),
            Rank = Rank.KeyBetween(lastRank, null),
            ResolvedAt = status.Category == "done" ? DateTime.UtcNow : null,
        };
        db.Issues.Add(issue);
        await db.SaveChangesAsync();
        foreach (var label in labels)
            db.IssueLabels.Add(new IssueLabel { ProjectId = project.Id, IssueId = issue.Id, LabelId = label.Id });
        Event(db, issue, actorId, "created", @new: new JsonObject { ["title"] = title, ["type"] = issueType, ["status"] = status.Name });
        await db.SaveChangesAsync();
        return issue;
    }

    public static async Task<Issue> CreateIssueAsync(Ctx ctx, IssueInput data)
    {
        var db = ctx.Db;
        var project = await Workflow.LockProjectAsync(db, ctx.P.Id);
        var issue = await InsertIssueAsync(db, project, ctx.Actor.UserId, data);
        await Attachments.ClaimForTextAsync(ctx, issue, null, issue.DescriptionMd);
        if (issue.AssigneeId is not null)
            await Notify.SendAsync(db, ctx.Settings, "assigned", [issue.AssigneeId], ctx.Actor.UserId, project.Id, issue.Id, Payload(project, issue, ctx.Actor));
        await NotifyMentionsAsync(ctx, issue, "", issue.DescriptionMd);
        await Automation.RunRulesAsync(db, ctx.Settings, project, issue, "created", null, ctx.Actor.UserId, ctx.Actor.DisplayName);
        await db.SaveChangesAsync();
        return issue;
    }

    /// <summary>
    /// The one place a task's status changes, for edits and board moves alike: history,
    /// resolved time, notifications (assignee, reporter, followers), workflow rules, repeats.
    /// </summary>
    public static async Task ApplyStatusAsync(PlanwiseDb db, Settings settings, Project project, Issue issue, Status newStatus, Guid? actorId, string actorName)
    {
        var oldStatus = await db.Statuses.FindAsync(issue.StatusId) ?? throw new InvalidOperationException("status missing");
        Event(db, issue, actorId, "field_changed", "status",
            new JsonObject { ["id"] = oldStatus.Id.ToString(), ["name"] = oldStatus.Name },
            new JsonObject { ["id"] = newStatus.Id.ToString(), ["name"] = newStatus.Name });
        issue.StatusId = newStatus.Id;
        var finished = newStatus.Category == "done" && oldStatus.Category != "done";
        if (finished) issue.ResolvedAt = DateTime.UtcNow;
        else if (newStatus.Category != "done") issue.ResolvedAt = null;
        var followers = await db.IssueFollowers.Where(f => f.IssueId == issue.Id).Select(f => (Guid?)f.UserId).ToListAsync();
        await Notify.SendAsync(db, settings, "status_changed", [issue.AssigneeId, issue.ReporterId, .. followers], actorId, project.Id, issue.Id,
            new Dictionary<string, object?>
            {
                ["issue_key"] = IssueKey(project, issue),
                ["issue_title"] = issue.Title,
                ["actor_name"] = actorName,
                ["status"] = newStatus.Name,
            });
        await Tickets.OnStatusChangedAsync(db, settings, project, issue, oldStatus, newStatus, actorId);
        await Automation.RunRulesAsync(db, settings, project, issue, "status_changed", newStatus, actorId, actorName);
        if (finished) await Automation.SpawnNextAsync(db, project, issue, actorId);
    }

    // --- edit -------------------------------------------------------------------------------
    private static async Task<JsonNode?> SnapshotUserAsync(PlanwiseDb db, Guid? userId)
    {
        if (userId is null) return null;
        var user = await db.Users.FindAsync(userId.Value);
        return new JsonObject { ["id"] = userId.Value.ToString(), ["name"] = user?.DisplayName ?? "Unknown" };
    }

    private static async Task<JsonNode?> SnapshotIssueAsync(PlanwiseDb db, Project project, Guid? issueId)
    {
        if (issueId is null) return null;
        var other = await db.Issues.FindAsync(issueId.Value);
        return other is null ? null : new JsonObject { ["id"] = issueId.Value.ToString(), ["key"] = IssueKey(project, other), ["title"] = other.Title };
    }

    private static JsonNode? Jsonable(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        DateOnly d => JsonValue.Create(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        Guid g => JsonValue.Create(g.ToString()),
        _ => Json.ToNode(value),
    };

    /// <summary>An issue the actor can see, by its key (for example in a filter).</summary>
    public static async Task<Issue> IssueByKeyAsync(PlanwiseDb db, Actor actor, string key)
    {
        var parsed = Text.ParseIssueKey(key) ?? throw AppError.Field("key", "Use an item key like MKT-42.");
        var visible = Policy.VisibleProjectIds(db, actor);
        var issue = await (
            from i in db.Issues
            join p in db.Projects on i.ProjectId equals p.Id
            where p.Key == parsed.Key && i.Number == parsed.Number && visible.Contains(i.ProjectId)
            select i).FirstOrDefaultAsync();
        return issue ?? throw new AppError("not_found");
    }

    /// <summary>Row lock on the issue until the transaction ends; re-reads it under the lock.</summary>
    public static async Task<Issue> LockIssueAsync(PlanwiseDb db, Issue issue)
    {
        await db.EnsureTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM issues WHERE id = {issue.Id} FOR UPDATE");
        var entry = db.Entry(issue);
        if (entry.State == EntityState.Unchanged) await entry.ReloadAsync();
        else if (entry.State == EntityState.Detached) return await db.Issues.SingleAsync(i => i.Id == issue.Id);
        return issue;
    }

    /// <summary>PATCH /issues/{key} body.</summary>
    public sealed class IssuePatch
    {
        [System.ComponentModel.DataAnnotations.MaxLength(1000)] public string? Title { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(1000)] public string? TitleBase { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(200_000)] public string? DescriptionMd { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(64)] public string? DescriptionBaseHash { get; set; }
        [System.ComponentModel.DataAnnotations.RegularExpression("^(task|bug|story|epic)$")] public string? Type { get; set; }
        public Guid? StatusId { get; set; }
        [System.ComponentModel.DataAnnotations.Range(1, 5)] public int? Priority { get; set; }
        public Guid? AssigneeId { get; set; }
        public DateOnly? DueDate { get; set; }
        [System.ComponentModel.DataAnnotations.Range(0, 999)] public int? StoryPoints { get; set; }
        public Guid? ParentId { get; set; }
        public Guid? SprintId { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(20)] public List<Guid>? LabelIds { get; set; }
        public Guid? TaskListId { get; set; }
        public Guid? ParentTaskId { get; set; }
        public DateOnly? StartDate { get; set; }
        [System.ComponentModel.DataAnnotations.Range(0d, 9999d)] public double? EstimateHours { get; set; }
        public JsonObject? CustomFields { get; set; }
        public RecurrenceIn? Recurrence { get; set; }
    }

    /// <summary>
    /// Apply every field whose stored value still matches; report the rest as conflicts.
    /// Title and description are checked against the value the person started from
    /// (title_base, description_base_hash). Other fields are last-write-wins.
    /// </summary>
    public static async Task<(Issue Issue, Dictionary<string, object?> Conflicts)> UpdateIssueAsync(Ctx ctx, Patch<IssuePatch> patch)
    {
        var db = ctx.Db;
        var project = ctx.P;
        var data = patch.Value;
        // A status change can need the project lock (a finished repeating task creates its next
        // copy). Board moves, sprint completion and status deletion take the project lock first
        // and then the item, so take them in the same order here: the other way round, two such
        // requests can wait on each other until Postgres ends one of them.
        if (patch.Has("status_id") && data.StatusId is not null) await Workflow.LockProjectAsync(db, project.Id);
        var issue = await LockIssueAsync(db, ctx.Res<Issue>());
        RequireLive(issue);
        var actorId = ctx.Actor.UserId;
        var conflicts = new Dictionary<string, object?>();
        var changed = false;

        void Record(string field, object? old, object? @new)
        {
            changed = true;
            Event(db, issue, actorId, "field_changed", field, Jsonable(old), Jsonable(@new));
        }

        if (patch.Has("title"))
        {
            var newTitle = CheckTitle(data.Title);
            var titleBase = data.TitleBase;
            if (titleBase is not null && Text.CleanLine(titleBase) != issue.Title && newTitle != issue.Title)
                conflicts["title"] = issue.Title;
            else if (newTitle != issue.Title)
            {
                Record("title", issue.Title, newTitle);
                issue.Title = newTitle;
            }
        }

        if (patch.Has("description_md"))
        {
            var newText = CheckDescription(data.DescriptionMd);
            var baseHash = data.DescriptionBaseHash;
            var current = issue.DescriptionMd;
            if (!string.IsNullOrEmpty(baseHash) && baseHash != TextHash(current) && newText != current)
                conflicts["description_md"] = new { text = current, hash = TextHash(current) };
            else if (newText != current)
            {
                Record("description", current, newText);
                issue.DescriptionMd = newText;
                issue.SearchBody = SearchBody(issue.TemplateKey, newText);
                await Attachments.ClaimForTextAsync(ctx, issue, null, newText);
                await NotifyMentionsAsync(ctx, issue, current, newText);
            }
        }

        if (patch.Has("type") && !string.IsNullOrEmpty(data.Type) && data.Type != issue.Type)
        {
            if (data.Type == "epic" && issue.ParentId is not null)
                throw AppError.Field("type", "Take it out of its epic before making it an epic.");
            if (issue.Type == "epic" && await db.Issues.AnyAsync(i => i.ParentId == issue.Id))
                throw AppError.Field("type", "Move this epic's items out before changing its type.");
            Record("type", issue.Type, data.Type);
            issue.Type = data.Type;
        }

        if (patch.Has("status_id") && data.StatusId is { } statusId && statusId != issue.StatusId)
        {
            var newStatus = await StatusAsync(db, project.Id, statusId);
            await ApplyStatusAsync(db, ctx.Settings, project, issue, newStatus, actorId, ctx.Actor.DisplayName);
            changed = true;
        }

        if (patch.Has("priority") && data.Priority is > 0 && data.Priority != issue.Priority)
        {
            Record("priority", (int)issue.Priority, data.Priority.Value);
            issue.Priority = (short)data.Priority.Value;
        }

        if (patch.Has("assignee_id") && data.AssigneeId != issue.AssigneeId)
        {
            var newAssignee = await AssigneeAsync(db, project.Id, data.AssigneeId);
            Record("assignee", await SnapshotUserAsync(db, issue.AssigneeId), await SnapshotUserAsync(db, newAssignee));
            issue.AssigneeId = newAssignee;
            if (newAssignee is not null)
                await Notify.SendAsync(db, ctx.Settings, "assigned", [newAssignee], actorId, project.Id, issue.Id, Payload(project, issue, ctx.Actor));
        }

        var newStart = patch.Has("start_date") ? data.StartDate : issue.StartDate;
        var newDue = patch.Has("due_date") ? data.DueDate : issue.DueDate;
        if (newStart != issue.StartDate || newDue != issue.DueDate) CheckDates(project, newStart, newDue);

        if (patch.Has("start_date") && data.StartDate != issue.StartDate)
        {
            Record("start_date", issue.StartDate, data.StartDate);
            issue.StartDate = data.StartDate;
        }

        if (patch.Has("due_date") && data.DueDate != issue.DueDate)
        {
            Record("due_date", issue.DueDate, data.DueDate);
            issue.DueDate = data.DueDate;
        }

        if (patch.Has("estimate_hours"))
        {
            var newEstimate = Estimate(data.EstimateHours);
            if (newEstimate != issue.EstimateHours)
            {
                Record("estimate_hours", Hours(issue.EstimateHours), Hours(newEstimate));
                issue.EstimateHours = newEstimate;
            }
        }

        if (patch.Has("parent_task_id") && data.ParentTaskId != issue.ParentTaskId)
        {
            var newParentTask = await ParentTaskAsync(db, project.Id, data.ParentTaskId, issue);
            if (newParentTask is not null && issue.Type == "epic")
                throw AppError.Field("parent_task_id", "An epic can't be a sub-task.");
            Record("parent_task", await SnapshotIssueAsync(db, project, issue.ParentTaskId), await SnapshotIssueAsync(db, project, newParentTask?.Id));
            issue.ParentTaskId = newParentTask?.Id;
            if (newParentTask is not null && !patch.Has("task_list_id")) issue.TaskListId = newParentTask.TaskListId;
        }

        if (patch.Has("task_list_id") && data.TaskListId != issue.TaskListId)
        {
            var newList = await TaskListAsync(db, project.Id, data.TaskListId);
            var oldList = issue.TaskListId is { } oldListId ? await db.TaskLists.FindAsync(oldListId) : null;
            Record("task_list",
                oldList is null ? null : new JsonObject { ["id"] = oldList.Id.ToString(), ["name"] = oldList.Name },
                newList is null ? null : new JsonObject { ["id"] = newList.Id.ToString(), ["name"] = newList.Name });
            issue.TaskListId = newList?.Id;
        }

        if (data.CustomFields is { Count: > 0 })
        {
            var (values, fieldChanges) = await CustomFieldsAsync(db, project.Id, issue.CustomFields, data.CustomFields);
            foreach (var (name, old, @new) in fieldChanges) Record(name, old, @new);
            if (fieldChanges.Count > 0) issue.CustomFields = values;
        }

        if (patch.Has("recurrence"))
        {
            var newRecurrence = Recurrence(data.Recurrence);
            if (!JsonNode.DeepEquals(newRecurrence, issue.Recurrence))
            {
                Record("repeat", issue.Recurrence, newRecurrence);
                issue.Recurrence = newRecurrence;
            }
        }

        if (patch.Has("story_points") && data.StoryPoints != issue.StoryPoints)
        {
            Record("story_points", (int?)issue.StoryPoints, data.StoryPoints);
            issue.StoryPoints = (short?)data.StoryPoints;
        }

        if (patch.Has("parent_id") && data.ParentId != issue.ParentId)
        {
            var newParent = await ParentAsync(db, project.Id, data.ParentId, issue.Type, issue.Id);
            Record("parent", await SnapshotIssueAsync(db, project, issue.ParentId), await SnapshotIssueAsync(db, project, newParent));
            issue.ParentId = newParent;
        }

        if (patch.Has("sprint_id") && data.SprintId != issue.SprintId)
        {
            var newSprint = await SprintAsync(db, project.Id, data.SprintId);
            var oldSprint = issue.SprintId is { } oldSprintId ? await db.Sprints.FindAsync(oldSprintId) : null;
            var newSprintRow = newSprint is { } nsid ? await db.Sprints.FindAsync(nsid) : null;
            Record("sprint",
                oldSprint is null ? null : new JsonObject { ["id"] = oldSprint.Id.ToString(), ["name"] = oldSprint.Name },
                newSprintRow is null ? null : new JsonObject { ["id"] = newSprintRow.Id.ToString(), ["name"] = newSprintRow.Name });
            issue.SprintId = newSprint;
        }

        if (patch.Has("label_ids") && data.LabelIds is not null)
        {
            var newLabels = await LabelsAsync(db, project.Id, data.LabelIds);
            var current = await (
                from l in db.Labels
                join il in db.IssueLabels on l.Id equals il.LabelId
                where il.IssueId == issue.Id
                select l).ToListAsync();
            if (!current.Select(l => l.Id).ToHashSet().SetEquals(newLabels.Select(l => l.Id)))
            {
                Record("labels",
                    new JsonArray(current.Select(l => l.Name).Order(StringComparer.Ordinal).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
                    new JsonArray(newLabels.Select(l => l.Name).Order(StringComparer.Ordinal).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()));
                var existing = await db.IssueLabels.Where(il => il.IssueId == issue.Id).ToListAsync();
                db.IssueLabels.RemoveRange(existing);
                await db.SaveChangesAsync();
                foreach (var label in newLabels)
                    db.IssueLabels.Add(new IssueLabel { ProjectId = project.Id, IssueId = issue.Id, LabelId = label.Id });
            }
        }

        if (changed) issue.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return (issue, conflicts);
    }

    public static async Task<Issue> SetDeletedAsync(Ctx ctx, bool deleted)
    {
        var issue = await LockIssueAsync(ctx.Db, ctx.Res<Issue>());
        if (deleted && issue.DeletedAt is null)
        {
            issue.DeletedAt = DateTime.UtcNow;
            issue.DeletedBy = ctx.Actor.UserId;
            Event(ctx.Db, issue, ctx.Actor.UserId, "deleted");
        }
        else if (!deleted && issue.DeletedAt is not null)
        {
            issue.DeletedAt = null;
            issue.DeletedBy = null;
            Event(ctx.Db, issue, ctx.Actor.UserId, "restored");
        }
        issue.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return issue;
    }

    public static async Task<List<object>> HistoryAsync(PlanwiseDb db, Issue issue)
    {
        var events = await db.IssueEvents.Where(e => e.IssueId == issue.Id).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync();
        var users = await Common.UsersByIdAsync(db, events.Select(e => e.ActorId));
        return events.Select(e => (object)new
        {
            id = e.Id,
            kind = e.Kind,
            field = e.Field,
            old = e.OldValue,
            @new = e.NewValue,
            actor = e.ActorId is { } a ? Common.UserBrief(users.GetValueOrDefault(a)) : null,
            created_at = e.CreatedAt,
        }).ToList();
    }
}
