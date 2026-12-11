using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

public sealed class EventIn
{
    [AllowedValues("event", "reminder", ErrorMessage = "Input should be 'event' or 'reminder'")]
    public string Kind { get; set; } = "event";
    [MaxLength(400)] public required string Title { get; set; }
    public required DateOnly OnDate { get; set; }
    public TimeOnly? AtTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    [MaxLength(4000)] public string Note { get; set; } = "";
}

public sealed class EventPatch
{
    [AllowedValues("event", "reminder", null, ErrorMessage = "Input should be 'event' or 'reminder'")]
    public string? Kind { get; set; }
    [MaxLength(400)] public string? Title { get; set; }
    public DateOnly? OnDate { get; set; }
    public TimeOnly? AtTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    [MaxLength(4000)] public string? Note { get; set; }
}

/// <summary>
/// Shared calendar entries (F-03): events and reminders on a project's calendar. Port of
/// app/services/calendar_events.py.
///
/// Only the project's members see them (a global admin who is not a member does not).
/// Members add them; the person who added one, or a project admin, can change or delete it.
/// An entry has a date and, optionally, a start and an end time. A reminder puts a note in
/// the bell (and email, by each person's settings) of every project member when its time
/// comes; one with no time goes out at <see cref="ReminderDefaultTime"/> on its day. Entries
/// do not repeat.
/// </summary>
public static class CalendarEvents
{
    public static readonly TimeOnly ReminderDefaultTime = new(9, 0);
    public const int MaxNote = 2000;
    /// <summary>A reminder whose time passed more than this long ago (the worker was down) is not sent late.</summary>
    public static readonly TimeSpan LateLimit = TimeSpan.FromHours(12);

