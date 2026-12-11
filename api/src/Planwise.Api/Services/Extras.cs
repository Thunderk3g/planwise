using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

public sealed class PageIn
{
    [MaxLength(200)] public required string Title { get; set; }
    [MaxLength(200_000)] public string BodyMd { get; set; } = "";
}

public sealed class PagePatchIn
{
    [MaxLength(200)] public string? Title { get; set; }
    [MaxLength(200_000)] public string? BodyMd { get; set; }
}

public sealed class TeamIn
{
    [MaxLength(120)] public required string Name { get; set; }
    [MaxLength(500)] public string Description { get; set; } = "";
    [MaxLength(200)] public List<Guid> UserIds { get; set; } = [];
}

public sealed class TeamPatchIn
{
    [MaxLength(120)] public string? Name { get; set; }
    [MaxLength(500)] public string? Description { get; set; }
    [MaxLength(200)] public List<Guid>? UserIds { get; set; }
}

public sealed class AddTeamIn
{
    [AllowedValues("viewer", "member", "admin", ErrorMessage = "Input should be 'viewer', 'member' or 'admin'")]
    public string Role { get; set; } = "member";
}

public sealed class FieldIn
{
    [MaxLength(60)] public required string Name { get; set; }
    [AllowedValues("text", "number", "date", "select", ErrorMessage = "Input should be 'text', 'number', 'date' or 'select'")]
    public string Kind { get; set; } = "text";
    [MaxLength(30)] public List<string> Options { get; set; } = [];
}

public sealed class FieldPatchIn
{
    [MaxLength(60)] public string? Name { get; set; }
    [MaxLength(30)] public List<string>? Options { get; set; }
}

public sealed class RuleIn
{
    [MaxLength(120)] public required string Name { get; set; }
    [AllowedValues("created", "status_changed", ErrorMessage = "Input should be 'created' or 'status_changed'")]
    public required string Trigger { get; set; }
    public Guid? ToStatusId { get; set; }
    [AllowedValues("notify_user", "assign_user", "set_priority", ErrorMessage = "Input should be 'notify_user', 'assign_user' or 'set_priority'")]
    public required string Action { get; set; }
    public Guid? ActionUserId { get; set; }
    [Range(1, 5)] public int? ActionPriority { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class RulePatchIn
{
    [MaxLength(120)] public string? Name { get; set; }
    [AllowedValues("created", "status_changed", null, ErrorMessage = "Input should be 'created' or 'status_changed'")]
    public string? Trigger { get; set; }
    public Guid? ToStatusId { get; set; }
    [AllowedValues("notify_user", "assign_user", "set_priority", null, ErrorMessage = "Input should be 'notify_user', 'assign_user' or 'set_priority'")]
    public string? Action { get; set; }
    public Guid? ActionUserId { get; set; }
    [Range(1, 5)] public int? ActionPriority { get; set; }
    public bool? IsActive { get; set; }
}

/// <summary>Project pages, teams, custom fields, workflow rules and task followers (services/extras.py).</summary>
public static class Extras
{
    public const int MaxPage = 200_000;
    public static readonly string[] FieldKinds = ["text", "number", "date", "select"];
    public static readonly string[] RuleTriggers = ["created", "status_changed"];
    public static readonly string[] RuleActions = ["notify_user", "assign_user", "set_priority"];

    private static string Name(string? value, string what, string field = "name", int limit = 120)
    {
        var name = Text.CleanLine(value ?? "");
        if (name.Length == 0) throw AppError.Field(field, $"Give the {what} a name.");
        return Projects.Truncate(name, limit);
    }

    // --- pages ------------------------------------------------------------------------------
    private static async Task<Dictionary<string, object?>> PageOutAsync(PlanwiseDb db, Page page, Dictionary<Guid, User> users, bool body = false)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = page.Id,
            ["title"] = page.Title,
            ["created_by"] = page.CreatedBy is { } c ? Common.UserBrief(users.GetValueOrDefault(c)) : null,
            ["updated_by"] = page.UpdatedBy is { } u ? Common.UserBrief(users.GetValueOrDefault(u)) : null,
            ["created_at"] = page.CreatedAt,
            ["updated_at"] = page.UpdatedAt,
        };
        if (body)
        {
            var names = await Common.UsersByIdAsync(db, Markdown.MentionedUserIds(page.BodyMd));
            output["body_md"] = page.BodyMd;
            output["body_html"] = Markdown.Render(page.BodyMd, names.Values.ToDictionary(x => x.Id, x => x.DisplayName));
        }
        return output;
    }

