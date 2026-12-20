using System.Net;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>Sign-in, sessions, invites and password resets (architecture.md 4.2, 4.3). Port of services/auth.py.</summary>
public static class Auth
{
    public static readonly TimeSpan InviteTtl = TimeSpan.FromHours(72);
    public static readonly TimeSpan ResetTtl = TimeSpan.FromHours(24);
    public static readonly HashSet<string> AccountTypes = ["staff", "requester"];

    public sealed record SignIn(string Token, User User, UserSession Session);

    // --- sessions -------------------------------------------------------------------------
    public static async Task<SignIn> CreateSessionAsync(PlanwiseDb db, User user, IPAddress? ip, string? userAgent)
    {
        var token = Security.NewToken();
        var now = Common.UtcNow();
        var agent = (userAgent ?? "").Length > 300 ? userAgent![..300] : userAgent ?? "";
        var session = new UserSession
        {
            UserId = user.Id,
            TokenHash = Security.HashToken(token),
            LastActivityAt = now,
            ExpiresAt = now + SessionMiddleware.AbsoluteTimeout,
            Ip = ip,
            UserAgent = agent.Length > 0 ? agent : null,
        };
        db.Sessions.Add(session);
        user.LastLoginAt = now;
        await db.SaveChangesAsync();
        return new SignIn(token, user, session);
    }

    public static Actor ActorFor(SignIn signIn)
    {
        var (s, u) = (signIn.Session, signIn.User);
        var idle = s.LastActivityAt + SessionMiddleware.IdleTimeout;
        return new Actor(u.Id, s.Id, u.Email, u.DisplayName, u.IsAdmin, u.AccountType,
            idle < s.ExpiresAt ? idle : s.ExpiresAt, s.ExpiresAt, u.AiAccess);
    }

