using StackExchange.Redis;

namespace Planwise.Core;

/// <summary>
/// Rate limits and sign-in locks, counted in Valkey (architecture.md 4.3).
/// Sign-in fails closed (503) when Valkey is unreachable; write limits fail open.
/// Keys are the same as the Python release used.
/// </summary>
public sealed partial class RateLimiter : IDisposable
{
    public const int AccountFailures = 5;          // failed sign-ins per account ...
    public const int AccountWindow = 15 * 60;      // ... within 15 minutes lock it for 15 minutes
    // An office shares one public address, so an address is never locked out (architecture.md
    // 4.3). After IpFailures failed sign-ins in 15 minutes the address is slowed down: for
    // IpWait seconds it may only sign in accounts that have signed in from it before (in the
    // last KnownDays), and the count starts again. Each further slow-down within the hour is
    // twice as long, up to 15 minutes. So people at their usual place are never held up by a
    // colleague's typing or a broken script, and trying one password on many accounts from one
    // address (which has no such history) stays slow. Every account still locks after
    // AccountFailures.
    public const int IpFailures = 30;
    public const int IpWait = 60;
    public const int IpStrikeWindow = 60 * 60;
    public const int KnownDays = 30;
    public const int WritesPerMinute = 120;        // per person; normal use never gets close
    // One part of a meeting recording is one request under 1 MB, and a long recording is
    // hundreds of them sent back to back. Counted against the limit above, an upload was held
    // to 120 parts a minute and every other change by the same person was refused meanwhile.
    // Parts therefore have their own, wider limit and do not use up the ordinary one.
    public const int RecordingPartsPerMinute = 1200;

    // The limits in force. Only tests set other values (the Python tests patched the constants).
    internal int IpFailureLimit { get; set; } = IpFailures;
    internal int WriteLimit { get; set; } = WritesPerMinute;
    internal int RecordingPartLimit { get; set; } = RecordingPartsPerMinute;

    private readonly ILogger<RateLimiter> _log;
    private readonly Lazy<ConnectionMultiplexer?> _connection;
    private readonly int _database;

    public RateLimiter(string url, ILogger<RateLimiter> log)
    {
        _log = log;
        (var configuration, _database) = ParseUrl(url);
        _connection = new Lazy<ConnectionMultiplexer?>(() =>
        {
            try { return ConnectionMultiplexer.Connect(configuration); }
            catch (Exception ex)
            {
                _log.LogError("valkey unavailable: {Error}", ex.Message);
                return null;
            }
        });
    }