    public static async Task<List<Dictionary<string, object?>>> ListPagesAsync(PlanwiseDb db, Guid projectId)
    {
        var pages = await db.Pages.Where(p => p.ProjectId == projectId).OrderBy(p => p.Title.ToLower()).ToListAsync();
        var users = await Common.UsersByIdAsync(db, pages.Select(p => p.CreatedBy).Concat(pages.Select(p => p.UpdatedBy)));
        var result = new List<Dictionary<string, object?>>();
        foreach (var page in pages) result.Add(await PageOutAsync(db, page, users));
        return result;
    }

    private static async Task<Dictionary<string, object?>> PageDetailAsync(PlanwiseDb db, Page page) =>
        await PageOutAsync(db, page, await Common.UsersByIdAsync(db, [page.CreatedBy, page.UpdatedBy]), body: true);

    public static async Task<Page> InsertPageAsync(PlanwiseDb db, Guid projectId, Guid? actorId, string title, string? bodyMd)
    {
        var page = new Page
        {
            ProjectId = projectId,
            Title = Name(title, "page", "title", 200),
            BodyMd = Projects.Truncate(Text.Clean(bodyMd ?? ""), MaxPage),
            CreatedBy = actorId,
            UpdatedBy = actorId,
        };
        db.Pages.Add(page);
        await db.SaveChangesAsync();
        return page;
    }

    public static async Task<Dictionary<string, object?>> CreatePageAsync(Ctx ctx, string title, string bodyMd) =>
        await PageDetailAsync(ctx.Db, await InsertPageAsync(ctx.Db, ctx.P.Id, ctx.Actor.UserId, title, bodyMd));

    public static Task<Dictionary<string, object?>> GetPageAsync(Ctx ctx) => PageDetailAsync(ctx.Db, ctx.Res<Page>());

    public static async Task<Dictionary<string, object?>> UpdatePageAsync(Ctx ctx, PagePatchIn data)
    {
        var page = ctx.Res<Page>();
        if (data.Title is not null) page.Title = Name(data.Title, "page", "title", 200);
        if (data.BodyMd is not null) page.BodyMd = Projects.Truncate(Text.Clean(data.BodyMd), MaxPage);
        page.UpdatedBy = ctx.Actor.UserId;
        page.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return await PageDetailAsync(ctx.Db, page);
    }

    public static async Task DeletePageAsync(Ctx ctx)
    {
        ctx.Db.Pages.Remove(ctx.Res<Page>());
        await ctx.Db.SaveChangesAsync();
    }

    // --- teams ------------------------------------------------------------------------------
    private static async Task<Dictionary<Guid, List<User>>> TeamMembersAsync(PlanwiseDb db, IReadOnlyList<Guid> teamIds)
    {
        var result = teamIds.ToDictionary(id => id, _ => new List<User>());
        if (teamIds.Count == 0) return result;
        var rows = await (from tm in db.TeamMembers
                          join u in db.Users on tm.UserId equals u.Id
                          where teamIds.Contains(tm.TeamId)
                          orderby u.DisplayName.ToLower()
                          select new { tm.TeamId, User = u }).ToListAsync();
        foreach (var row in rows) result[row.TeamId].Add(row.User);
        return result;
    }

    public static Dictionary<string, object?> TeamOut(Team team, List<User> members) => new()
    {
        ["id"] = team.Id,
        ["name"] = team.Name,
        ["description"] = team.Description,
        ["members"] = members.Select(Common.UserBrief).ToList(),
    };

    public static async Task<List<Dictionary<string, object?>>> ListTeamsAsync(PlanwiseDb db)
    {
        var teams = await db.Teams.OrderBy(t => t.Name.ToLower()).ToListAsync();
        var members = await TeamMembersAsync(db, teams.Select(t => t.Id).ToList());
        return teams.Select(t => TeamOut(t, members[t.Id])).ToList();
    }

    private static async Task<Team> TeamAsync(PlanwiseDb db, Guid teamId) =>
        await db.Teams.FindAsync(teamId) ?? throw new AppError("not_found");

    private static async Task CheckTeamNameAsync(PlanwiseDb db, string name, Guid? own)
    {
        var lowered = name.ToLower();
        var clash = await db.Teams.Where(t => t.Name.ToLower() == lowered).Select(t => (Guid?)t.Id).FirstOrDefaultAsync();
        if (clash is not null && clash != own) throw AppError.Field("name", "There is already a team with that name.");
    }