    public static Task<int> RevokeSessionsAsync(PlanwiseDb db, Guid userId, string reason, Guid? keep = null)
    {
        var now = Common.UtcNow();
        var query = db.Sessions.Where(s => s.UserId == userId && s.RevokedAt == null);
        if (keep is not null) query = query.Where(s => s.Id != keep.Value);
        return query.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokeReason, reason));
    }

    public static async Task<SignIn> LoginAsync(
        PlanwiseDb db, RateLimiter limiter, Settings settings, ILogger log,
        string email, string password, IPAddress? ip, string? userAgent)
    {
        var ipText = ip?.ToString();
        try
        {
            await limiter.CheckLoginAllowedAsync(email, ipText);
        }
        catch (AppError ex) when (ex.Code == "account_locked")
        {
            long? retry = ex.Details is IDictionary<string, object?> d && d.TryGetValue("retry_at_epoch", out var r) && r is not null
                ? Convert.ToInt64(r) : null;
            throw LockedError(settings, retry);
        }
        var user = await Common.FindUserByEmailAsync(db, email);
        // Password checks are slow on purpose and only two run at a time. Give the database
        // connection back first, so a queue of sign-ins cannot use up the connection pool.
        await db.ReleaseAsync();
        var ok = await Security.VerifyPasswordAsync(user?.PasswordHash, password);
        if (!ok || user is null || !user.IsActive)
        {
            var locked = await limiter.RecordLoginFailureAsync(email, ipText);
            log.LogInformation("sign-in failed {Reason} {Locked} {UserId}",
                user is null ? "unknown_account" : "wrong_password_or_inactive", locked, user?.Id);
            if (locked)
                throw LockedError(settings, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 15 * 60);
            throw new AppError("invalid_credentials");
        }
        await limiter.RecordLoginSuccessAsync(email, ipText);
        var rehashed = Security.NeedsRehash(user.PasswordHash) ? await Security.HashPasswordAsync(password) : null;
        // The writes (session row, last sign-in, the new hash) are one new transaction.
        await db.EnsureTransactionAsync();
        if (rehashed is not null) user.PasswordHash = rehashed;
        var signIn = await CreateSessionAsync(db, user, ip, userAgent);
        log.LogInformation("signed in {UserId}", user.Id);
        return signIn;
    }

    private static AppError LockedError(Settings settings, long? retryAtEpoch)
    {
        var when = "";
        if (retryAtEpoch is { } epoch && epoch != 0)
        {
            var local = settings.ToLocal(DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime);
            when = $" after {local:HH:mm}";
        }
        return new AppError(
            "account_locked",
            $"Too many failed sign-ins for this account. Try again{when}, or ask a Planwise admin to clear the lock.",
            new Dictionary<string, object?> { ["retry_at_epoch"] = retryAtEpoch });
    }

    public static async Task LogoutAsync(PlanwiseDb db, Actor actor, ILogger log)
    {
        var now = Common.UtcNow();
        await db.Sessions.Where(s => s.Id == actor.SessionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokeReason, "logout"));
        log.LogInformation("signed out {UserId}", actor.UserId);
    }

    public static async Task<Dictionary<string, object?>> MeAsync(PlanwiseDb db, Settings settings, Actor actor)
    {
        var user = await db.Users.FindAsync(actor.UserId) ?? throw new AppError("unauthenticated");
        return new Dictionary<string, object?>
        {
            ["user"] = new Dictionary<string, object?>
            {
                ["id"] = user.Id,
                ["email"] = user.Email,
                ["display_name"] = user.DisplayName,
                ["is_admin"] = user.IsAdmin,
                ["account_type"] = user.AccountType,
                ["client"] = await Clients.BriefAsync(db, user.ClientId),
            },
            ["csrf_token"] = Security.CsrfToken(settings.SecretKey, actor.SessionId),
            ["build"] = settings.Version,
            ["time_zone"] = settings.Tz,
            ["smtp_configured"] = settings.SmtpConfigured,
            ["ai"] = await Integrations.PublicStateAsync(db, settings, actor),
            ["session"] = SessionDeadlines(actor),
            ["licence"] = await Licence.StateAsync(db, settings),
        };
    }

    public static Dictionary<string, string> SessionDeadlines(Actor actor) => new()
    {
        ["idle_deadline"] = SessionMiddleware.Iso(actor.IdleDeadline),
        ["absolute_deadline"] = SessionMiddleware.Iso(actor.AbsoluteDeadline),
    };

    public const int PasswordTries = 10; // per person in PasswordTriesWindow; a person changing it needs one or two
    public const int PasswordTriesWindow = 15 * 60;

    public static async Task ChangePasswordAsync(PlanwiseDb db, RateLimiter limiter, Actor actor, string current, string @new)
    {
        var user = await db.Users.FindAsync(actor.UserId) ?? throw new AppError("unauthenticated");
        // Whoever holds a signed-in browser must not be able to guess the password through this
        // form: sign-in locks after five wrong tries, this was only held back by the write limit.
        var wait = await limiter.HitAsync($"password:{user.Id}", PasswordTries, PasswordTriesWindow);
        if (wait > 0)
            throw new AppError("rate_limited", headers: new Dictionary<string, string> { ["Retry-After"] = wait.ToString() });
        await db.ReleaseAsync(); // no connection is held while passwords are hashed (see LoginAsync)
        if (!await Security.VerifyPasswordAsync(user.PasswordHash, current))
            throw Common.FieldError("current_password", "Your current password isn't right.");
        Security.CheckPasswordRules(@new, user.Email);
        var hash = await Security.HashPasswordAsync(@new);
        await db.EnsureTransactionAsync();
        user.PasswordHash = hash;
        user.PasswordChangedAt = Common.UtcNow();
        await RevokeSessionsAsync(db, user.Id, "password_changed", keep: actor.SessionId);
        Common.Audit(db, user.Id, "password.changed", "user", user.Id);
    }

    // --- invites --------------------------------------------------------------------------
    public static Dictionary<string, object?> InviteOut(Invite invite, Project? project = null, Client? client = null)
    {
        var now = Common.UtcNow();
        var state = invite.AcceptedAt is not null ? "accepted"
            : invite.RevokedAt is not null ? "revoked"
            : invite.ExpiresAt <= now ? "expired"
            : "pending";
        return new Dictionary<string, object?>
        {
            ["id"] = invite.Id,
            ["email"] = invite.Email,
            ["make_admin"] = invite.MakeAdmin,
            ["account_type"] = invite.AccountType,
            ["project"] = project is null ? null : new { id = project.Id, key = project.Key, name = project.Name },
            ["project_role"] = invite.ProjectRole,
            ["client"] = Clients.Brief(client),
            ["expires_at"] = invite.ExpiresAt,
            ["created_at"] = invite.CreatedAt,
            ["state"] = state,
        };
    }

    public static async Task<(Invite Invite, string Link, Project? Project)> CreateInviteAsync(
        PlanwiseDb db,
        Settings settings,
        Guid? actorId,
        string email,
        bool makeAdmin = false,
        string? projectKey = null,
        string? projectRole = null,
        IPAddress? ip = null,
        string accountType = "staff",
        Guid? clientId = null)
    {
        email = Common.CheckEmail(email);
        if (!AccountTypes.Contains(accountType))
            throw Common.FieldError("account_type", "Choose a staff or requester account.");
        if (accountType == "requester" && (makeAdmin || !string.IsNullOrEmpty(projectKey)))
            throw Common.FieldError("account_type",
                "A requester account only uses the help portal, so it can't join projects or be an admin.");
        if (await Common.FindUserByEmailAsync(db, email) is not null)
            throw new AppError("conflict", "Someone with this email already has an account. Add them to projects instead.");
        clientId = await Clients.CheckAsync(db, clientId);
        // The licence caps active staff accounts; open staff invites hold a place until used or
        // cancelled. Help desk requesters (portal-only accounts) don't count.
        if (accountType == "staff"
            && await Licence.ActiveUsersAsync(db) + await Licence.OpenInvitesAsync(db) >= Licence.MaxUsers)
            throw new AppError("user_limit");
        Project? project = null;
        if (!string.IsNullOrEmpty(projectKey))
        {
            var upper = projectKey.ToUpperInvariant();
            project = await db.Projects.FirstOrDefaultAsync(p => p.Key == upper)
                ?? throw Common.FieldError("project_key", "There is no project with that key.");
            projectRole ??= "member";
        }
        else
        {
            projectRole = null;
        }
        var now = Common.UtcNow();
        var lowered = email.ToLower();
        await db.Invites
            .Where(i => i.Email.ToLower() == lowered && i.AcceptedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now));
        var token = Security.NewToken();
        var invite = new Invite
        {
            Email = email,
            TokenHash = Security.HashToken(token),
            InvitedBy = actorId,
            MakeAdmin = makeAdmin,
            ProjectId = project?.Id,
            ProjectRole = projectRole,
            ExpiresAt = now + InviteTtl,
            AccountType = accountType,
            ClientId = clientId,
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync();
        Common.Audit(db, actorId, "invite.created", "invite", invite.Id, ip,
            new Dictionary<string, object?>
            {
                ["email"] = email,
                ["make_admin"] = makeAdmin,
                ["project"] = projectKey,
                ["account_type"] = accountType,
                ["client_id"] = clientId,
            });
        return (invite, $"{settings.PublicUrl}/accept#token={token}", project);
    }

    /// <summary>
    /// The invite, if it can still be used. Unlocked it is a plain copy for reading; locked it
    /// is read fresh from the database and held until the transaction ends.
    /// </summary>
    private static async Task<Invite> ValidInviteAsync(PlanwiseDb db, string token, bool lockRow = false)
    {
        var hash = Security.HashToken(token);
        var invite = lockRow
            ? await db.Invites.FromSql($"SELECT * FROM invites WHERE token_hash = {hash} FOR UPDATE").FirstOrDefaultAsync()
            : await db.Invites.AsNoTracking().FirstOrDefaultAsync(i => i.TokenHash == hash);
        if (invite is null || invite.AcceptedAt is not null || invite.RevokedAt is not null || invite.ExpiresAt <= Common.UtcNow())
            throw new AppError("invite_invalid");
        return invite;
    }

    public static async Task<Dictionary<string, object?>> InspectInviteAsync(PlanwiseDb db, string token)
    {
        var invite = await ValidInviteAsync(db, token);
        var inviter = invite.InvitedBy is { } by ? await db.Users.FindAsync(by) : null;
        return new Dictionary<string, object?>
        {
            ["email"] = invite.Email,
            ["expires_at"] = invite.ExpiresAt,
            ["invited_by"] = inviter?.DisplayName,
        };
    }

    public static async Task<SignIn> AcceptInviteAsync(
        PlanwiseDb db, string token, string displayName, string password, IPAddress? ip, string? userAgent)
    {
        var invite = await ValidInviteAsync(db, token);
        var name = Text.CleanLine(displayName);
        if (name.Length == 0) throw Common.FieldError("display_name", "Enter your name as colleagues know you.");
        Security.CheckPasswordRules(password, invite.Email);
        // Hash with no connection held (see LoginAsync), then take the invite again, locked: it
        // may have been used or revoked in the meantime.
        await db.ReleaseAsync();
        var passwordHash = await Security.HashPasswordAsync(password);
        await db.EnsureTransactionAsync();
        invite = await ValidInviteAsync(db, token, lockRow: true);
        if (await Common.FindUserByEmailAsync(db, invite.Email) is not null) throw new AppError("invite_invalid");
        var requester = invite.AccountType == "requester";
        if (!requester && await Licence.ActiveUsersAsync(db) >= Licence.MaxUsers) throw new AppError("user_limit");
        var user = new User
        {
            Email = invite.Email,
            DisplayName = name.Length > 80 ? name[..80] : name,
            PasswordHash = passwordHash,
            IsAdmin = invite.MakeAdmin && !requester,
            AccountType = invite.AccountType,
            ClientId = invite.ClientId,
            PasswordChangedAt = Common.UtcNow(),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.NotificationPrefs.Add(new NotificationPref { UserId = user.Id });
        if (!requester && invite.ProjectId is { } projectId && invite.ProjectRole is { } role)
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = user.Id, Role = role });
        invite.AcceptedAt = Common.UtcNow();
        invite.AcceptedUserId = user.Id;
        Common.Audit(db, user.Id, "invite.accepted", "invite", invite.Id, ip);
        return await CreateSessionAsync(db, user, ip, userAgent);
    }

    public static async Task RevokeInviteAsync(PlanwiseDb db, Guid actorId, Guid inviteId, IPAddress? ip)
    {
        var invite = await db.Invites.FindAsync(inviteId) ?? throw new AppError("not_found");
        if (invite.AcceptedAt is null && invite.RevokedAt is null)
        {
            invite.RevokedAt = Common.UtcNow();
            Common.Audit(db, actorId, "invite.revoked", "invite", invite.Id, ip);
        }
    }

    // --- password resets --------------------------------------------------------------------
    public static async Task<string> CreateResetAsync(PlanwiseDb db, Settings settings, User user, Guid? createdBy)
    {
        var token = Security.NewToken();
        db.PasswordResets.Add(new PasswordReset
        {
            UserId = user.Id,
            TokenHash = Security.HashToken(token),
            CreatedBy = createdBy,
            ExpiresAt = Common.UtcNow() + ResetTtl,
        });
        await db.SaveChangesAsync();
        return $"{settings.PublicUrl}/reset#token={token}";
    }

    /// <summary>Self-service reset: the user and link to email, or null. Callers answer the same.</summary>
    public static async Task<(User User, string Link)?> RequestResetAsync(PlanwiseDb db, Settings settings, RateLimiter limiter, string email)
    {
        if (!settings.SmtpConfigured) return null;
        if (await limiter.HitAsync($"reset:{email.Trim().ToLowerInvariant()}", 3, 3600) > 0) return null;
        var user = await Common.FindUserByEmailAsync(db, email);
        if (user is null || !user.IsActive) return null;
        return (user, await CreateResetAsync(db, settings, user, null));
    }

    /// <summary>
    /// The reset and its person, if the link can still be used. Unlocked both are plain copies
    /// for reading; locked the reset is read fresh from the database and held until the
    /// transaction ends.
    /// </summary>
    private static async Task<(PasswordReset Reset, User User)> OpenResetAsync(PlanwiseDb db, string token, bool lockRow)
    {
        var hash = Security.HashToken(token);
        var reset = lockRow
            ? await db.PasswordResets.FromSql($"SELECT * FROM password_resets WHERE token_hash = {hash} FOR UPDATE").FirstOrDefaultAsync()
            : await db.PasswordResets.AsNoTracking().FirstOrDefaultAsync(r => r.TokenHash == hash);
        if (reset is null || reset.UsedAt is not null || reset.ExpiresAt <= Common.UtcNow()) throw new AppError("reset_invalid");
        var user = lockRow
            ? await db.Users.FindAsync(reset.UserId)
            : await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == reset.UserId);
        if (user is null || !user.IsActive) throw new AppError("reset_invalid");
        return (reset, user);
    }

    public static async Task<SignIn> CompleteResetAsync(PlanwiseDb db, string token, string password, IPAddress? ip, string? userAgent)
    {
        var (_, person) = await OpenResetAsync(db, token, lockRow: false);
        Security.CheckPasswordRules(password, person.Email);
        // Hash with no connection held (see LoginAsync), then take the reset again, locked: it
        // may have been used in the meantime.
        await db.ReleaseAsync();
        var passwordHash = await Security.HashPasswordAsync(password);
        await db.EnsureTransactionAsync();
        var (reset, user) = await OpenResetAsync(db, token, lockRow: true);
        var now = Common.UtcNow();
        user.PasswordHash = passwordHash;
        user.PasswordChangedAt = now;
        await db.PasswordResets.Where(r => r.UserId == user.Id && r.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedAt, now));
        await RevokeSessionsAsync(db, user.Id, "password_reset");
        Common.Audit(db, user.Id, "password_reset.used", "user", user.Id, ip,
            new Dictionary<string, object?> { ["created_by_admin"] = reset.CreatedBy?.ToString() });
        return await CreateSessionAsync(db, user, ip, userAgent);
    }
}
