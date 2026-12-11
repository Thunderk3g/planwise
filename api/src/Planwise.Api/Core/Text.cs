using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Planwise.Core;

/// <summary>Text normalisation for storage and search (architecture.md 7, G9).</summary>
public static partial class Text
{
    private const string DevanagariDigits = "०१२३४५६७८९";

    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9]{1,9})-(\d{1,9})\s*$")]
    private static partial Regex IssueKeyRe();

    /// <summary>Stored text: NFC, no NUL characters, Windows line endings made plain.</summary>
    public static string Clean(string value) =>
        value.Normalize(NormalizationForm.FormC).Replace("\0", "").Replace("\r\n", "\n");

    /// <summary>One line: whitespace runs become single spaces, trimmed.</summary>
    public static string CleanLine(string value) =>
        string.Join(' ', Clean(value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Indexed text and queries: NFC with zero-width joiners removed.</summary>
    public static string ForSearch(string value) =>
        value.Normalize(NormalizationForm.FormC).Replace("‌", "").Replace("‍", "");

    /// <summary>"mkt-४२" -> ("MKT", 42). Case does not matter; Devanagari digits are converted.</summary>
    public static (string Key, int Number)? ParseIssueKey(string? value)
    {
        if (value is null) return null;
        var converted = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var digit = DevanagariDigits.IndexOf(ch);
            converted.Append(digit >= 0 ? (char)('0' + digit) : ch);
        }
        var match = IssueKeyRe().Match(converted.ToString());
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[2].Value, out var number)) return null;
        return (match.Groups[1].Value.ToUpperInvariant(), number);
    }

    public static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>The client address if it is a real IP.</summary>
    public static IPAddress? ValidIp(string? host) =>
        host is not null && IPAddress.TryParse(host, out var ip) ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : null;

    /// <summary>Python's str.strip(): trims whitespace.</summary>
    public static string Strip(this string value) => value.Trim();

    /// <summary>Length in Unicode code points, like Python's len(str).</summary>
    public static int CodePoints(string value)
    {
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            count++;
        }
        return count;
    }

    public static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
}