    private static async Task SetTeamMembersAsync(PlanwiseDb db, Team team, IEnumerable<Guid> userIds)
    {
        var wanted = userIds.ToHashSet();
        var found = wanted.Count > 0 ? (await db.Users.Where(u => wanted.Contains(u.Id)).Select(u => u.Id).ToListAsync()).ToHashSet() : [];
        if (!found.SetEquals(wanted)) throw AppError.Field("user_ids", "Choose people who have a Planwise account.");
        await db.SaveChangesAsync();
        await db.TeamMembers.Where(tm => tm.TeamId == team.Id).ExecuteDeleteAsync();
        foreach (var userId in wanted) db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = userId });
        await db.SaveChangesAsync();
    }

    private static async Task<Dictionary<string, object?>> TeamDetailAsync(PlanwiseDb db, Team team) =>
        TeamOut(team, (await TeamMembersAsync(db, [team.Id]))[team.Id]);

    public static async Task<Team> InsertTeamAsync(PlanwiseDb db, string name, string? description, IEnumerable<Guid> userIds)
    {
        var value = Name(name, "team");
        await CheckTeamNameAsync(db, value, null);
        var team = new Team { Name = value, Description = Projects.Truncate(Text.CleanLine(description ?? ""), 500) };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        await SetTeamMembersAsync(db, team, userIds);
        return team;
    }

    public static async Task<Dictionary<string, object?>> CreateTeamAsync(Ctx ctx, TeamIn data)
    {
        var team = await InsertTeamAsync(ctx.Db, data.Name, data.Description, data.UserIds);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "team.create", "team", team.Id, ctx.Ip);
        await ctx.Db.SaveChangesAsync();
        return await TeamDetailAsync(ctx.Db, team);
    }

    public static async Task<Dictionary<string, object?>> UpdateTeamAsync(Ctx ctx, Guid teamId, TeamPatchIn data)
    {
        var team = await TeamAsync(ctx.Db, teamId);
        if (data.Name is not null)
        {
            var value = Name(data.Name, "team");
            await CheckTeamNameAsync(ctx.Db, value, team.Id);
            team.Name = value;
        }
        if (data.Description is not null) team.Description = Projects.Truncate(Text.CleanLine(data.Description), 500);
        if (data.UserIds is not null) await SetTeamMembersAsync(ctx.Db, team, data.UserIds);
        await ctx.Db.SaveChangesAsync();
        return await TeamDetailAsync(ctx.Db, team);
    }

    public static async Task DeleteTeamAsync(Ctx ctx, Guid teamId)
    {
        var team = await TeamAsync(ctx.Db, teamId);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "team.delete", "team", team.Id, ctx.Ip);
        ctx.Db.Teams.Remove(team);
        await ctx.Db.SaveChangesAsync();
    }

    /// <summary>Copy the team's active people into the project. Existing members keep their role.</summary>
    public static async Task<object> AddTeamToProjectAsync(Ctx ctx, Guid teamId, string role)
    {
        var team = await TeamAsync(ctx.Db, teamId);
        // Portal-only accounts never join projects.
        var userIds = await (from tm in ctx.Db.TeamMembers
                             join u in ctx.Db.Users on tm.UserId equals u.Id
                             where tm.TeamId == team.Id && u.IsActive && u.AccountType != "requester"
                             select tm.UserId).ToListAsync();
        var added = await Projects.AddMembersAsync(ctx.Db, ctx.P.Id, userIds, role);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "member.add_team", "project", ctx.P.Id, ctx.Ip,
            new { team = team.Name, added, role });
        await ctx.Db.SaveChangesAsync();
        return new { team = team.Name, added, already_members = userIds.Count - added };
    }

    // --- custom fields ------------------------------------------------------------------------
    public static Dictionary<string, object?> FieldOut(CustomField field) => new()
    {
        ["id"] = field.Id,
        ["name"] = field.Name,
        ["kind"] = field.Kind,
        ["options"] = field.Options ?? [],
        ["position"] = field.Position,
    };

    public static async Task<List<Dictionary<string, object?>>> ListFieldsAsync(PlanwiseDb db, Guid projectId) =>
        (await db.CustomFields.Where(f => f.ProjectId == projectId).OrderBy(f => f.Position).ThenBy(f => f.CreatedAt).ToListAsync())
        .Select(FieldOut).ToList();

    private static JsonArray Options(string kind, IEnumerable<string>? raw)
    {
        if (kind != "select") return [];
        var options = new List<string>();
        foreach (var item in raw ?? [])
        {
            var value = Projects.Truncate(Text.CleanLine(item ?? "None"), 80);
            if (value.Length > 0 && !options.Contains(value)) options.Add(value);
        }
        if (options.Count == 0) throw AppError.Field("options", "Add at least one option for a choice field.");
        return new JsonArray(options.Take(30).Select(o => (JsonNode)JsonValue.Create(o)!).ToArray());
    }

    private static async Task CheckFieldNameAsync(PlanwiseDb db, Guid projectId, string name, Guid? own)
    {
        var lowered = name.ToLower();
        var clash = await db.CustomFields.Where(f => f.ProjectId == projectId && f.Name.ToLower() == lowered)
            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync();
        if (clash is not null && clash != own) throw AppError.Field("name", "This project already has a field with that name.");
    }

    public static async Task<CustomField> InsertFieldAsync(PlanwiseDb db, Guid projectId, string name, string kind, IEnumerable<string>? options = null)
    {
        var value = Name(name, "field", limit: 60);
        if (!FieldKinds.Contains(kind)) throw AppError.Field("kind", "Choose text, number, date or choice.");
        await CheckFieldNameAsync(db, projectId, value, null);
        var count = await db.CustomFields.CountAsync(f => f.ProjectId == projectId);
        if (count >= 20) throw AppError.Field("name", "A project can have up to 20 custom fields.");
        var field = new CustomField
        {
            ProjectId = projectId,
            Name = value,
            Kind = kind,
            Options = Options(kind, options),
            Position = count,
        };
        db.CustomFields.Add(field);
        await db.SaveChangesAsync();
        return field;
    }

    public static async Task<Dictionary<string, object?>> CreateFieldAsync(Ctx ctx, FieldIn data) =>
        FieldOut(await InsertFieldAsync(ctx.Db, ctx.P.Id, data.Name, string.IsNullOrEmpty(data.Kind) ? "text" : data.Kind, data.Options));

    public static async Task<Dictionary<string, object?>> UpdateFieldAsync(Ctx ctx, FieldPatchIn data)
    {
        var field = ctx.Res<CustomField>();
        if (data.Name is not null)
        {
            var value = Name(data.Name, "field", limit: 60);
            await CheckFieldNameAsync(ctx.Db, ctx.P.Id, value, field.Id);
            field.Name = value;
        }
        if (data.Options is not null) field.Options = Options(field.Kind, data.Options);
        await ctx.Db.SaveChangesAsync();
        return FieldOut(field);
    }

    /// <summary>Removes the field and the values tasks hold for it.</summary>
    public static async Task DeleteFieldAsync(Ctx ctx)
    {
        var field = ctx.Res<CustomField>();
        var key = field.Id.ToString();
        var projectId = ctx.P.Id;
        await ctx.Db.SaveChangesAsync();
        await ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE issues SET custom_fields = custom_fields - {key}, updated_at = now() WHERE project_id = {projectId} AND jsonb_exists(custom_fields, {key})");
        ctx.Db.CustomFields.Remove(field);
        await ctx.Db.SaveChangesAsync();
    }

    // --- workflow rules -----------------------------------------------------------------------
    public static Dictionary<string, object?> RuleOut(WorkflowRule rule, Dictionary<Guid, Status> statuses, Dictionary<Guid, User> users)
    {
        var status = rule.ToStatusId is { } sid ? statuses.GetValueOrDefault(sid) : null;
        return new Dictionary<string, object?>
        {
            ["id"] = rule.Id,
            ["name"] = rule.Name,
            ["trigger"] = rule.Trigger,
            ["to_status"] = status is null ? null : new { id = status.Id, name = status.Name },
            ["action"] = rule.Action,
            ["action_user"] = rule.ActionUserId is { } uid ? Common.UserBrief(users.GetValueOrDefault(uid)) : null,
            ["action_priority"] = rule.ActionPriority,
            ["is_active"] = rule.IsActive,
        };
    }

    private static async Task<List<Dictionary<string, object?>>> RulesOutAsync(PlanwiseDb db, Guid projectId, IReadOnlyList<WorkflowRule> rules)
    {
        var statuses = await db.Statuses.Where(s => s.ProjectId == projectId).ToDictionaryAsync(s => s.Id);
        var users = await Common.UsersByIdAsync(db, rules.Select(r => r.ActionUserId));
        return rules.Select(r => RuleOut(r, statuses, users)).ToList();
    }

    public static async Task<List<Dictionary<string, object?>>> ListRulesAsync(PlanwiseDb db, Guid projectId)
    {
        var rules = await db.WorkflowRules.Where(r => r.ProjectId == projectId).OrderBy(r => r.CreatedAt).ToListAsync();
        return await RulesOutAsync(db, projectId, rules);
    }

    private static async Task CheckRuleAsync(PlanwiseDb db, Guid projectId, WorkflowRule rule)
    {
        if (!RuleTriggers.Contains(rule.Trigger)) throw AppError.Field("trigger", "Choose when the rule runs.");
        if (!RuleActions.Contains(rule.Action)) throw AppError.Field("action", "Choose what the rule does.");
        if (rule.Trigger != "status_changed") rule.ToStatusId = null;
        if (rule.ToStatusId is { } statusId)
        {
            var status = await db.Statuses.FindAsync(statusId);
            if (status is null || status.ProjectId != projectId)
                throw AppError.Field("to_status_id", "Choose a status from this project.");
        }
        if (rule.Action is "notify_user" or "assign_user")
        {
            if (rule.ActionUserId is null || !await Projects.IsMemberAsync(db, projectId, rule.ActionUserId.Value))
                throw AppError.Field("action_user_id", "Choose a member of this project.");
            rule.ActionPriority = null;
        }
        else
        {
            if (rule.ActionPriority is null || rule.ActionPriority < 1 || rule.ActionPriority > 5)
                throw AppError.Field("action_priority", "Choose a priority.");
            rule.ActionUserId = null;
        }
    }

    public static async Task<WorkflowRule> InsertRuleAsync(PlanwiseDb db, Guid projectId, Guid? actorId, RuleIn data)
    {
        var rule = new WorkflowRule
        {
            ProjectId = projectId,
            Name = Name(data.Name, "rule"),
            Trigger = data.Trigger ?? "",
            ToStatusId = data.ToStatusId,
            Action = data.Action ?? "",
            ActionUserId = data.ActionUserId,
            ActionPriority = (short?)data.ActionPriority,
            IsActive = data.IsActive,
            CreatedBy = actorId,
        };
        await CheckRuleAsync(db, projectId, rule);
        var count = await db.WorkflowRules.CountAsync(r => r.ProjectId == projectId);
        if (count >= 20) throw AppError.Field("name", "A project can have up to 20 rules.");
        db.WorkflowRules.Add(rule);
        await db.SaveChangesAsync();
        return rule;
    }

    public static async Task<Dictionary<string, object?>> CreateRuleAsync(Ctx ctx, RuleIn data)
    {
        var rule = await InsertRuleAsync(ctx.Db, ctx.P.Id, ctx.Actor.UserId, data);
        return (await RulesOutAsync(ctx.Db, ctx.P.Id, [rule]))[0];
    }

    public static async Task<Dictionary<string, object?>> UpdateRuleAsync(Ctx ctx, Patch<RulePatchIn> patch)
    {
        var rule = ctx.Res<WorkflowRule>();
        var data = patch.Value;
        if (data.Name is not null) rule.Name = Name(data.Name, "rule");
        if (patch.Has("trigger")) rule.Trigger = data.Trigger ?? "";
        if (patch.Has("action")) rule.Action = data.Action ?? "";
        if (patch.Has("to_status_id")) rule.ToStatusId = data.ToStatusId;
        if (patch.Has("action_user_id")) rule.ActionUserId = data.ActionUserId;
        if (patch.Has("action_priority")) rule.ActionPriority = (short?)data.ActionPriority;
        if (data.IsActive is not null) rule.IsActive = data.IsActive.Value;
        await CheckRuleAsync(ctx.Db, ctx.P.Id, rule);
        rule.UpdatedAt = DateTime.UtcNow;
        await ctx.Db.SaveChangesAsync();
        return (await RulesOutAsync(ctx.Db, ctx.P.Id, [rule]))[0];
    }

    public static async Task DeleteRuleAsync(Ctx ctx)
    {
        ctx.Db.WorkflowRules.Remove(ctx.Res<WorkflowRule>());
        await ctx.Db.SaveChangesAsync();
    }

    // --- followers --------------------------------------------------------------------------
    public static async Task SetFollowingAsync(Ctx ctx, bool following)
    {
        var issue = ctx.Res<Issue>();
        Issues.RequireLive(issue);
        var existing = await ctx.Db.IssueFollowers.FirstOrDefaultAsync(f => f.IssueId == issue.Id && f.UserId == ctx.Actor.UserId);
        if (following && existing is null)
            ctx.Db.IssueFollowers.Add(new IssueFollower { ProjectId = ctx.P.Id, IssueId = issue.Id, UserId = ctx.Actor.UserId });
        else if (!following && existing is not null)
            ctx.Db.IssueFollowers.Remove(existing);
        await ctx.Db.SaveChangesAsync();
    }
}
