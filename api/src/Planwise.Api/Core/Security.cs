using System.Security.Cryptography;
using System.Text;
using Isopoh.Cryptography.Argon2;

namespace Planwise.Core;

/// <summary>
/// Passwords (argon2id), random tokens and CSRF tokens (architecture.md 4.2).
/// Hashes are PHC strings ($argon2id$v=19$m=65536,t=3,p=2$...), the same format the Python
/// release stored, so existing passwords keep working.
/// </summary>
public static class Security
{
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 200;

    // m=64 MiB, t=3, p=2 (architecture.md 4.2). At most 2 hashes at a time per process, so a
    // burst of sign-ins cannot exhaust the API container's memory.
    private static readonly SemaphoreSlim Slots = new(2, 2);
    private static bool _fast;
    private static string? _dummy;

    /// <summary>Tests only (Settings.FastPasswordHashing).</summary>
    public static void UseFastHashing(bool enabled)
    {
        _fast = enabled;
        _dummy = null;
    }

    private static Argon2Config Config(string password) => new()
    {
        Type = Argon2Type.HybridAddressing,
        Version = Argon2Version.Nineteen,
        TimeCost = _fast ? 1 : 3,
        MemoryCost = _fast ? 1024 : 65536,
        Lanes = _fast ? 1 : 2,
        Threads = _fast ? 1 : 2,
        HashLength = 32,
        Salt = RandomNumberGenerator.GetBytes(16),
        Password = Encoding.UTF8.GetBytes(password),
    };

    public static void CheckPasswordRules(string password, string? email = null)
    {
        string? problem = null;
        var length = Text.CodePoints(password);
        if (length < MinPasswordLength) problem = $"Use at least {MinPasswordLength} characters.";
        else if (length > MaxPasswordLength) problem = $"Use at most {MaxPasswordLength} characters.";
        else if (email is not null && password.Trim().ToLowerInvariant() == email.Trim().ToLowerInvariant())
            problem = "Don't use your email address as your password.";
        if (problem is not null) throw AppError.Field("password", problem);
    }

    /// <summary>
    /// Tests: called as each request-path hash or check begins (before the wait for a slot), so
    /// they can see that no database connection is held at that moment. Null in production.
    /// </summary>
    internal static Action? BeforeHashing { get; set; }

    public static string HashPassword(string password)
    {
        Slots.Wait();
        try
        {
            return Argon2.Hash(Config(password));
        }
        finally { Slots.Release(); }
    }

    /// <summary>
    /// Hash for a request. The wait for one of the two slots holds no thread, and the caller
    /// must hold no database connection: a queue of sign-ins would otherwise use up the pool.
    /// </summary>
    public static async Task<string> HashPasswordAsync(string password)
    {
        BeforeHashing?.Invoke();
        await Slots.WaitAsync();
        try
        {
            // The hash itself is a few hundred milliseconds of processor time: off the request's thread.
            return await Task.Run(() => Argon2.Hash(Config(password)));
        }
        finally { Slots.Release(); }
    }

    /// <summary>Constant work whether or not the account exists (pass null for unknown accounts).</summary>
    public static bool VerifyPassword(string? passwordHash, string password)
    {
        if (passwordHash is null)
        {
            _dummy ??= HashPassword(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            Verify(_dummy, password);
            return false;
        }
        return Verify(passwordHash, password);
    }

    /// <summary>
    /// <see cref="VerifyPassword"/> for a request: waits for a slot without holding a thread.
    /// The caller must hold no database connection (see <see cref="HashPasswordAsync"/>).
    /// </summary>
    public static async Task<bool> VerifyPasswordAsync(string? passwordHash, string password)
    {
        BeforeHashing?.Invoke();
        await Slots.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                if (passwordHash is null)
                {
                    _dummy ??= Argon2.Hash(Config(Convert.ToHexString(RandomNumberGenerator.GetBytes(16))));
                    VerifyNow(_dummy, password);
                    return false;
                }
                return VerifyNow(passwordHash, password);
            });
        }
        finally { Slots.Release(); }
    }

    private static bool Verify(string encoded, string password)
    {
        Slots.Wait();
        try
        {
            return VerifyNow(encoded, password);
        }
        finally { Slots.Release(); }
    }

    private static bool VerifyNow(string encoded, string password)
    {
        try
        {
            return Argon2.Verify(encoded, password, _fast ? 1 : 2);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>True when the stored hash uses other parameters than the current ones.</summary>
    public static bool NeedsRehash(string passwordHash)
    {
        var expected = _fast ? "m=1024,t=1,p=1" : "m=65536,t=3,p=2";
        return !passwordHash.StartsWith("$argon2id$v=19$" + expected + "$", StringComparison.Ordinal);
    }

    /// <summary>256 random bits, URL-safe (Python's secrets.token_urlsafe(32)).</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public static string CsrfToken(string secret, Guid sessionId)
    {
        var message = Encoding.ASCII.GetBytes("csrf:").Concat(UuidBytes(sessionId)).ToArray();
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message)).ToLowerInvariant();
    }

    public static bool CsrfMatches(string secret, Guid sessionId, string? presented)
    {
        if (string.IsNullOrEmpty(presented)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(CsrfToken(secret, sessionId)), Encoding.ASCII.GetBytes(presented));
    }

    /// <summary>The 16 bytes of a UUID in RFC 4122 (big-endian) order, like Python's uuid.bytes.</summary>
    public static byte[] UuidBytes(Guid id) => id.ToByteArray(bigEndian: true);

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
