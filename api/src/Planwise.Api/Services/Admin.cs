using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>Global admin: people, the status page (architecture.md 9.6) and the audit trail. Port of services/admin.py.</summary>
public static partial class Admin
{
    public const string Docs = "docs/ops.md";

    // --- people ---------------------------------------------------------------------------
    public static async Task<Dictionary<string, object?>> ListUsersAsync(PlanwiseDb db, RateLimiter limiter)
    {
        var projectCounts = await db.ProjectMembers.GroupBy(m => m.UserId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var rows = await db.Users.OrderByDescending(u => u.IsActive).ThenBy(u => u.DisplayName.ToLower()).ToListAsync();
        var invites = await db.Invites.Where(i => i.AcceptedAt == null && i.RevokedAt == null)
            .OrderByDescending(i => i.CreatedAt).Take(200).ToListAsync();
        var clients = await Clients.ByIdAsync(db, rows.Select(u => u.ClientId).Concat(invites.Select(i => i.ClientId)));
        // One round trip for every person's lock, not one each.
        var locked = await limiter.LockedEmailsAsync(rows.Select(u => u.Email));
        var users = new List<Dictionary<string, object?>>();
        foreach (var u in rows)
        {
            users.Add(new Dictionary<string, object?>
            {
                ["id"] = u.Id,
                ["email"] = u.Email,
                ["display_name"] = u.DisplayName,
                ["is_admin"] = u.IsAdmin,
                ["is_active"] = u.IsActive,
                ["account_type"] = u.AccountType,
                ["client"] = Clients.Brief(u.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null),
                ["ai_access"] = u.AiAccess,
                ["last_login_at"] = u.LastLoginAt,
                ["created_at"] = u.CreatedAt,
                ["deactivated_at"] = u.DeactivatedAt,
                ["projects"] = projectCounts.GetValueOrDefault(u.Id),
                ["sign_in_locked"] = locked.Contains(u.Email.Trim().ToLowerInvariant()),
            });
        }
        var projects = await db.Projects.ToDictionaryAsync(p => p.Id);
        var inviteRows = invites
            .Select(i => Auth.InviteOut(i, i.ProjectId is { } pid ? projects.GetValueOrDefault(pid) : null,
                i.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null))
            .ToList();
        return new Dictionary<string, object?> { ["users"] = users, ["invites"] = inviteRows };
    }

    public sealed class UserPatch
    {
        [System.ComponentModel.DataAnnotations.MaxLength(80)] public string? DisplayName { get; set; }
        public bool? IsAdmin { get; set; }
        public bool? IsActive { get; set; }
        public bool? AiAccess { get; set; }
        [System.ComponentModel.DataAnnotations.RegularExpression("^(staff|requester)$")] public string? AccountType { get; set; }
        public Guid? ClientId { get; set; }
    }

    public static async Task<Dictionary<string, object?>> UpdateUserAsync(
        PlanwiseDb db, Actor actor, Guid userId, Patch<UserPatch> patch, System.Net.IPAddress? ip)
    {
        var changes = patch.Value;
        var user = await db.Users.FindAsync(userId) ?? throw new AppError("not_found", "We can't find that person.");
        var toRequester = patch.Has("account_type") && changes.AccountType == "requester";
        if (user.Id == actor.UserId &&
            ((patch.Has("is_active") && changes.IsActive == false) ||
             (patch.Has("is_admin") && changes.IsAdmin == false) ||
             (toRequester && user.AccountType != "requester")))
        {
            throw new AppError("conflict", "You can't remove your own admin rights or deactivate yourself. Ask another admin.");
        }
        if (patch.Has("account_type") && changes.AccountType is null)
            throw Common.FieldError("account_type", "Choose a staff or requester account.");
        var finalType = patch.Has("account_type") ? changes.AccountType! : user.AccountType;
        // The licence caps active staff accounts: reactivating someone, or turning a requester
        // into staff, needs a free place.
        var finalActive = patch.Has("is_active") && changes.IsActive is { } nextActive ? nextActive : user.IsActive;
        var takesPlace = finalActive && finalType == "staff";
        var tookPlace = user.IsActive && user.AccountType == "staff";
        if (takesPlace && !tookPlace && await Licence.ActiveUsersAsync(db) >= Licence.MaxUsers)
            throw new AppError("user_limit");
        if (finalType == "requester" && patch.Has("is_admin") && changes.IsAdmin == true)
            throw Common.FieldError("is_admin", "A requester account can't be an admin. Make it a staff account first.");

        if (patch.Has("display_name"))
        {
            var name = Text.CleanLine(changes.DisplayName ?? "");
            if (name.Length == 0) throw Common.FieldError("display_name", "Enter a name.");
            user.DisplayName = name.Length > 80 ? name[..80] : name;
        }
        if (patch.Has("account_type") && finalType != user.AccountType)
        {
            var previous = user.AccountType;
            user.AccountType = finalType;
            var removed = 0;
            if (finalType == "requester")
            {
                // A requester only uses the help portal: no project memberships, no admin rights.
                removed = await db.ProjectMembers.Where(m => m.UserId == user.Id).ExecuteDeleteAsync();
                if (user.IsAdmin)
                {
                    user.IsAdmin = false;
                    Common.Audit(db, actor.UserId, "user.admin_removed", "user", user.Id, ip);
                }
                if (user.AiAccess)
                {
                    user.AiAccess = false;
                    Common.Audit(db, actor.UserId, "user.ai_access_removed", "user", user.Id, ip);
                }
            }
            Common.Audit(db, actor.UserId, "user.account_type_changed", "user", user.Id, ip,
                new Dictionary<string, object?> { ["from"] = previous, ["to"] = finalType, ["memberships_removed"] = removed });
        }
        if (patch.Has("is_admin") && changes.IsAdmin is { } isAdmin && isAdmin != user.IsAdmin)
        {
            user.IsAdmin = isAdmin;
            Common.Audit(db, actor.UserId, user.IsAdmin ? "user.admin_granted" : "user.admin_removed", "user", user.Id, ip);
        }
        if (patch.Has("ai_access") && (changes.AiAccess ?? false) != user.AiAccess)
        {
            if (changes.AiAccess == true && finalType == "requester")
                throw Common.FieldError("ai_access", "A requester account only uses the help portal. Make it a staff account first.");
            user.AiAccess = changes.AiAccess ?? false;
            Common.Audit(db, actor.UserId, user.AiAccess ? "user.ai_access_granted" : "user.ai_access_removed", "user", user.Id, ip);
        }
        if (patch.Has("is_active") && changes.IsActive is { } isActive && isActive != user.IsActive)
        {
            user.IsActive = isActive;
            user.DeactivatedAt = user.IsActive ? null : Common.UtcNow();
            if (!user.IsActive) await Auth.RevokeSessionsAsync(db, user.Id, "deactivated");
            Common.Audit(db, actor.UserId, user.IsActive ? "user.reactivated" : "user.deactivated", "user", user.Id, ip);
        }
        if (patch.Has("client_id"))
        {
            var clientId = await Clients.CheckAsync(db, changes.ClientId);
            if (clientId != user.ClientId)
            {
                Common.Audit(db, actor.UserId, "user.client_changed", "user", user.Id, ip,
                    new Dictionary<string, object?> { ["from"] = user.ClientId, ["to"] = clientId });
                user.ClientId = clientId;
            }
        }
        await db.SaveChangesAsync();
        return new Dictionary<string, object?>
        {
            ["id"] = user.Id,
            ["email"] = user.Email,
            ["display_name"] = user.DisplayName,
            ["is_admin"] = user.IsAdmin,
            ["is_active"] = user.IsActive,
            ["account_type"] = user.AccountType,
            ["client"] = await Clients.BriefAsync(db, user.ClientId),
            ["ai_access"] = user.AiAccess,
        };
    }

    public static async Task<List<Dictionary<string, object?>>> AuditLogAsync(PlanwiseDb db, int limit = 200)
    {
        var names = await db.Users.ToDictionaryAsync(u => u.Id, u => u.DisplayName);
        var events = await db.AuditEvents.OrderByDescending(e => e.CreatedAt).Take(limit).ToListAsync();
        return events.Select(e => new Dictionary<string, object?>
        {
            ["id"] = e.Id,
            ["created_at"] = e.CreatedAt,
            ["actor"] = e.ActorId is { } a ? names.GetValueOrDefault(a) : "Planwise",
            ["action"] = e.Action,
            ["target_type"] = e.TargetType,
            ["target_id"] = e.TargetId,
            ["details"] = e.Details,
        }).ToList();
    }

    // --- status page --------------------------------------------------------------------------
    private static Dictionary<string, object?> Check(string key, string title, string level, string summary, string fix,
        Dictionary<string, object?>? data = null) => new()
    {
        ["key"] = key,
        ["title"] = title,
        ["level"] = level,
        ["summary"] = summary,
        ["fix"] = fix,
        ["data"] = data ?? [],
    };

    private static Task<JobRun?> LatestAsync(PlanwiseDb db, string job) =>
        db.JobRuns.Where(r => r.Job == job).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync();

    private static Task<JobRun?> LastGoodBackupAsync(PlanwiseDb db) =>
        db.JobRuns.Where(r => r.Job == "backup" && r.Status == "ok")
            .OrderByDescending(r => r.FinishedAt == null).ThenByDescending(r => r.FinishedAt).FirstOrDefaultAsync();

    public static string Ago(DateTime moment, DateTime now)
    {
        var seconds = (long)Math.Floor((now - moment).TotalSeconds);
        if (seconds < 120) return $"{seconds} seconds ago";
        if (seconds < 7200) return $"{FloorDiv(seconds, 60)} minutes ago";
        if (seconds < 172800) return $"{FloorDiv(seconds, 3600)} hours ago";
        return $"{FloorDiv(seconds, 86400)} days ago";
    }

    private static long FloorDiv(long a, long b) => (long)Math.Floor((double)a / b);

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Python's timedelta.days: whole days, rounded down.</summary>
    private static int Days(TimeSpan span) => (int)Math.Floor(span.TotalDays);

    public static async Task<Dictionary<string, object?>> BackupCheckAsync(PlanwiseDb db, DateTime now)
    {
        const string title = "Backups";
        var last = await LatestAsync(db, "backup");
        var good = await LastGoodBackupAsync(db);
        var fix = $"See 'Backups' in {Docs}: check `docker compose logs backup`.";
        if (good?.FinishedAt is not { } finished)
        {
            var lvl = last is not null && last.Status == "failed" ? "critical" : "warn";
            return Check("backups", title, lvl, "No verified backup yet.", fix);
        }
        var age = now - finished;
        var detail = good.Detail ?? [];
        var level = "ok";
        var summary = $"Last verified backup {Ago(finished, now)}.";
        if (last is not null && last.Status == "failed" && last.StartedAt > finished)
        {
            var error = last.Error ?? "";
            level = "critical";
            summary = $"The last backup failed: {(error.Length > 200 ? error[..200] : error)}";
        }
        else if (age > TimeSpan.FromHours(50)) level = "critical";
        else if (age > TimeSpan.FromHours(26)) level = "warn";
        var offsite = Str(detail, "offsite");
        if (offsite == "not_configured" && level == "ok")
        {
            level = "warn";
            summary += " Off-site copies (GitHub) are not set up.";
        }
        var expiry = Str(detail, "token_expires") ?? "";
        int? daysLeft = null;
        if (expiry.Length > 0)
        {
            var normalised = expiry.Replace(" UTC", "+00:00").Replace("Z", "+00:00");
            if (DateTimeOffset.TryParse(normalised, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires))
                daysLeft = Days(expires.UtcDateTime - now);
        }
        if (daysLeft is { } left && left < 14 && level == "ok")
        {
            level = "warn";
            summary += $" The GitHub backup token expires in {left} days.";
        }
        return Check("backups", title, level, summary, fix, new Dictionary<string, object?>
        {
            ["last_ok"] = finished,
            ["offsite"] = offsite,
            ["token_days_left"] = daysLeft,
            ["tls"] = detail["tls"]?.DeepClone(),
        });
    }

    public static async Task<Dictionary<string, object?>> WorkerCheckAsync(PlanwiseDb db, DateTime now)
    {
        var beat = await db.JobRuns.Where(r => r.Job == "worker" && r.PeriodKey == "heartbeat")
            .Select(r => r.FinishedAt).FirstOrDefaultAsync();
        var fix = $"See 'Worker' in {Docs}: run `docker compose restart worker`.";
        if (beat is not { } last) return Check("worker", "Background worker", "warn", "The worker has not run yet.", fix);
        var age = now - last;
        var level = age < TimeSpan.FromMinutes(5) ? "ok" : age < TimeSpan.FromMinutes(15) ? "warn" : "critical";
        return Check("worker", "Background worker", level, $"Last ran {Ago(last, now)}.", fix,
            new Dictionary<string, object?> { ["last_tick"] = last });
    }

    public static async Task<Dictionary<string, object?>> DiskCheckAsync(PlanwiseDb db, Settings settings)
    {
        var fix = $"See 'Disk space' in {Docs}.";
        long total, free, used;
        try
        {
            if (!Directory.Exists(settings.AttachmentsDir)) throw new IOException("missing");
            var drive = new DriveInfo(Path.GetFullPath(settings.AttachmentsDir));
            total = drive.TotalSize;
            free = drive.AvailableFreeSpace;
            used = total - drive.TotalFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Check("disk", "Disk space", "warn", "Couldn't read disk usage.", fix);
        }
        var ratio = total > 0 ? (double)used / total : 0;
        var level = ratio < 0.8 ? "ok" : ratio < 0.9 ? "warn" : "critical";
        var attachments = await db.Attachments.Where(a => a.State != "deleted").SumAsync(a => (long?)a.SizeBytes) ?? 0;
        var database = await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").FirstAsync();
        const double gib = 1024d * 1024 * 1024;
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"{Math.Round(ratio * 100, MidpointRounding.ToEven):0}% used, {free / gib:0.0} GB free.");
        return Check("disk", "Disk space", level, summary, fix, new Dictionary<string, object?>
        {
            ["total"] = total,
            ["free"] = free,
            ["attachments_bytes"] = attachments,
            ["database_bytes"] = database,
        });
    }

