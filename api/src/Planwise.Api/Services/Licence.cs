using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

/// <summary>
/// The Planwise licence, fixed in the code: the period it may be used in and how many people.
/// Port of app/licence.py.
///
/// Planwise works normally from <see cref="Start"/> until the end of the day before
/// <see cref="End"/>, in Planwise's time zone. From <see cref="End"/> on it is read-only:
/// everyone can still sign in, see their work and export reports, but nothing can be created
/// or changed (see <see cref="WriteAllowed"/> for the few actions that stay open so people can
/// still get in). No data is removed.
///
/// At most <see cref="MaxUsers"/> people can have an active staff account. Open staff invites
/// count too, so an admin cannot invite past the cap; deactivating someone frees their place.
/// Help desk requesters (portal-only accounts for the people who raise tickets) don't count.
///
/// Changing any of these needs a new release of Planwise.
/// </summary>
public static class Licence
{
    public static readonly DateOnly Start = new(2026, 1, 1);
    public static readonly DateOnly End = new(2027, 1, 1); // the first day Planwise is read-only
    public const int MaxUsers = 40;
    public const int WarnDays = 30;

    // Writes that stay open after the licence ends, so people can still sign in and out, set a
    // new password, and mark notifications read. Paths are under /api/v1.
    private static readonly string[] ReadOnlyAllowed =
    [
        "/auth/login",
        "/auth/logout",
        "/auth/activity",
        "/auth/password",
        "/auth/password-reset/request",
        "/auth/password-reset/complete",
        "/auth/invites/inspect",
        "/notifications/",
    ];
    private static readonly string[] ReadOnlyAllowedEndings = ["/clear-lock", "/reset-link"]; // admins helping people get in

    /// <summary>Today in Planwise's time zone. Tests (PLANWISE_ENV=test only) may set the day.</summary>
    public static DateOnly Today(Settings settings) =>
        settings.LicenceTestDate ?? DateOnly.FromDateTime(settings.ToLocal(Common.UtcNow()));

    public static bool Expired(Settings settings)
    {
        var today = Today(settings);
        return today < Start || today >= End;
    }

    /// <summary>May this write go through once the licence has ended? <paramref name="path"/> is under /api/v1.</summary>
    public static bool WriteAllowed(string path) =>
        ReadOnlyAllowed.Any(p => path.StartsWith(p, StringComparison.Ordinal))
        || ReadOnlyAllowedEndings.Any(p => path.EndsWith(p, StringComparison.Ordinal));

    public static Task<int> ActiveUsersAsync(PlanwiseDb db) =>
        db.Users.CountAsync(u => u.IsActive && u.AccountType == "staff");

    public static Task<int> OpenInvitesAsync(PlanwiseDb db)
    {
        var now = Common.UtcNow();
        return db.Invites.CountAsync(i =>
            i.AccountType == "staff" && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now);
    }

    /// <summary>What the app shows about the licence: dates, days left, and places used.</summary>
    public static async Task<Dictionary<string, object?>> StateAsync(PlanwiseDb db, Settings settings)
    {
        var today = Today(settings);
        var daysLeft = End.DayNumber - today.DayNumber;
        var users = await ActiveUsersAsync(db);
        var invites = await OpenInvitesAsync(db);
        return new Dictionary<string, object?>
        {
            ["start"] = Start,
            ["end"] = End,
            ["days_left"] = Math.Max(0, daysLeft),
            ["expired"] = today < Start || today >= End,
            ["ending_soon"] = daysLeft > 0 && daysLeft <= WarnDays,
            ["max_users"] = MaxUsers,
            ["users"] = users,
            ["open_invites"] = invites,
            ["places_left"] = Math.Max(0, MaxUsers - users - invites),
        };
    }
}