    private static string Hm(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string WhenLabel(DateOnly onDate, TimeOnly? atTime, TimeOnly? endTime = null)
    {
        var day = onDate.ToString("ddd d MMM", CultureInfo.InvariantCulture);
        if (atTime is null) return $"{day}, all day";
        return $"{day}, {Hm(atTime.Value)}" + (endTime is null ? "" : $"–{Hm(endTime.Value)}");
    }

    private static DateTime? RemindAt(string kind, DateOnly onDate, TimeOnly? atTime, Settings settings) =>
        kind == "reminder" ? settings.LocalToUtc(onDate, atTime ?? ReminderDefaultTime) : null;

    public static Dictionary<string, object?> EventOut(CalendarEvent calendarEvent, Project project, User? author, bool canEdit) => new()
    {
        ["id"] = calendarEvent.Id,
        ["kind"] = calendarEvent.Kind,
        ["title"] = calendarEvent.Title,
        ["on_date"] = calendarEvent.OnDate,
        ["at_time"] = calendarEvent.AtTime is { } at ? Hm(at) : null,
        ["end_time"] = calendarEvent.EndTime is { } end ? Hm(end) : null,
        ["note"] = calendarEvent.Note,
        ["remind_at"] = calendarEvent.RemindAt,
        ["reminded"] = calendarEvent.RemindedAt is not null,
        ["project"] = new { key = project.Key, name = project.Name },
        ["created_by"] = author is null ? null : new { id = author.Id, display_name = author.DisplayName },
        ["can_edit"] = canEdit,
        ["created_at"] = calendarEvent.CreatedAt,
    };

    public static async Task<List<Dictionary<string, object?>>> ListEventsAsync(
        PlanwiseDb db, Actor actor, DateOnly start, DateOnly end, string? projectKey)
    {
        if (end < start || end.DayNumber - start.DayNumber > 62)
            throw AppError.Field("to", "Show at most two months at a time.");
        var mine = db.ProjectMembers.Where(m => m.UserId == actor.UserId);
        var query = from calendarEvent in db.CalendarEvents
                    join project in db.Projects on calendarEvent.ProjectId equals project.Id
                    join user in db.Users on calendarEvent.CreatedBy equals (Guid?)user.Id into authors
                    from author in authors.DefaultIfEmpty()
                    where mine.Select(m => m.ProjectId).Contains(calendarEvent.ProjectId)
                          && calendarEvent.OnDate >= start && calendarEvent.OnDate <= end
                    select new { calendarEvent, project, author };
        if (!string.IsNullOrEmpty(projectKey))
        {
            var key = projectKey.ToUpperInvariant();
            query = query.Where(row => row.project.Key == key);
        }
        else
        {
            // The calendar across projects leaves out archived ones, as it does for tasks.
            query = query.Where(row => !row.project.IsArchived);
        }
        var rows = await query
            .OrderBy(row => row.calendarEvent.OnDate)
            .ThenBy(row => row.calendarEvent.AtTime != null)
            .ThenBy(row => row.calendarEvent.AtTime)
            .ThenBy(row => row.calendarEvent.Title)
            .Take(500)
            .ToListAsync();
        HashSet<Guid> adminOf = [];
        if (!actor.IsAdmin)
            adminOf = (await mine.Where(m => m.Role == "admin").Select(m => m.ProjectId).ToListAsync()).ToHashSet();
        var memberOf = (await mine.Where(m => m.Role != "viewer").Select(m => m.ProjectId).ToListAsync()).ToHashSet();

        bool CanEdit(CalendarEvent calendarEvent, Project project)
        {
            if (project.IsArchived) return false;
            if (actor.IsAdmin || adminOf.Contains(project.Id)) return true;
            return calendarEvent.CreatedBy == actor.UserId && memberOf.Contains(project.Id);
        }

        return rows.Select(row => EventOut(row.calendarEvent, row.project, row.author, CanEdit(row.calendarEvent, row.project))).ToList();
    }

    private static string CleanTitle(string? title)
    {
        var cleaned = Text.CleanLine(title ?? "");
        if (cleaned.Length == 0) throw AppError.Field("title", "Give it a title.");
        if (Text.CodePoints(cleaned) > 200) throw AppError.Field("title", "The title is too long (200 characters at most).");
        return cleaned;
    }

    private static string CleanNote(string? note)
    {
        var cleaned = Text.Clean(note ?? "").Strip();
        if (Text.CodePoints(cleaned) > MaxNote) throw AppError.Field("note", $"The note is too long ({MaxNote} characters at most).");
        return cleaned;
    }

    private static void CheckTimes(CalendarEvent calendarEvent)
    {
        if (calendarEvent.AtTime is null) calendarEvent.EndTime = null; // all day
        else if (calendarEvent.EndTime is not null && calendarEvent.EndTime <= calendarEvent.AtTime)
            throw AppError.Field("end_time", "The end time must be after the start time.");
    }

    private static void ApplyReminder(CalendarEvent calendarEvent, Settings settings)
    {
        calendarEvent.RemindAt = RemindAt(calendarEvent.Kind, calendarEvent.OnDate, calendarEvent.AtTime, settings);
        // A time already past is not reminded about; a new time in the future is.
        var now = DateTime.UtcNow;
        calendarEvent.RemindedAt = calendarEvent.RemindAt is not null && calendarEvent.RemindAt <= now ? now : null;
    }

    /// <param name="reminderSet">
    /// The reminder time was worked out in this request: it is then written in the server's
    /// time zone (09:00:00+05:45), as the Python API answered a create or a change of timing;
    /// every later read gives the same moment in UTC.
    /// </param>
    private static async Task<Dictionary<string, object?>> OutAsync(Ctx ctx, CalendarEvent calendarEvent, bool reminderSet)
    {
        var author = calendarEvent.CreatedBy is { } id ? await ctx.Db.Users.FindAsync(id) : null;
        var result = EventOut(calendarEvent, ctx.P, author, true);
        if (reminderSet && calendarEvent.RemindAt is { } at)
        {
            var local = TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)), ctx.Settings.TimeZone);
            var whole = local.Ticks % TimeSpan.TicksPerSecond < TimeSpan.TicksPerMicrosecond;
            result["remind_at"] = local.ToString(whole ? "yyyy-MM-dd'T'HH:mm:sszzz" : "yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);
        }
        return result;
    }

    public static async Task<Dictionary<string, object?>> CreateEventAsync(Ctx ctx, EventIn body)
    {
        var calendarEvent = new CalendarEvent
        {
            ProjectId = ctx.P.Id,
            Kind = body.Kind,
            Title = CleanTitle(body.Title),
            Note = CleanNote(body.Note),
            OnDate = body.OnDate,
            AtTime = body.AtTime,
            EndTime = body.EndTime,
            CreatedBy = ctx.Actor.UserId,
        };
        CheckTimes(calendarEvent);
        ApplyReminder(calendarEvent, ctx.Settings);
        ctx.Db.CalendarEvents.Add(calendarEvent);
        await ctx.Db.SaveChangesAsync();
        return await OutAsync(ctx, calendarEvent, reminderSet: true);
    }

    private static CalendarEvent Editable(Ctx ctx)
    {
        var calendarEvent = ctx.Res<CalendarEvent>();
        if (calendarEvent.CreatedBy != ctx.Actor.UserId && !ctx.IsProjectAdmin)
            throw new AppError("forbidden", "Only the person who added this, or a project admin, can change it.");
        return calendarEvent;
    }

    public static async Task<Dictionary<string, object?>> UpdateEventAsync(Ctx ctx, Patch<EventPatch> patch)
    {
        var calendarEvent = Editable(ctx);
        var body = patch.Value;
        // Kind, title, date and note can't be cleared: a null for one of them is left out.
        var hasKind = patch.Has("kind") && body.Kind is not null;
        var hasTitle = patch.Has("title") && body.Title is not null;
        var hasDate = patch.Has("on_date") && body.OnDate is not null;
        var hasNote = patch.Has("note") && body.Note is not null;
        var title = hasTitle ? CleanTitle(body.Title) : null;
        var note = hasNote ? CleanNote(body.Note) : null;
        if (hasKind) calendarEvent.Kind = body.Kind!;
        if (title is not null) calendarEvent.Title = title;
        if (hasDate) calendarEvent.OnDate = body.OnDate!.Value;
        if (patch.Has("at_time")) calendarEvent.AtTime = body.AtTime;
        if (patch.Has("end_time")) calendarEvent.EndTime = body.EndTime;
        if (note is not null) calendarEvent.Note = note;
        CheckTimes(calendarEvent);
        var timing = hasKind || hasDate || patch.Has("at_time");
        if (timing) ApplyReminder(calendarEvent, ctx.Settings);
        await ctx.Db.SaveChangesAsync();
        return await OutAsync(ctx, calendarEvent, reminderSet: timing);
    }

    public static async Task DeleteEventAsync(Ctx ctx)
    {
        ctx.Db.CalendarEvents.Remove(Editable(ctx));
        await ctx.Db.SaveChangesAsync();
    }

    /// <summary>Worker: reminders whose time has come, to every member of their project, once each.</summary>
    public static async Task<JsonObject> SendRemindersAsync(PlanwiseDb db, Settings settings)
    {
        var now = DateTime.UtcNow;
        var oldest = now - LateLimit;
        var due = await db.CalendarEvents.FromSql($"""
            SELECT e.* FROM calendar_events e
              JOIN projects p ON p.id = e.project_id
             WHERE e.remind_at <= {now} AND e.remind_at > {oldest}
               AND e.reminded_at IS NULL AND p.is_archived IS FALSE
               FOR UPDATE OF e SKIP LOCKED
            """).ToListAsync();
        var sent = 0;
        foreach (var calendarEvent in due)
        {
            var project = await db.Projects.SingleAsync(p => p.Id == calendarEvent.ProjectId);
            var members = await db.ProjectMembers.Where(m => m.ProjectId == project.Id)
                .Select(m => (Guid?)m.UserId).ToListAsync();
            sent += await Notify.SendAsync(db, settings, "calendar_reminder", members, null, project.Id, null,
                new JsonObject
                {
                    ["project_key"] = project.Key,
                    ["project_name"] = project.Name,
                    ["title"] = calendarEvent.Title,
                    ["when"] = WhenLabel(calendarEvent.OnDate, calendarEvent.AtTime, calendarEvent.EndTime),
                    ["on_date"] = calendarEvent.OnDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                },
                dedupeKey: $"calendar:{calendarEvent.Id}:{calendarEvent.RemindAt!.Value.ToString("yyyyMMdd'T'HHmm", CultureInfo.InvariantCulture)}");
            calendarEvent.RemindedAt = now;
        }
        await db.SaveChangesAsync();
        return new JsonObject { ["reminders"] = due.Count, ["notifications"] = sent };
    }
}
