using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>Small helpers shared by services (services/common.py).</summary>
public static partial class Common
{
    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]+\.[^@\s]{2,}$")]
    private static partial Regex EmailRe();

    public static DateTime UtcNow() => DateTime.UtcNow;

    public static AppError FieldError(string field, string problem) => AppError.Field(field, problem);

    public static string CheckEmail(string email)
    {
        email = email.Trim();
        if (!EmailRe().IsMatch(email) || email.Length > 254)
            throw FieldError("email", "Enter an email address like name@example.com.");
        return email;
    }

    public static Task<User?> FindUserByEmailAsync(PlanwiseDb db, string email)
    {
        var lowered = email.Trim().ToLower();
        return db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == lowered);
    }

    /// <summary>{id, display_name, is_active}, or null.</summary>
    public static object? UserBrief(User? user) => user is null
        ? null
        : new { id = user.Id, display_name = user.DisplayName, is_active = user.IsActive };

    public static async Task<Dictionary<Guid, User>> UsersByIdAsync(PlanwiseDb db, IEnumerable<Guid?> ids)
    {
        var wanted = ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await db.Users.Where(u => wanted.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
    }

    public static Task<Dictionary<Guid, User>> UsersByIdAsync(PlanwiseDb db, IEnumerable<Guid> ids) =>
        UsersByIdAsync(db, ids.Select(i => (Guid?)i));

    public static void Audit(
        PlanwiseDb db,
        Guid? actorId,
        string action,
        string? targetType = null,
        Guid? targetId = null,
        IPAddress? ip = null,
        object? details = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Ip = ip,
            Details = details is null ? new JsonObject() : Json.ToObject(details),
        });
    }

    /// <summary>Local midnight today, as UTC (for "since today" queries).</summary>
    public static DateTime LocalMidnightUtc(Config.Settings settings, DateTime? utcNow = null)
    {
        var local = settings.ToLocal(utcNow ?? DateTime.UtcNow).Date;
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), settings.TimeZone);
    }
}