    /// <summary>redis://host:port/db -> StackExchange.Redis options and database number.</summary>
    public static (ConfigurationOptions Options, int Database) ParseUrl(string url)
    {
        var uri = new Uri(url);
        var options = new ConfigurationOptions
        {
            AbortOnConnectFail = false,
            ConnectTimeout = 1000,
            SyncTimeout = 1000,
            AsyncTimeout = 1000,
            ConnectRetry = 1,
            Ssl = uri.Scheme == "rediss",
        };
        options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            if (parts.Length == 2) { options.User = parts[0].Length > 0 ? parts[0] : null; options.Password = Uri.UnescapeDataString(parts[1]); }
            else options.Password = Uri.UnescapeDataString(parts[0]);
        }
        var db = int.TryParse(uri.AbsolutePath.Trim('/'), out var n) ? n : 0;
        return (options, db);
    }

    /// <summary>The connection to Valkey, for tests that watch what is sent over it.</summary>
    internal ConnectionMultiplexer? Connection => _connection.Value;

    private IDatabase Db =>
        (_connection.Value ?? throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None, "valkey unavailable", null, CommandStatus.Unknown))
        .GetDatabase(_database);

    private AppError Unavailable(Exception ex)
    {
        _log.LogError("valkey unavailable for sign-in limits: {Error}", ex.Message);
        return new AppError("service_unavailable");
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // --- sign-in -------------------------------------------------------------------------
    private static string Clean(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Seconds a key has left as the server counts them: -2 when it is not there, -1 without an expiry.</summary>
    private static async Task<long> SecondsLeft(Task<RedisResult> ttl) => (long)await ttl;

    /// <summary>Throw account_locked / rate_limited before the password is checked.</summary>
    public async Task CheckLoginAllowedAsync(string email, string? ip)
    {
        email = Clean(email);
        long lockTtl, ipWait = 0;
        try
        {
            // One round trip.
            var batch = Db.CreateBatch();
            var locked = batch.ExecuteAsync("TTL", (RedisKey)$"login:lock:{email}");
            var waiting = ip is null ? null : batch.ExecuteAsync("TTL", (RedisKey)$"login:ipwait:{ip}");
            var known = ip is null ? null : batch.KeyExistsAsync($"login:known:{ip}:{email}");
            batch.Execute();
            lockTtl = await SecondsLeft(locked);
            // A slowed-down address still signs in the people it knows.
            if (waiting is not null && known is not null)
            {
                var left = await SecondsLeft(waiting);
                if (!await known) ipWait = left;
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            throw Unavailable(ex);
        }
        if (lockTtl > 0)
        {
            throw new AppError("account_locked",
                details: new Dictionary<string, object?> { ["retry_at_epoch"] = Now + lockTtl },
                headers: new Dictionary<string, string> { ["Retry-After"] = lockTtl.ToString() });
        }
        if (ipWait > 0)
            throw new AppError("rate_limited", headers: new Dictionary<string, string> { ["Retry-After"] = ipWait.ToString() });
    }

    /// <summary>Count a failure. Returns true when this failure locked the account.</summary>
    public async Task<bool> RecordLoginFailureAsync(string email, string? ip)
    {
        email = Clean(email);
        try
        {
            var db = Db;
            var batch = db.CreateBatch();
            var counted = batch.StringIncrementAsync($"login:fail:{email}");
            var expiry = batch.KeyExpireAsync($"login:fail:{email}", TimeSpan.FromSeconds(AccountWindow), ExpireWhen.HasNoExpiry);
            var ipCounted = ip is null ? null : batch.StringIncrementAsync($"login:ipfail:{ip}");
            var ipExpiry = ip is null ? null : batch.KeyExpireAsync($"login:ipfail:{ip}", TimeSpan.FromSeconds(AccountWindow), ExpireWhen.HasNoExpiry);
            batch.Execute();
            var failures = await counted;
            await expiry;
            if (ip is not null && ipCounted is not null && ipExpiry is not null)
            {
                var fromAddress = await ipCounted;
                await ipExpiry;
                if (fromAddress >= IpFailureLimit) await PauseAddressAsync(db, ip);
            }
            if (failures >= AccountFailures)
            {
                await db.StringSetAsync($"login:lock:{email}", "1", TimeSpan.FromSeconds(AccountWindow));
                await db.KeyDeleteAsync($"login:fail:{email}");
                return true;
            }
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            throw Unavailable(ex);
        }
        return false;
    }

    /// <summary>Start this address's wait and its next count of failures.</summary>
    private static async Task PauseAddressAsync(IDatabase db, string ip)
    {
        var batch = db.CreateBatch();
        var counted = batch.StringIncrementAsync($"login:ipstrikes:{ip}");
        var expiry = batch.KeyExpireAsync($"login:ipstrikes:{ip}", TimeSpan.FromSeconds(IpStrikeWindow), ExpireWhen.HasNoExpiry);
        batch.Execute();
        var strikes = await counted;
        await expiry;
        var wait = Math.Min(IpWait * (1L << (int)Math.Clamp(strikes - 1, 0, 10)), AccountWindow);
        await db.StringSetAsync($"login:ipwait:{ip}", "1", TimeSpan.FromSeconds(wait));
        await db.KeyDeleteAsync($"login:ipfail:{ip}");
    }

    /// <summary>Forget the account's failures, and remember that it signs in from this address.</summary>
    public async Task RecordLoginSuccessAsync(string email, string? ip = null)
    {
        email = Clean(email);
        try
        {
            var batch = Db.CreateBatch();
            var forgotten = batch.KeyDeleteAsync($"login:fail:{email}");
            var remembered = ip is null ? null
                : batch.StringSetAsync($"login:known:{ip}:{email}", "1", TimeSpan.FromDays(KnownDays));
            batch.Execute();
            await forgotten;
            if (remembered is not null) await remembered;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _log.LogWarning("could not reset sign-in failures");
        }
    }

    public async Task ClearLockAsync(string email)
    {
        email = Clean(email);
        try { await Db.KeyDeleteAsync([$"login:lock:{email}", $"login:fail:{email}"]); }
        catch (Exception ex) when (ex is RedisException or TimeoutException) { throw Unavailable(ex); }
    }

    /// <summary>
    /// Which of these accounts are locked, in one round trip (the admin's list of people asked
    /// once per person). The answer holds the emails trimmed and in lower case.
    /// </summary>
    public async Task<HashSet<string>> LockedEmailsAsync(IEnumerable<string> emails)
    {
        var keys = emails.Select(Clean).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var locked = new HashSet<string>(StringComparer.Ordinal);
        if (keys.Count == 0) return locked;
        try
        {
            var batch = Db.CreateBatch();
            var answers = keys.Select(key => batch.KeyExistsAsync($"login:lock:{key}")).ToList();
            batch.Execute();
            for (var i = 0; i < keys.Count; i++)
                if (await answers[i]) locked.Add(keys[i]);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            return [];
        }
        return locked;
    }

    // --- generic counters -----------------------------------------------------------------
    /// <summary>Count one event; returns seconds to wait (0 when allowed).</summary>
    public async Task<int> HitAsync(string key, int limit, int window, bool failOpen = true)
    {
        var now = Now;
        var bucket = now / window;
        var fullKey = $"rl:{key}:{bucket}";
        long count;
        try
        {
            var db = Db;
            count = await db.StringIncrementAsync(fullKey);
            await db.KeyExpireAsync(fullKey, TimeSpan.FromSeconds(window + 1), ExpireWhen.HasNoExpiry);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            if (failOpen) return 0;
            throw Unavailable(ex);
        }
        if (count > limit) return (int)Math.Max(1, window - now % window);
        return 0;
    }

    public Task<int> CheckWriteAsync(Guid userId) => HitAsync($"write:{userId}", WriteLimit, 60, failOpen: true);

    /// <summary>One part of a meeting recording: its own counter, not the ordinary write limit.</summary>
    public Task<int> CheckRecordingPartAsync(Guid userId) => HitAsync($"part:{userId}", RecordingPartLimit, 60, failOpen: true);

    public async Task<bool> PingAsync()
    {
        try
        {
            await Db.PingAsync();
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        if (_connection.IsValueCreated) _connection.Value?.Dispose();
    }
}
