using System.Globalization;
using System.Text;

namespace Planwise.Http;

/// <summary>
/// Text values (query parameters, JSON strings) read the way the Python API read them: the
/// same spellings are accepted and a bad value gets the same problem text. Each method returns
/// null when the value is good, otherwise the problem to show next to the field.
/// </summary>
public static class Inputs
{
    private const string BadUuid = "Input should be a valid UUID, ";
    private const string BadDate = "Input should be a valid date or datetime, ";
    private const string BadDateTime = "Input should be a valid datetime or date, ";
    private const string BadTime = "Input should be in a valid time format, ";
    public const string BadBool = "Input should be a valid boolean, unable to interpret input";
    public const string BadInt = "Input should be a valid integer, unable to parse string as an integer";
    public const string BadNumber = "Input should be a valid number, unable to parse string as a number";
    private const string Inexact = "Datetimes provided to dates should have zero time - e.g. be exact dates";

    private static readonly int[] GroupStarts = [0, 9, 14, 19, 24];
    private static readonly int[] GroupLengths = [8, 4, 4, 4, 12];

    // ---- UUID --------------------------------------------------------------------------

    /// <summary>32 hex digits, the hyphenated form, that in braces, or after "urn:uuid:".</summary>
    public static string? Uuid(string raw, out Guid value)
    {
        value = default;
        var body = raw.Length switch
        {
            32 or 36 => raw,
            38 when raw[0] == '{' && raw[^1] == '}' => raw[1..^1],
            45 when raw.StartsWith("urn:uuid:", StringComparison.Ordinal) => raw[9..],
            _ => null,
        };
        if (body is not null && WellFormedUuid(body) && Guid.TryParseExact(body, body.Length == 32 ? "N" : "D", out value))
            return null;
        return BadUuid + UuidProblem(raw);
    }

    private static bool WellFormedUuid(string body)
    {
        for (var i = 0; i < body.Length; i++)
        {
            var hyphen = body.Length == 36 && i is 8 or 13 or 18 or 23;
            if (hyphen ? body[i] != '-' : !char.IsAsciiHexDigit(body[i])) return false;
        }
        return true;
    }

