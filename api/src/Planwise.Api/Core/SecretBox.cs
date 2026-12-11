using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Planwise.Core;

/// <summary>
/// Encrypts the outside-service keys an admin enters (docs/meetings.md, "Keys"). Port of
/// app/core/secretbox.py, and it reads and writes the same bytes: a Fernet token
/// (version 0x80, 8-byte time, 16-byte IV, AES-128-CBC with PKCS7 padding, HMAC-SHA256;
/// URL-safe base64 with padding) under the key HMAC-SHA256(PLANWISE_SECRET_KEY, context).
/// A database written by either backend can be read by the other.
///
/// The encryption key is derived from PLANWISE_SECRET_KEY, so a copy of the database alone does
/// not reveal the keys. A full backup holds both the database and .env, so it does. Changing
/// PLANWISE_SECRET_KEY makes stored keys unreadable: <see cref="Open"/> then returns null and
/// the feature switches itself off until an admin enters the keys again.
/// </summary>
public static class SecretBox
{
    private static readonly byte[] Context = "planwise outside-service keys v1"u8.ToArray();
    private const byte Version = 0x80;
    private const int HeaderBytes = 1 + 8 + 16;
    private const int MacBytes = 32;

    /// <summary>The 32-byte Fernet key: the first half signs, the second half encrypts.</summary>
    private static (byte[] Signing, byte[] Encryption) Keys(string secretKey)
    {
        var derived = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Context);
        return (derived[..16], derived[16..]);
    }

    public static byte[] Seal(string secretKey, string value) =>
        Seal(secretKey, value, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RandomNumberGenerator.GetBytes(16));

    /// <summary>With a fixed time and IV the token is the one Python's Fernet produces (tests).</summary>
    internal static byte[] Seal(string secretKey, string value, long unixSeconds, byte[] iv)
    {
        var (signing, encryption) = Keys(secretKey);
        using var aes = Aes.Create();
        aes.Key = encryption;
        var ciphertext = aes.EncryptCbc(Encoding.UTF8.GetBytes(value), iv, PaddingMode.PKCS7);
        var token = new byte[HeaderBytes + ciphertext.Length + MacBytes];
        token[0] = Version;
        BinaryPrimitives.WriteInt64BigEndian(token.AsSpan(1, 8), unixSeconds);
        iv.CopyTo(token, 9);
        ciphertext.CopyTo(token, HeaderBytes);
        HMACSHA256.HashData(signing, token.AsSpan(0, HeaderBytes + ciphertext.Length), token.AsSpan(HeaderBytes + ciphertext.Length));
        var text = Convert.ToBase64String(token).Replace('+', '-').Replace('/', '_');
        return Encoding.ASCII.GetBytes(text);
    }

    public static string? Open(string secretKey, byte[]? sealedValue)
    {
        if (sealedValue is null || sealedValue.Length == 0) return null;
        byte[] token;
        try
        {
            token = Convert.FromBase64String(Encoding.ASCII.GetString(sealedValue).Replace('-', '+').Replace('_', '/'));
        }
        catch (FormatException)
        {
            return null;
        }
        if (token.Length < HeaderBytes + MacBytes || token[0] != Version) return null;
        var (signing, encryption) = Keys(secretKey);
        var signed = token.AsSpan(0, token.Length - MacBytes);
        var expected = HMACSHA256.HashData(signing, signed);
        if (!CryptographicOperations.FixedTimeEquals(expected, token.AsSpan(token.Length - MacBytes))) return null;
        try
        {
            using var aes = Aes.Create();
            aes.Key = encryption;
            var plain = aes.DecryptCbc(signed[HeaderBytes..], signed.Slice(9, 16), PaddingMode.PKCS7);
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return null;
        }
    }
}
