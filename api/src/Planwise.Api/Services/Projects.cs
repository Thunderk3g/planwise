using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>PATCH /projects/{key} body.</summary>
public sealed class ProjectPatchIn
{
    [System.ComponentModel.DataAnnotations.MaxLength(80)] public string? Name { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(2000)] public string? Description { get; set; }
    public bool? SprintsEnabled { get; set; }
    public bool? StoryPointsEnabled { get; set; }
    [System.ComponentModel.DataAnnotations.Range(1, 365)] public int? DoneWindowDays { get; set; }
    public Guid? OwnerId { get; set; }
    public Guid? GroupId { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public bool? IsStrict { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(20)] public Dictionary<string, bool>? Modules { get; set; }
    public Guid? ClientId { get; set; }
}

/// <summary>Projects, members, the directory and project groups (rest of services/projects.py).</summary>
public static partial class Projects
{
    /// <summary>Project tabs an admin can switch off (Board, About and Settings are always there).</summary>
    public static readonly string[] Modules =
        ["tasks", "list", "gantt", "calendar", "timesheet", "bugs", "documents", "pages", "dashboard", "meetings"];

    private static readonly string[] PatchFields =
    [
        "name", "description", "sprints_enabled", "story_points_enabled", "done_window_days", "owner_id",
        "group_id", "start_date", "end_date", "is_strict", "modules", "client_id",
    ];

    private static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<double>(out var d) => d != 0,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => true,
    };

    public static Dictionary<string, bool> ModulesOf(Project project)
    {
        var stored = project.Modules ?? [];
        return Modules.ToDictionary(name => name, name => !stored.TryGetPropertyValue(name, out var v) || Truthy(v));
    }

    public static Dictionary<string, object?> ProjectOut(Project project, string? role, IDictionary<string, object?>? extra = null)
    {
        var output = new Dictionary<string, object?>
        {
            ["id"] = project.Id,
            ["key"] = project.Key,
            ["name"] = project.Name,
            ["description"] = project.Description,
            ["is_archived"] = project.IsArchived,
            ["sprints_enabled"] = project.SprintsEnabled,
            ["story_points_enabled"] = project.StoryPointsEnabled,
            ["done_window_days"] = project.DoneWindowDays,
            ["owner_id"] = project.OwnerId,
            ["group_id"] = project.GroupId,
            ["start_date"] = project.StartDate,
            ["end_date"] = project.EndDate,
            ["is_strict"] = project.IsStrict,
            ["modules"] = ModulesOf(project),
            ["template_key"] = project.TemplateKey,
            ["service_desk_enabled"] = project.ServiceDeskEnabled,
            ["role"] = role,
            ["created_at"] = project.CreatedAt,
        };
        foreach (var (k, v) in extra ?? new Dictionary<string, object?>()) output[k] = v;
        return output;
    }

    /// <summary>(leaf tasks, finished leaf tasks) per project, in one query.</summary>
    public static async Task<Dictionary<Guid, (int Total, int Done)>> ProjectProgressAsync(PlanwiseDb db, IEnumerable<Guid> projectIds)
    {
        var wanted = projectIds.Distinct().ToList();
        if (wanted.Count == 0) return [];
        var rows = await (
            from i in db.Issues
            join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
            where wanted.Contains(i.ProjectId) && i.DeletedAt == null
                  && !db.Issues.Any(c => c.ParentTaskId == i.Id && c.DeletedAt == null)
            group s by i.ProjectId into g
            select new { ProjectId = g.Key, Total = g.Count(), Done = g.Count(x => x.Category == "done") }
        ).ToListAsync();
        return rows.ToDictionary(r => r.ProjectId, r => (r.Total, r.Done));
    }

    /// <summary>Owner, group, progress and phase count for a batch of projects, in a few queries.</summary>
    public static async Task<Dictionary<Guid, Dictionary<string, object?>>> DescribeAsync(PlanwiseDb db, IReadOnlyList<Project> projects)
    {
        if (projects.Count == 0) return [];
        var ids = projects.Select(p => p.Id).ToList();
        var owners = await Common.UsersByIdAsync(db, projects.Select(p => p.OwnerId));
        var groupIds = projects.Where(p => p.GroupId != null).Select(p => p.GroupId!.Value).Distinct().ToList();
        var groups = groupIds.Count > 0
            ? await db.ProjectGroups.Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id)
            : [];
        var progress = await ProjectProgressAsync(db, ids);
        var clients = await Clients.ByIdAsync(db, projects.Select(p => p.ClientId));
        var phases = await db.Phases.Where(p => ids.Contains(p.ProjectId))
            .GroupBy(p => p.ProjectId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        var result = new Dictionary<Guid, Dictionary<string, object?>>();
        foreach (var project in projects)
        {
            var (total, done) = progress.GetValueOrDefault(project.Id, (0, 0));
            ProjectGroup? group = project.GroupId is { } gid ? groups.GetValueOrDefault(gid) : null;
            result[project.Id] = new Dictionary<string, object?>
            {
                ["owner"] = project.OwnerId is { } oid ? Common.UserBrief(owners.GetValueOrDefault(oid)) : null,
                ["group"] = group is null ? null : new { id = group.Id, name = group.Name },
                ["client"] = Clients.Brief(project.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null),
                ["task_count"] = total,
                ["done_count"] = done,
                ["percent_complete"] = total > 0 ? (int)Math.Round(100.0 * done / total, MidpointRounding.ToEven) : 0,
                ["phase_count"] = phases.GetValueOrDefault(project.Id, 0),
            };
        }
        return result;
    }