    public static async Task<Dictionary<string, object?>> EmailCheckAsync(PlanwiseDb db, Settings settings)
    {
        var fix = $"See 'Email' in {Docs}.";
        if (!settings.SmtpConfigured)
        {
            return Check("email", "Email", "ok",
                "Email is not set up (optional). People see notifications in Planwise only.", fix,
                new Dictionary<string, object?> { ["configured"] = false });
        }
        var pending = await db.Notifications.CountAsync(n => n.EmailState == "pending");
        var lastSent = await db.Notifications.MaxAsync(n => n.SentAt);
        var run = await LatestAsync(db, "email_health");
        var level = "ok";
        var summary = $"Email is set up. {pending} waiting to send.";
        string? error = null;
        if (run is not null && run.Status == "failed")
        {
            level = "critical";
            error = run.Error;
            var text = run.Error ?? "";
            summary = $"Email isn't sending: {(text.Length > 200 ? text[..200] : text)}";
        }
        else if (pending > 100)
        {
            level = "warn";
        }
        return Check("email", "Email", level, summary, fix, new Dictionary<string, object?>
        {
            ["configured"] = true,
            ["pending"] = pending,
            ["last_sent"] = lastSent,
            ["last_error"] = error,
        });
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Parses openssl's "notAfter" form, e.g. "Dec  1 00:00:00 2099 GMT".</summary>
    public static DateTime? ParseCertificateDate(string value)
    {
        var parts = Spaces().Split(value.Trim());
        if (parts.Length != 5) return null;
        var text = string.Join(' ', parts[..4]);
        return DateTime.TryParseExact(text, "MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
    }

    public static async Task<Dictionary<string, object?>> TlsCheckAsync(PlanwiseDb db, DateTime now)
    {
        var fix = $"See 'HTTPS certificate' in {Docs}.";
        var good = await LastGoodBackupAsync(db);
        var tls = good?.Detail?["tls"] as JsonObject;
        var notAfterText = Str(tls, "not_after");
        if (string.IsNullOrEmpty(notAfterText))
            return Check("tls", "HTTPS certificate", "ok", "Certificate details appear after the first backup.", fix);
        if (ParseCertificateDate(notAfterText) is not { } notAfter)
            return Check("tls", "HTTPS certificate", "warn", "Couldn't read the certificate date.", fix);
        var days = Days(notAfter - now);
        var level = days > 14 ? "ok" : days > 3 ? "warn" : "critical";
        return Check("tls", "HTTPS certificate", level, $"Valid for {days} more days.", fix, new Dictionary<string, object?>
        {
            ["not_after"] = notAfter,
            ["root_fingerprint"] = Str(tls, "root_fingerprint"),
        });
    }

    private static string Day(DateOnly d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The licence fixed in Services/Licence.cs: its end date and the places used.</summary>
    public static async Task<Dictionary<string, object?>> LicenceCheckAsync(PlanwiseDb db, Settings settings)
    {
        var info = await Licence.StateAsync(db, settings);
        var users = (int)info["users"]!;
        var invites = (int)info["open_invites"]!;
        var places = $"{users} of {Licence.MaxUsers} people have an account" + (invites > 0 ? $" and {invites} invites are open." : ".");
        var renew = $"See 'Licence' in {Docs}: ask Wisp-tech for a release with new dates.";
        var end = Day(Licence.End);
        if ((bool)info["expired"]!)
            return Check("licence", "Licence", "critical",
                $"The licence ended on {end}. Planwise is read-only: people can view and export, but not change anything. {places}",
                renew, info);
        if ((bool)info["ending_soon"]!)
        {
            var days = (int)info["days_left"]!;
            return Check("licence", "Licence", "warn",
                $"The licence ends on {end}, in {days} day{(days == 1 ? "" : "s")}. After that Planwise is read-only. {places}",
                renew, info);
        }
        if ((int)info["places_left"]! == 0)
            return Check("licence", "Licence", "warn", $"All {Licence.MaxUsers} places are used: {places}",
                $"See 'Licence' in {Docs}: deactivate people who have left, or cancel open invites.", info);
        return Check("licence", "Licence", "ok", $"Licensed until {end}. {places}", $"See 'Licence' in {Docs}.", info);
    }

    public static async Task<List<Dictionary<string, object?>>> StatusChecksAsync(PlanwiseDb db, Settings settings)
    {
        var now = Common.UtcNow();
        return
        [
            await LicenceCheckAsync(db, settings),
            await BackupCheckAsync(db, now),
            await WorkerCheckAsync(db, now),
            await DiskCheckAsync(db, settings),
            await EmailCheckAsync(db, settings),
            await TlsCheckAsync(db, now),
        ];
    }

    public static async Task<bool> NeedsAttentionAsync(PlanwiseDb db, Settings settings) =>
        (await StatusChecksAsync(db, settings)).Any(c => (string?)c["level"] != "ok");
}
