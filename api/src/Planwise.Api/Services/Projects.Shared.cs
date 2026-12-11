using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// Projects and their members (architecture.md 4.1, A4, A5): the helpers other services use.
/// The rest of services/projects.py lives in Projects.cs.
/// </summary>
public static partial class Projects
{
    public static readonly (string Name, string Category)[] DefaultStatuses =
        [("To Do", "todo"), ("In Progress", "in_progress"), ("Done", "done")];

    [GeneratedRegex("^[A-Z][A-Z0-9]{1,9}$")]
    private static partial Regex KeyRe();

    public static string CheckName(string name, string field = "name", int maxLength = 80)
    {
        var value = Text.CleanLine(name);
        if (value.Length == 0) throw AppError.Field(field, "Enter a name.");
        if (Text.CodePoints(value) > maxLength) throw AppError.Field(field, $"Use at most {maxLength} characters.");
        return value;
    }

    public static void CheckProjectDates(DateOnly? start, DateOnly? end)
    {
        if (start is not null && end is not null && end < start)
            throw AppError.Field("end_date", "The end date must be on or after the start date.");
    }

    private static async Task<Guid?> OwnerAsync(PlanwiseDb db, Guid? userId)
    {
        if (userId is null) return null;
        var user = await db.Users.FindAsync(userId.Value);
        if (user is null || !user.IsActive || user.AccountType == "requester") throw AppError.Field("owner_id", "Choose an active Planwise user.");
        return user.Id;
    }

    private static async Task<Guid?> GroupAsync(PlanwiseDb db, Guid? groupId)
    {
        if (groupId is not null && await db.ProjectGroups.FindAsync(groupId.Value) is null)
            throw AppError.Field("group_id", "Choose a project group from the list.");
        return groupId;
    }

    public static async Task<Project> CreateProjectAsync(
        PlanwiseDb db,
        Guid? actorId,
        string key,
        string name,
        string description = "",
        IPAddress? ip = null,
        Guid? ownerId = null,
        Guid? groupId = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        bool isStrict = false,
        string? templateKey = null)
    {
        key = key.Trim().ToUpperInvariant();
        if (!KeyRe().IsMatch(key))
            throw AppError.Field("key", "Use 2 to 10 capital letters or digits, starting with a letter (for example MKT).");
        if (await db.Projects.AnyAsync(p => p.Key == key))
            throw new AppError("conflict", $"A project with the key {key} already exists.");
        var cleanedDescription = Text.Clean(description);
        var project = new Project
        {
            Key = key,
            Name = CheckName(name),
            Description = cleanedDescription.Length > 2000 ? cleanedDescription[..2000] : cleanedDescription,
            CreatedBy = actorId,
            OwnerId = await OwnerAsync(db, ownerId) ?? actorId,
            GroupId = await GroupAsync(db, groupId),
            StartDate = startDate,
            EndDate = endDate,
            IsStrict = isStrict,
            TemplateKey = templateKey,
        };
        CheckProjectDates(startDate, endDate);
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        for (var position = 0; position < DefaultStatuses.Length; position++)
        {
            var (statusName, category) = DefaultStatuses[position];
            db.Statuses.Add(new Status { ProjectId = project.Id, Name = statusName, Category = category, Position = position });
        }
        if (actorId is not null)
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = actorId.Value, Role = "admin" });
        if (project.OwnerId is not null && project.OwnerId != actorId)
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = project.OwnerId.Value, Role = "admin" });
        Common.Audit(db, actorId, "project.created", "project", project.Id, ip, new { key });
        await db.SaveChangesAsync();
        return project;
    }

    public static Dictionary<string, object?> MemberOut(User user, string role) => new()
    {
        ["user"] = new
        {
            id = user.Id,
            display_name = user.DisplayName,
            email = user.Email,
            is_active = user.IsActive,
            is_admin = user.IsAdmin,
        },
        ["role"] = role,
    };

    /// <summary>An active member of the project (global admins are not members unless added).</summary>
    public static Task<bool> IsMemberAsync(PlanwiseDb db, Guid projectId, Guid userId) =>
        (from m in db.ProjectMembers
         join u in db.Users on m.UserId equals u.Id
         where m.ProjectId == projectId && m.UserId == userId && u.IsActive
         select m.UserId).AnyAsync();

    /// <summary>Add people who are not yet members; existing members keep their role.</summary>
    public static async Task<int> AddMembersAsync(PlanwiseDb db, Guid projectId, IEnumerable<Guid> userIds, string role)
    {
        var added = 0;
        foreach (var userId in userIds.Distinct())
        {
            if (await db.ProjectMembers.FindAsync(projectId, userId) is null)
            {
                db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = userId, Role = role });
                added++;
            }
        }
        await db.SaveChangesAsync();
        return added;
    }

    public static void Touch(Project project) => project.UpdatedAt = DateTime.UtcNow;
}