    public static async Task<Dictionary<string, object?>> ProjectDetailAsync(PlanwiseDb db, Project project, string? role) =>
        ProjectOut(project, role, (await DescribeAsync(db, [project]))[project.Id]);

    public static async Task<List<Dictionary<string, object?>>> ListProjectsAsync(PlanwiseDb db, Actor actor, bool includeArchived)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        var query =
            from p in db.Projects
            where visible.Contains(p.Id)
            select new
            {
                Project = p,
                Role = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == actor.UserId).Select(m => m.Role).FirstOrDefault(),
                OpenIssues = (from i in db.Issues
                              join s in db.Statuses on new { Id = i.StatusId, i.ProjectId } equals new { s.Id, s.ProjectId }
                              where i.ProjectId == p.Id && i.DeletedAt == null && s.Category != "done"
                              select i.Id).Count(),
            };
        if (!includeArchived) query = query.Where(r => !r.Project.IsArchived);
        var rows = await query.OrderBy(r => r.Project.IsArchived).ThenBy(r => r.Project.Name.ToLower()).ToListAsync();
        var extras = await DescribeAsync(db, rows.Select(r => r.Project).ToList());
        return rows.Select(r =>
        {
            // keep Python's key order: open_issues comes before the description fields
            var ordered = new Dictionary<string, object?> { ["open_issues"] = r.OpenIssues };
            foreach (var (k, v) in extras[r.Project.Id]) ordered[k] = v;
            return ProjectOut(r.Project, actor.IsAdmin ? "admin" : r.Role, ordered);
        }).ToList();
    }

    public static async Task<Dictionary<string, object?>> UpdateProjectAsync(Ctx ctx, Patch<ProjectPatchIn> patch)
    {
        var project = ctx.P;
        var data = patch.Value;
        if (patch.Has("name")) project.Name = CheckName(data.Name ?? "");
        if (patch.Has("description")) project.Description = Truncate(Text.Clean(data.Description ?? ""), 2000);
        if (patch.Has("done_window_days"))
        {
            if (data.DoneWindowDays is null) throw RequestBody.Invalid("done_window_days", "Input should be a valid integer");
            project.DoneWindowDays = data.DoneWindowDays.Value;
        }
        if (patch.Has("story_points_enabled")) project.StoryPointsEnabled = data.StoryPointsEnabled ?? false;
        if (patch.Has("sprints_enabled"))
        {
            var enabled = data.SprintsEnabled ?? false;
            if (!enabled && await ctx.Db.Sprints.AnyAsync(s => s.ProjectId == project.Id && s.State == "active"))
                throw new AppError("conflict", "Complete the active sprint before turning sprints off.");
            project.SprintsEnabled = enabled;
        }
        if (patch.Has("owner_id")) project.OwnerId = await OwnerAsync(ctx.Db, data.OwnerId);
        if (patch.Has("group_id")) project.GroupId = await GroupAsync(ctx.Db, data.GroupId);
        if (patch.Has("start_date")) project.StartDate = data.StartDate;
        if (patch.Has("end_date")) project.EndDate = data.EndDate;
        CheckProjectDates(project.StartDate, project.EndDate);
        if (patch.Has("is_strict") && data.IsStrict is not null) project.IsStrict = data.IsStrict.Value;
        if (patch.Has("client_id")) project.ClientId = await Clients.CheckAsync(ctx.Db, data.ClientId);
        if (data.Modules is { Count: > 0 } modules)
        {
            var unknown = modules.Keys.Where(k => !Modules.Contains(k)).Order(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0) throw AppError.Field("modules", $"Unknown tab: {unknown[0]}.");
            var merged = (JsonObject)(project.Modules ?? []).DeepClone();
            foreach (var (name, on) in modules) merged[name] = on;
            project.Modules = merged;
        }
        var fields = PatchFields.Where(patch.Has).Order(StringComparer.Ordinal).ToList();
        Common.Audit(ctx.Db, ctx.Actor.UserId, "project.updated", "project", project.Id, ctx.Ip, new { fields });
        await ctx.Db.SaveChangesAsync();
        return await ProjectDetailAsync(ctx.Db, project, ctx.Role);
    }

    public static async Task<Dictionary<string, object?>> SetArchivedAsync(Ctx ctx, bool archived)
    {
        var project = ctx.P;
        project.IsArchived = archived;
        Common.Audit(ctx.Db, ctx.Actor.UserId, archived ? "project.archived" : "project.unarchived", "project", project.Id, ctx.Ip);
        await ctx.Db.SaveChangesAsync();
        return await ProjectDetailAsync(ctx.Db, project, ctx.Role);
    }

    // --- members ------------------------------------------------------------------------
    public static async Task<List<Dictionary<string, object?>>> ListMembersAsync(PlanwiseDb db, Guid projectId)
    {
        var rows = await (from u in db.Users
                          join m in db.ProjectMembers on u.Id equals m.UserId
                          where m.ProjectId == projectId
                          orderby u.DisplayName.ToLower()
                          select new { u, m.Role }).ToListAsync();
        return rows.Select(r => MemberOut(r.u, r.Role)).ToList();
    }

    public static async Task<Dictionary<string, object?>> SetMemberAsync(Ctx ctx, Guid userId, string role)
    {
        var project = ctx.P;
        var user = await ctx.Db.Users.FindAsync(userId);
        if (user is null || !user.IsActive) throw AppError.Field("user_id", "Choose an active Planwise user.");
        if (user.AccountType == "requester")
            throw AppError.Field("user_id", "Portal-only accounts can't join projects.");
        var member = await ctx.Db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == project.Id && m.UserId == userId);
        var previous = member?.Role;
        if (member is null) ctx.Db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = userId, Role = role });
        else member.Role = role;
        Common.Audit(ctx.Db, ctx.Actor.UserId, previous is null ? "member.added" : "member.role_changed", "user", userId, ctx.Ip,
            new Dictionary<string, object?> { ["project"] = project.Key, ["from"] = previous, ["to"] = role });
        await ctx.Db.SaveChangesAsync();
        return MemberOut(user, role);
    }

    public static async Task RemoveMemberAsync(Ctx ctx, Guid userId)
    {
        var project = ctx.P;
        var member = await ctx.Db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == project.Id && m.UserId == userId)
            ?? throw new AppError("not_found", "That person isn't a member of this project.");
        ctx.Db.ProjectMembers.Remove(member);
        Common.Audit(ctx.Db, ctx.Actor.UserId, "member.removed", "user", userId, ctx.Ip,
            new Dictionary<string, object?> { ["project"] = project.Key, ["role"] = member.Role });
        await ctx.Db.SaveChangesAsync();
    }

    /// <summary>
    /// One page of active staff by name, and how many match in all. Portal-only accounts are
    /// left out of the page and of the total: they are never chosen in a people picker. The
    /// total lets a picker say that its list is cut, or fetch the remaining pages.
    /// </summary>
    public static async Task<(List<object> People, int Total)> DirectoryAsync(PlanwiseDb db, string? query, int limit = 50, int offset = 0)
    {
        var users = db.Users.Where(u => u.IsActive && u.AccountType != "requester");
        if (!string.IsNullOrWhiteSpace(query))
        {
            var like = $"%{query.Trim().ToLowerInvariant()}%";
            users = users.Where(u => EF.Functions.Like(u.DisplayName.ToLower(), like) || EF.Functions.Like(u.Email.ToLower(), like));
        }
        var total = await users.CountAsync();
        // The id breaks ties, so people with the same name keep one order from page to page.
        var rows = await users.OrderBy(u => u.DisplayName.ToLower()).ThenBy(u => u.Id).Skip(offset).Take(limit).ToListAsync();
        return (rows.Select(u => (object)new { id = u.Id, display_name = u.DisplayName, email = u.Email }).ToList(), total);
    }

    // --- project groups -------------------------------------------------------------------
    /// <summary>Every group, with how many of the projects the person can see are in it.</summary>
    public static async Task<List<object>> ListGroupsAsync(PlanwiseDb db, Actor actor)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        var counts = await db.Projects.Where(p => visible.Contains(p.Id) && !p.IsArchived && p.GroupId != null)
            .GroupBy(p => p.GroupId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        var groups = await db.ProjectGroups.OrderBy(g => g.Name.ToLower()).ToListAsync();
        return groups.Select(g => (object)new { id = g.Id, name = g.Name, project_count = counts.GetValueOrDefault(g.Id, 0) }).ToList();
    }

    public static async Task<object> CreateGroupAsync(PlanwiseDb db, string name)
    {
        var value = CheckName(name);
        var lowered = value.ToLower();
        if (await db.ProjectGroups.AnyAsync(g => g.Name.ToLower() == lowered))
            throw AppError.Field("name", "There is already a group with that name.");
        var group = new ProjectGroup { Name = value };
        db.ProjectGroups.Add(group);
        await db.SaveChangesAsync();
        return new { id = group.Id, name = group.Name, project_count = 0 };
    }

    /// <summary>Python's <c>value[:n]</c>: the first n code points.</summary>
    internal static string Truncate(string value, int codePoints)
    {
        if (value.Length <= codePoints) return value;
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (count == codePoints) return value[..i];
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            count++;
        }
        return value;
    }
}
