using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>Phase and task list inserts shared by planning, project templates and the demo seed.</summary>
public static partial class Planning
{
    internal static string CheckName(string? value, string what)
    {
        var name = Text.CleanLine(value ?? "");
        if (name.Length == 0) throw AppError.Field("name", $"Give the {what} a name.");
        return name.Length > 120 ? name[..120] : name;
    }

    internal static void CheckDates(DateOnly? start, DateOnly? end)
    {
        if (start is not null && end is not null && end < start)
            throw AppError.Field("end_date", "The end date must be on or after the start date.");
    }

    public static async Task<Phase> InsertPhaseAsync(PlanwiseDb db, Guid projectId, string name, Guid? ownerId = null, DateOnly? startDate = null, DateOnly? endDate = null)
    {
        CheckDates(startDate, endDate);
        var highest = await db.Phases.Where(p => p.ProjectId == projectId).MaxAsync(p => (int?)p.Position);
        var phase = new Phase
        {
            ProjectId = projectId,
            Name = CheckName(name, "phase"),
            OwnerId = ownerId,
            StartDate = startDate,
            EndDate = endDate,
            Position = highest is null ? 0 : highest.Value + 1,
        };
        db.Phases.Add(phase);
        await db.SaveChangesAsync();
        return phase;
    }

    public static async Task<TaskList> InsertTaskListAsync(PlanwiseDb db, Guid projectId, string name, Guid? phaseId = null)
    {
        var highest = await db.TaskLists.Where(t => t.ProjectId == projectId).MaxAsync(t => (int?)t.Position);
        var taskList = new TaskList
        {
            ProjectId = projectId,
            Name = CheckName(name, "task list"),
            PhaseId = phaseId,
            Position = highest is null ? 0 : highest.Value + 1,
        };
        db.TaskLists.Add(taskList);
        await db.SaveChangesAsync();
        return taskList;
    }
}