    private static string UuidProblem(string raw)
    {
        var (body, offset, simple) = raw switch
        {
            _ when raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}' => (raw[1..^1], 1, false),
            _ when raw.StartsWith("urn:uuid:", StringComparison.Ordinal) => (raw[9..], 9, false),
            _ => (raw, 0, true),
        };
        var hyphens = 0;
        var bounds = new int[4];
        var index = 0; // counted in UTF-8 bytes, as the Python API counted
        foreach (var rune in body.EnumerateRunes())
        {
            if (rune.Value == '-')
            {
                if (hyphens < 4) bounds[hyphens] = index;
                hyphens++;
            }
            else if (!rune.IsAscii || !char.IsAsciiHexDigit((char)rune.Value))
            {
                return $"invalid character: found `{rune}` at {index + offset}";
            }
            index += rune.Utf8SequenceLength;
        }
        var length = Encoding.UTF8.GetByteCount(raw);
        if (hyphens == 0 && simple) return $"invalid length: found {length}";
        if (hyphens != 4) return $"invalid group count: expected 5, found {hyphens + 1}";
        for (var group = 0; group < 4; group++)
            if (bounds[group] != GroupStarts[group + 1] - 1)
                return $"invalid group length in group {group}: expected {GroupLengths[group]}, found {bounds[group] - GroupStarts[group]}";
        return $"invalid group length in group 4: expected 12, found {length - GroupStarts[4]}";
    }

    // ---- booleans and numbers ----------------------------------------------------------

    public static string? Bool(string raw, out bool value)
    {
        switch (raw.ToLowerInvariant())
        {
            case "1" or "true" or "t" or "yes" or "y" or "on":
                value = true;
                return null;
            case "0" or "false" or "f" or "no" or "n" or "off":
                value = false;
                return null;
            default:
                value = false;
                return BadBool;
        }
    }

    /// <summary>Whole numbers, also written " 12 ", "+12", "1_000" or "12.0"; out of range numbers are clamped.</summary>
    public static string? Int(string raw, out int value)
    {
        value = 0;
        var text = raw.Trim(' ', '\t', '\n', '\r', '\f', '\v');
        var digits = new StringBuilder(text.Length);
        var i = 0;
        var negative = false;
        if (i < text.Length && text[i] is '+' or '-') negative = text[i++] == '-';
        var start = i;
        for (; i < text.Length; i++)
        {
            if (char.IsAsciiDigit(text[i])) digits.Append(text[i]);
            else if (text[i] == '_' && i > start && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1])) continue;
            else break;
        }
        if (digits.Length == 0) return BadInt;
        if (i < text.Length)
        {
            // "12.0" is a whole number; "12.5" and "12." are not.
            if (text[i] != '.' || i + 1 == text.Length) return BadInt;
            for (var j = i + 1; j < text.Length; j++)
                if (text[j] != '0') return BadInt;
        }
        var magnitude = digits.ToString().TrimStart('0');
        if (magnitude.Length > 10 || !long.TryParse(magnitude.Length == 0 ? "0" : magnitude, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            number = long.MaxValue;
        if (negative) number = -number;
        value = (int)Math.Clamp(number, int.MinValue, int.MaxValue);
        return null;
    }

    // ---- dates and times ---------------------------------------------------------------

    /// <summary>YYYY-MM-DD; also a date and time (or a Unix timestamp) that falls on midnight.</summary>
    public static string? Date(string raw, out DateOnly value)
    {
        value = default;
        var asDate = DatePart(raw, out var year, out var month, out var day);
        if (asDate is null && raw.Length > 10) asDate = "unexpected extra characters at the end of the input";
        if (asDate is null)
        {
            if (year == 0) return "Input should be a valid date in the format YYYY-MM-DD, year 0 is out of range";
            value = new DateOnly(year, month, day);
            return null;
        }
        var problem = DateAndTime(raw, out var moment, out var time);
        if (problem is not null)
        {
            if (!Timestamp(raw, out moment, out time, out var range)) return BadDate + problem;
            if (range is not null) return BadDate + range;
        }
        if (time != TimeSpan.Zero) return Inexact;
        if (moment.Year == 0) return "Input should be a valid date in the format YYYY-MM-DD, year 0 is out of range";
        value = new DateOnly(moment.Year, moment.Month, moment.Day);
        return null;
    }

    /// <summary>A date and time as UTC: ISO 8601 (without an offset it is taken as UTC), a date, or a Unix timestamp.</summary>
    public static string? DateTime(string raw, out DateTime value)
    {
        value = default;
        var problem = DateAndTime(raw, out var moment, out var time, out var offset);
        if (problem is null)
        {
            if (moment.Year == 0) return BadDateTime + "year 0 is out of range";
            value = Utc(moment, time, offset ?? TimeSpan.Zero);
            return null;
        }
        if (Timestamp(raw, out moment, out time, out var range))
        {
            if (range is not null) return BadDateTime + range;
            value = Utc(moment, time, TimeSpan.Zero);
            return null;
        }
        var asDate = DatePart(raw, out var year, out var month, out var day);
        if (asDate is null && raw.Length > 10) asDate = "unexpected extra characters at the end of the input";
        if (asDate is not null) return BadDateTime + asDate;
        if (year == 0) return BadDateTime + "year 0 is out of range";
        value = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        return null;
    }

    private static DateTime Utc((int Year, int Month, int Day) date, TimeSpan time, TimeSpan offset)
    {
        var local = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Utc).Ticks + time.Ticks - offset.Ticks;
        return new DateTime(Math.Clamp(local, System.DateTime.MinValue.Ticks, System.DateTime.MaxValue.Ticks), DateTimeKind.Utc);
    }

    /// <summary>HH:MM, HH:MM:SS or with a fraction; a UTC offset after it is read and dropped.</summary>
    public static string? Time(string raw, out TimeOnly value)
    {
        value = default;
        var problem = TimePart(raw, 0, out var time, out _);
        if (problem is not null) return BadTime + problem;
        value = TimeOnly.FromTimeSpan(time);
        return null;
    }

    /// <summary>Seconds since midnight, as a JSON number.</summary>
    public static string? Time(double seconds, out TimeOnly value)
    {
        value = default;
        if (double.IsNaN(seconds) || seconds < 0) return BadTime + "time in seconds should be positive";
        if (seconds >= 86400) return BadTime + "numeric times may not exceed 86,399 seconds";
        value = TimeOnly.FromTimeSpan(TimeSpan.FromTicks((long)Math.Round(seconds * 1_000_000) * 10));
        return null;
    }

    private static string? DateAndTime(string raw, out (int Year, int Month, int Day) date, out TimeSpan time) =>
        DateAndTime(raw, out date, out time, out _);

    private static string? DateAndTime(string raw, out (int Year, int Month, int Day) date, out TimeSpan time, out TimeSpan? offset)
    {
        date = default;
        time = default;
        offset = null;
        var problem = DatePart(raw, out var year, out var month, out var day);
        if (problem is not null) return problem;
        if (raw.Length == 10) return "input is too short";
        if (raw[10] is not ('T' or 't' or ' ' or '_')) return "invalid datetime separator, expected `T`, `t`, `_` or space";
        problem = TimePart(raw, 11, out time, out offset);
        if (problem is not null) return problem;
        date = (year, month, day);
        return null;
    }

    private static bool Digit(string text, int at, out int digit)
    {
        digit = at < text.Length ? text[at] - '0' : -1;
        return digit is >= 0 and <= 9;
    }

    private static string? DatePart(string raw, out int year, out int month, out int day)
    {
        year = month = day = 0;
        if (raw.Length < 10) return "input is too short";
        for (var i = 0; i < 4; i++)
        {
            if (!Digit(raw, i, out var digit)) return "invalid character in year";
            year = year * 10 + digit;
        }
        if (raw[4] != '-') return "invalid date separator, expected `-`";
        if (!Digit(raw, 5, out var m1) || !Digit(raw, 6, out var m2)) return "invalid character in month";
        if (raw[7] != '-') return "invalid date separator, expected `-`";
        if (!Digit(raw, 8, out var d1) || !Digit(raw, 9, out var d2)) return "invalid character in day";
        month = m1 * 10 + m2;
        day = d1 * 10 + d2;
        if (month is < 1 or > 12) return "month value is outside expected range of 1-12";
        var leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
        var longest = month switch { 2 => leap ? 29 : 28, 4 or 6 or 9 or 11 => 30, _ => 31 };
        return day < 1 || day > longest ? "day value is outside expected range" : null;
    }

    private static string? TimePart(string raw, int at, out TimeSpan time, out TimeSpan? offset)
    {
        time = default;
        offset = null;
        if (raw.Length - at < 5) return "input is too short";
        if (!Digit(raw, at, out var h1) || !Digit(raw, at + 1, out var h2)) return "invalid character in hour";
        if (raw[at + 2] != ':') return "invalid time separator, expected `:`";
        if (!Digit(raw, at + 3, out var m1) || !Digit(raw, at + 4, out var m2)) return "invalid character in minute";
        int hour = h1 * 10 + h2, minute = m1 * 10 + m2, second = 0, micro = 0;
        if (hour > 23) return "hour value is outside expected range of 0-23";
        if (minute > 59) return "minute value is outside expected range of 0-59";
        var position = at + 5;
        if (position < raw.Length && raw[position] == ':')
        {
            if (!Digit(raw, position + 1, out var s1) || !Digit(raw, position + 2, out var s2)) return "invalid character in second";
            second = s1 * 10 + s2;
            if (second > 59) return "second value is outside expected range of 0-59";
            position += 3;
            if (position < raw.Length && raw[position] is '.' or ',')
            {
                position++;
                var count = 0;
                for (; Digit(raw, position, out var digit); position++, count++)
                    if (count < 6) micro = micro * 10 + digit; // further digits are dropped
                if (count == 0) return "second fraction digits missing after `.`";
                for (; count < 6; count++) micro *= 10;
            }
        }
        if (position < raw.Length)
        {
            var mark = raw[position++];
            if (mark is 'Z' or 'z')
            {
                offset = TimeSpan.Zero;
            }
            else
            {
                if (mark is not ('+' or '-' or '−')) return "invalid timezone sign";
                if (!Digit(raw, position, out var o1) || !Digit(raw, position + 1, out var o2)) return "invalid timezone hour";
                int n1;
                if (position + 2 < raw.Length && raw[position + 2] == ':')
                {
                    position += 3;
                    if (!Digit(raw, position, out n1)) return "invalid timezone minute";
                }
                else if (Digit(raw, position + 2, out n1))
                {
                    position += 2;
                }
                else
                {
                    return "invalid timezone minute";
                }
                if (!Digit(raw, position + 1, out var n2)) return "invalid timezone minute";
                var minutes = n1 * 10 + n2;
                if (minutes >= 60) return "timezone minute value is outside expected range of 0-59";
                var seconds = (o1 * 10 + o2) * 3600 + minutes * 60;
                if (seconds >= 24 * 3600) return "timezone offset must be less than 24 hours";
                offset = TimeSpan.FromSeconds(mark == '+' ? seconds : -seconds);
                position += 2;
            }
            if (position < raw.Length) return "unexpected extra characters at the end of the input";
        }
        time = new TimeSpan(0, hour, minute, second) + TimeSpan.FromTicks(micro * 10L);
        return null;
    }

    /// <summary>
    /// A number of seconds since 1970 (milliseconds when it is very large), with or without a
    /// fraction. False when the text is not such a number; <paramref name="range"/> is set when
    /// the moment lies outside the years 1600-9999.
    /// </summary>
    private static bool Timestamp(string raw, out (int Year, int Month, int Day) date, out TimeSpan time, out string? range)
    {
        date = default;
        time = default;
        range = null;
        var i = 0;
        var negative = false;
        if (i < raw.Length && raw[i] is '+' or '-') negative = raw[i++] == '-';
        var whole = 0L;
        var digits = 0;
        for (; Digit(raw, i, out var digit); i++, digits++)
        {
            if (whole > (long.MaxValue - digit) / 10) return false;
            whole = whole * 10 + digit;
        }
        if (digits == 0) return false;
        var fraction = 0.0;
        if (i < raw.Length)
        {
            if (raw[i] != '.') return false;
            var scale = 0.1;
            var count = 0;
            for (i++; Digit(raw, i, out var digit); i++, count++, scale /= 10) fraction += digit * scale;
            if (count == 0 || i < raw.Length) return false;
        }
        var seconds = negative ? -whole : whole;
        var micro = (long)Math.Round(fraction * 1_000_000);
        if (negative) micro = -micro;
        if (Math.Abs(seconds) > 20_000_000_000)
        {
            // Milliseconds.
            micro = seconds % 1000 * 1000 + micro / 1000;
            seconds /= 1000;
        }
        if (micro < 0)
        {
            seconds -= 1;
            micro += 1_000_000;
        }
        const long Year1600 = -11_676_096_000, Year9999 = 253_402_300_799;
        if (seconds < Year1600) range = "dates before 1600 are not supported as unix timestamps";
        else if (seconds > Year9999) range = "dates after 9999 are not supported as unix timestamps";
        if (range is not null) return true;
        var moment = System.DateTime.UnixEpoch.AddSeconds(seconds);
        date = (moment.Year, moment.Month, moment.Day);
        time = moment.TimeOfDay + TimeSpan.FromTicks(micro * 10);
        return true;
    }
}
