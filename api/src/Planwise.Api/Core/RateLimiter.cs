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
    public const int IpFailures = 30;              // failed sign-ins from one address in 15 minutes
    public const int IpWait = 60;
    public const int WritesPerMinute = 120;        // per person; normal use never gets close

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
    /// <summary>Throw account_locked / rate_limited before the password is checked.</summary>
    public async Task CheckLoginAllowedAsync(string email, string? ip)
    {
        email = email.Trim().ToLowerInvariant();
        long lockTtl, ipCount = 0, ipTtl = 0;
        try
        {
            var db = Db;
            lockTtl = (long)((await db.KeyTimeToLiveAsync($"login:lock:{email}"))?.TotalSeconds ?? -2);
            if (ip is not null)
            {
                ipCount = (long?)await db.StringGetAsync($"login:ipfail:{ip}") ?? 0;
                if (ipCount >= IpFailures)
                    ipTtl = (long)((await db.KeyTimeToLiveAsync($"login:ipfail:{ip}"))?.TotalSeconds ?? -2);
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
        if (ipCount >= IpFailures)
        {
            var wait = ipTtl > 0 ? Math.Max(ipTtl, 1) : IpWait;
            throw new AppError("rate_limited", headers: new Dictionary<string, string> { ["Retry-After"] = Math.Min(wait, IpWait).ToString() });
        }
    }

    /// <summary>Count a failure. Returns true when this failure locked the account.</summary>
    public async Task<bool> RecordLoginFailureAsync(string email, string? ip)
    {
        email = email.Trim().ToLowerInvariant();
        try
        {
            var db = Db;
            var failures = await db.StringIncrementAsync($"login:fail:{email}");
            await db.KeyExpireAsync($"login:fail:{email}", TimeSpan.FromSeconds(AccountWindow), ExpireWhen.HasNoExpiry);
            if (ip is not null)
            {
                await db.StringIncrementAsync($"login:ipfail:{ip}");
                await db.KeyExpireAsync($"login:ipfail:{ip}", TimeSpan.FromSeconds(AccountWindow), ExpireWhen.HasNoExpiry);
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

    public async Task RecordLoginSuccessAsync(string email)
    {
        try { await Db.KeyDeleteAsync($"login:fail:{email.Trim().ToLowerInvariant()}"); }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _log.LogWarning("could not reset sign-in failures");
        }
    }

    public async Task ClearLockAsync(string email)
    {
        email = email.Trim().ToLowerInvariant();
        try { await Db.KeyDeleteAsync([$"login:lock:{email}", $"login:fail:{email}"]); }
        catch (Exception ex) when (ex is RedisException or TimeoutException) { throw Unavailable(ex); }
    }

    public async Task<bool> IsLockedAsync(string email)
    {
        try { return await Db.KeyExistsAsync($"login:lock:{email.Trim().ToLowerInvariant()}"); }
        catch (Exception ex) when (ex is RedisException or TimeoutException) { return false; }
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

    public Task<int> CheckWriteAsync(Guid userId) => HitAsync($"write:{userId}", WritesPerMinute, 60, failOpen: true);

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
