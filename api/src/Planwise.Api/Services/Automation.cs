using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Workflow rules and repeating tasks. Both run inside the request that caused them, from the
/// one status-change path (Issues.ApplyStatusAsync) and from Issues.CreateIssueAsync. There is
/// no scheduler: a repeating task creates its next occurrence at the moment it is finished.
/// </summary>
public static class Automation
{
    /// <summary>Apply the project's active rules for this trigger. Returns how many fired.</summary>
    public static async Task<int> RunRulesAsync(PlanwiseDb db, Settings settings, Project project, Issue issue, string trigger, Status? status, Guid? actorId, string actorName)
    {
        var rules = await db.WorkflowRules
            .Where(r => r.ProjectId == project.Id && r.Trigger == trigger && r.IsActive)
            .OrderBy(r => r.CreatedAt).ToListAsync();
        var fired = 0;
        foreach (var rule in rules)
        {
            if (trigger == "status_changed" && rule.ToStatusId is not null && rule.ToStatusId != status?.Id) continue;
            var current = await db.Statuses.FindAsync(issue.StatusId);
            var payload = new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(project, issue),
                ["issue_title"] = issue.Title,
                ["actor_name"] = actorName,
                ["status"] = current?.Name ?? "",
                ["rule"] = rule.Name,
            };
            if (rule.Action == "notify_user" && rule.ActionUserId is not null)
            {
                await Notify.SendAsync(db, settings, "status_changed", [rule.ActionUserId], actorId, project.Id, issue.Id, payload);
            }
            else if (rule.Action == "assign_user" && rule.ActionUserId is { } userId)
            {
                if (userId == issue.AssigneeId || !await Projects.IsMemberAsync(db, project.Id, userId)) continue;
                var old = issue.AssigneeId is { } oldId ? await db.Users.FindAsync(oldId) : null;
                var @new = await db.Users.FindAsync(userId);
                Issues.Event(db, issue, actorId, "field_changed", "assignee",
                    old is null ? null : new JsonObject { ["id"] = old.Id.ToString(), ["name"] = old.DisplayName },
                    @new is null ? null : new JsonObject { ["id"] = @new.Id.ToString(), ["name"] = @new.DisplayName, ["rule"] = rule.Name });
                issue.AssigneeId = userId;
                await Notify.SendAsync(db, settings, "assigned", [userId], actorId, project.Id, issue.Id, payload);
            }
            else if (rule.Action == "set_priority" && rule.ActionPriority is > 0 and var priority)
            {
                if (priority == issue.Priority) continue;
                Issues.Event(db, issue, actorId, "field_changed", "priority", JsonValue.Create((int)issue.Priority), JsonValue.Create((int)priority));
                issue.Priority = priority;
            }
            else continue;
            fired++;
        }
        return fired;
    }

    public static DateOnly? Shift(DateOnly? day, string unit, int interval)
    {
        if (day is null) return null;
        return unit switch
        {
            "day" => day.Value.AddDays(interval),
            "week" => day.Value.AddDays(7 * interval),
            _ => AddMonthsClamped(day.Value, interval),
        };
    }

    private static DateOnly AddMonthsClamped(DateOnly day, int interval)
    {
        var month = day.Month - 1 + interval;
        var year = day.Year + month / 12;
        month = month % 12 + 1;
        return new DateOnly(year, month, Math.Min(day.Day, DateTime.DaysInMonth(year, month)));
    }

    /// <summary>A finished repeating task creates its next occurrence, with its dates moved on.</summary>
    public static async Task<Issue?> SpawnNextAsync(PlanwiseDb db, Project project, Issue issue, Guid? actorId)
    {
        var rule = issue.Recurrence;
        if (rule is null || rule.Count == 0) return null;
        int? remaining = rule["remaining"] is JsonValue r ? r.GetValue<int>() : null;
        if (remaining is not null && remaining <= 0) return null;
        var unit = rule["unit"]!.GetValue<string>();
        var interval = rule["interval"] is JsonValue iv && iv.GetValue<int>() is var n && n > 0 ? n : 1;
        var locked = await Workflow.LockProjectAsync(db, project.Id);
        var labelIds = await db.IssueLabels.Where(il => il.IssueId == issue.Id).Select(il => il.LabelId).ToListAsync();
        int? nextRemaining = remaining is null ? null : remaining - 1;
        RecurrenceIn? nextRule = nextRemaining == 0 ? null : new RecurrenceIn { Unit = unit, Interval = interval, Remaining = nextRemaining };

        DateOnly? Within(DateOnly? day)
        {
            // In a strict project, a date pushed past the project's end is left empty.
            if (day is null || !project.IsStrict) return day;
            if (project.StartDate is not null && day < project.StartDate) return null;
            if (project.EndDate is not null && day > project.EndDate) return null;
            return day;
        }

        var nextStart = Within(Shift(issue.StartDate, unit, interval));
        var nextDue = Within(Shift(issue.DueDate, unit, interval));
        if (nextStart is not null && nextDue is not null && nextDue < nextStart) nextStart = null;
        var keepAssignee = issue.AssigneeId is { } a && await Projects.IsMemberAsync(db, project.Id, a);
        var following = await Issues.InsertIssueAsync(db, locked, actorId ?? issue.ReporterId, new IssueInput
        {
            Type = issue.Type,
            Title = issue.Title,
            DescriptionMd = issue.DescriptionMd,
            Priority = issue.Priority,
            AssigneeId = keepAssignee ? issue.AssigneeId : null,
            ReporterId = issue.ReporterId,
            LabelIds = labelIds,
            TaskListId = issue.TaskListId,
            ParentTaskId = issue.ParentTaskId,
            StartDate = nextStart,
            DueDate = nextDue,
            EstimateHours = issue.EstimateHours is { } e ? (double)e : null,
            CustomFields = (JsonObject)issue.CustomFields.DeepClone(),
            Recurrence = nextRule,
        });
        issue.Recurrence = null; // the new occurrence carries the repeat forward
        Issues.Event(db, following, actorId, "field_changed", "repeat", null, new JsonObject { ["repeats"] = Issues.IssueKey(project, issue) });
        return following;
    }
}
