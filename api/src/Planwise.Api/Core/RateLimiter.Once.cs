using StackExchange.Redis;

namespace Planwise.Core;

/// <summary>Requests that must not be carried out twice (a form sent again after a timeout).</summary>
public sealed partial class RateLimiter
{
    /// <summary>
    /// What an earlier request with this key produced, while it is remembered. With Valkey away
    /// nothing is recalled and the request is carried out, like the write limit.
    /// </summary>
    public async Task<string?> RecallAsync(string key)
    {
        try
        {
            var value = await Db.StringGetAsync($"once:{key}");
            return value.HasValue ? value.ToString() : null;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            return null;
        }
    }

    public async Task RememberAsync(string key, string value, int seconds)
    {
        try
        {
            await Db.StringSetAsync($"once:{key}", value, TimeSpan.FromSeconds(seconds));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _log.LogWarning("valkey unavailable, request id not kept: {Error}", ex.Message);
        }
    }
}
