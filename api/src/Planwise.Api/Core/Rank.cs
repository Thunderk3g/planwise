namespace Planwise.Core;

/// <summary>
/// Fractional-index keys for card order (architecture.md 8, B1, D3).
///
/// A port of the reference "fractional-indexing" algorithm (David Greenspan's
/// "Implementing Fractional Indexing", as published in rocicorp/fractional-indexing),
/// with base-62 digits. Keys sort with plain ordinal comparison, which is what Postgres does
/// for <c>rank text COLLATE "C"</c>. Keys are identical to the ones the Python release made.
/// </summary>
public static class Rank
{
    public const string Base62Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private static readonly string SmallestInteger = "A" + new string(Base62Digits[0], 26);

    private static int Cmp(string a, string b) => string.CompareOrdinal(a, b);

    private static string Midpoint(string a, string? b, string digits)
    {
        var zero = digits[0];
        if (b is not null && Cmp(a, b) >= 0) throw new ArgumentException($"{a} >= {b}");
        if ((a.Length > 0 && a[^1] == zero) || (b is { Length: > 0 } && b[^1] == zero))
            throw new ArgumentException("trailing zero");
        if (!string.IsNullOrEmpty(b))
        {
            var n = 0;
            while (n < b.Length && (n < a.Length ? a[n] : zero) == b[n]) n++;
            if (n > 0)
                return b[..n] + Midpoint(n < a.Length ? a[n..] : "", b[n..], digits);
        }
        var digitA = a.Length > 0 ? digits.IndexOf(a[0]) : 0;
        var digitB = b is not null ? digits.IndexOf(b[0]) : digits.Length;
        if (digitB - digitA > 1)
            return digits[(digitA + digitB + 1) / 2].ToString(); // JavaScript's Math.round(0.5 * (a + b))
        if (b is not null && b.Length > 1)
            return b[..1];
        return digits[digitA] + Midpoint(a.Length > 0 ? a[1..] : "", null, digits);
    }

    private static int IntegerLength(char head)
    {
        if (head is >= 'a' and <= 'z') return head - 'a' + 2;
        if (head is >= 'A' and <= 'Z') return 'Z' - head + 2;
        throw new ArgumentException($"invalid order key head: {head}");
    }

    private static string IntegerPart(string key)
    {
        var length = IntegerLength(key[0]);
        if (length > key.Length) throw new ArgumentException($"invalid order key: {key}");
        return key[..length];
    }

    public static void ValidateKey(string key, string digits = Base62Digits)
    {
        if (key.Length == 0) throw new ArgumentException("invalid order key: empty");
        if (key == SmallestInteger) throw new ArgumentException($"invalid order key: {key}");
        var integer = IntegerPart(key);
        var fraction = key[integer.Length..];
        if (fraction.Length > 0 && fraction[^1] == digits[0]) throw new ArgumentException($"invalid order key: {key}");
        for (var i = 1; i < key.Length; i++)
            if (digits.IndexOf(key[i]) < 0) throw new ArgumentException($"invalid order key: {key}");
    }

    private static string? IncrementInteger(string x, string digits)
    {
        var head = x[0];
        var digs = x[1..].ToCharArray().ToList();
        var carry = true;
        for (var i = digs.Count - 1; i >= 0 && carry; i--)
        {
            var d = digits.IndexOf(digs[i]) + 1;
            if (d == digits.Length) digs[i] = digits[0];
            else { digs[i] = digits[d]; carry = false; }
        }
        if (carry)
        {
            if (head == 'Z') return "a" + digits[0];
            if (head == 'z') return null;
            var newHead = (char)(head + 1);
            if (newHead > 'a') digs.Add(digits[0]);
            else digs.RemoveAt(digs.Count - 1);
            return newHead + new string(digs.ToArray());
        }
        return head + new string(digs.ToArray());
    }

    private static string? DecrementInteger(string x, string digits)
    {
        var head = x[0];
        var digs = x[1..].ToCharArray().ToList();
        var borrow = true;
        for (var i = digs.Count - 1; i >= 0 && borrow; i--)
        {
            var d = digits.IndexOf(digs[i]) - 1;
            if (d == -1) digs[i] = digits[^1];
            else { digs[i] = digits[d]; borrow = false; }
        }
        if (borrow)
        {
            if (head == 'a') return "Z" + digits[^1];
            if (head == 'A') return null;
            var newHead = (char)(head - 1);
            if (newHead < 'Z') digs.Add(digits[^1]);
            else digs.RemoveAt(digs.Count - 1);
            return newHead + new string(digs.ToArray());
        }
        return head + new string(digs.ToArray());
    }

    /// <summary>A key strictly between a and b (either may be null for "start"/"end").</summary>
    public static string KeyBetween(string? a, string? b, string digits = Base62Digits)
    {
        if (a is not null) ValidateKey(a, digits);
        if (b is not null) ValidateKey(b, digits);
        if (a is not null && b is not null && Cmp(a, b) >= 0) throw new ArgumentException($"{a} >= {b}");
        if (a is null)
        {
            if (b is null) return "a" + digits[0];
            var ib = IntegerPart(b);
            var fb = b[ib.Length..];
            if (ib == SmallestInteger) return ib + Midpoint("", fb, digits);
            if (Cmp(ib, b) < 0) return ib;
            return DecrementInteger(ib, digits) ?? throw new ArgumentException("cannot decrement any more");
        }
        if (b is null)
        {
            var ia = IntegerPart(a);
            var fa = a[ia.Length..];
            var incremented = IncrementInteger(ia, digits);
            return incremented is null ? ia + Midpoint(fa, null, digits) : incremented;
        }
        {
            var ia = IntegerPart(a);
            var fa = a[ia.Length..];
            var ib = IntegerPart(b);
            var fb = b[ib.Length..];
            if (ia == ib) return ia + Midpoint(fa, fb, digits);
            var incremented = IncrementInteger(ia, digits) ?? throw new ArgumentException("cannot increment any more");
            if (Cmp(incremented, b) < 0) return incremented;
            return ia + Midpoint(fa, null, digits);
        }
    }

    /// <summary><paramref name="count"/> increasing keys after <paramref name="a"/> (used to rebalance ranks).</summary>
    public static List<string> KeysAfter(string? a, int count)
    {
        var keys = new List<string>(count);
        var current = a;
        for (var i = 0; i < count; i++)
        {
            current = KeyBetween(current, null);
            keys.Add(current);
        }
        return keys;
    }
}
