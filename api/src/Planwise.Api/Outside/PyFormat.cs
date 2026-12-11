using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Planwise.Outside;

/// <summary>
/// Text written the way the Python release wrote it, where that text is sent to an outside
/// service or shown to a person: <c>json.dumps</c> (the JSON Schema inside a prompt, the list of
/// names sent with a piece of audio) and <c>str()</c> of a decoded JSON value (a vendor's error
/// body quoted in a message). Keeping these identical keeps prompts and messages identical.
/// </summary>
public static class PyFormat
{
    public enum Style
    {
        /// <summary>json.dumps(value): ", " and ": ".</summary>
        Spaced,
        /// <summary>json.dumps(value, separators=(",", ":")).</summary>
        Compact,
        /// <summary>json.dumps(value, indent=2).</summary>
        Indented,
    }

    /// <summary>The first <paramref name="max"/> characters, counted as Python counts them (code points).</summary>
    public static string Cut(string value, int max)
    {
        if (value.Length <= max) return value;
        var index = 0;
        for (var count = 0; count < max && index < value.Length; count++)
            index += char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]) ? 2 : 1;
        return value[..index];
    }

    /// <summary>Python's truth test of a decoded JSON value: None, false, 0, "", [] and {} are false.</summary>
    public static bool Truthy(JsonElement? value)
    {
        if (value is not { } v) return false;
        return v.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
            JsonValueKind.True => true,
            JsonValueKind.Number => !(v.TryGetDouble(out var number) && number == 0),
            JsonValueKind.String => v.GetString()!.Length > 0,
            JsonValueKind.Array => v.GetArrayLength() > 0,
            _ => v.EnumerateObject().Any(),
        };
    }

    /// <summary>An object's members as Python's dict holds them: a repeated name keeps its first place and its last value.</summary>
    public static List<KeyValuePair<string, JsonElement>> Members(JsonElement value)
    {
        var result = new List<KeyValuePair<string, JsonElement>>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var member in value.EnumerateObject())
        {
            if (index.TryGetValue(member.Name, out var at)) result[at] = new(member.Name, member.Value);
            else
            {
                index[member.Name] = result.Count;
                result.Add(new(member.Name, member.Value));
            }
        }
        return result;
    }

    /// <summary>dict.get(name): the member, or null when it is missing or the value is not an object.</summary>
    public static JsonElement? Get(JsonElement? value, string name)
    {
        if (value is not { ValueKind: JsonValueKind.Object } v) return null;
        JsonElement? found = null;
        foreach (var member in v.EnumerateObject())
            if (member.NameEquals(name)) found = member.Value;
        return found;
    }

    /// <summary>Python's str(value).</summary>
    public static string Str(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : Repr(value);

    /// <summary>Python's repr(value) for a decoded JSON value.</summary>
    public static string Repr(JsonElement value)
    {
        var text = new StringBuilder();
        WriteRepr(text, value);
        return text.ToString();
    }

    private static void WriteRepr(StringBuilder text, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined: text.Append("None"); break;
            case JsonValueKind.True: text.Append("True"); break;
            case JsonValueKind.False: text.Append("False"); break;
            case JsonValueKind.Number: text.Append(Number(value)); break;
            case JsonValueKind.String: WriteStringRepr(text, value.GetString()!); break;
            case JsonValueKind.Array:
            {
                text.Append('[');
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) text.Append(", ");
                    first = false;
                    WriteRepr(text, item);
                }
                text.Append(']');
                break;
            }
            default:
            {
                text.Append('{');
                var first = true;
                foreach (var (name, member) in Members(value))
                {
                    if (!first) text.Append(", ");
                    first = false;
                    WriteStringRepr(text, name);
                    text.Append(": ");
                    WriteRepr(text, member);
                }
                text.Append('}');
                break;
            }
        }
    }

    private static bool Printable(Rune rune) => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
        or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.SpaceSeparator);

    private static void WriteStringRepr(StringBuilder text, string value)
    {
        var quote = value.Contains('\'') && !value.Contains('"') ? '"' : '\'';
        text.Append(quote);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == quote || ch == '\\') text.Append('\\').Append(ch);
            else if (ch == '\n') text.Append("\\n");
            else if (ch == '\r') text.Append("\\r");
            else if (ch == '\t') text.Append("\\t");
            else if (Rune.TryGetRuneAt(value, i, out var rune))
            {
                if (Printable(rune)) text.Append(rune.ToString());
                else if (rune.Value < 0x100) text.Append(CultureInfo.InvariantCulture, $"\\x{rune.Value:x2}");
                else if (rune.Value < 0x10000) text.Append(CultureInfo.InvariantCulture, $"\\u{rune.Value:x4}");
                else text.Append(CultureInfo.InvariantCulture, $"\\U{rune.Value:x8}");
                i += rune.Utf16SequenceLength - 1;
            }
            else text.Append(CultureInfo.InvariantCulture, $"\\u{(int)ch:x4}"); // a lone surrogate
        }
        text.Append(quote);
    }

    /// <summary>A JSON number as Python prints it: whole numbers as they are, others as repr(float).</summary>
    private static string Number(JsonElement value)
    {
        var raw = value.GetRawText();
        if (raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0 && BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
            return whole.ToString(CultureInfo.InvariantCulture);
        return Float(double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture));
    }

    /// <summary>repr(float): the shortest digits that read back the same; an exponent below 1e-4 and from 1e16.</summary>
    public static string Float(double value)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        if (value == 0) return double.IsNegative(value) ? "-0.0" : "0.0";
        var sign = value < 0 ? "-" : "";
        // "E16" always has an exponent; "R" gives the shortest digits. Take the digits from "R".
        var shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponent = 0;
        var mantissa = shortest;
        var e = shortest.IndexOf('E');
        if (e >= 0)
        {
            mantissa = shortest[..e];
            exponent = int.Parse(shortest[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }
        var point = mantissa.IndexOf('.');
        var digits = point < 0 ? mantissa : mantissa.Remove(point, 1);
        // The value is 0.<digits> x 10^decimalPoint.
        var decimalPoint = (point < 0 ? mantissa.Length : point) + exponent;
        var leading = digits.Length - digits.TrimStart('0').Length;
        digits = digits.TrimStart('0');
        decimalPoint -= leading;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        if (decimalPoint is > 16 or < -3)
        {
            var power = decimalPoint - 1;
            var body = digits.Length == 1 ? digits : digits[..1] + "." + digits[1..];
            return $"{sign}{body}e{(power < 0 ? "-" : "+")}{Math.Abs(power).ToString("00", CultureInfo.InvariantCulture)}";
        }
        if (decimalPoint <= 0) return $"{sign}0.{new string('0', -decimalPoint)}{digits}";
        if (decimalPoint >= digits.Length) return $"{sign}{digits}{new string('0', decimalPoint - digits.Length)}.0";
        return $"{sign}{digits[..decimalPoint]}.{digits[decimalPoint..]}";
    }

    /// <summary>Python's json.dumps(value, ensure_ascii=False) in one of its three layouts.</summary>
    public static string JsonDumps(JsonElement value, Style style = Style.Spaced)
    {
        var text = new StringBuilder();
        WriteJson(text, value, style, 0);
        return text.ToString();
    }

    public static string JsonDumps(object? value, Style style = Style.Spaced) =>
        JsonDumps(JsonSerializer.SerializeToElement(value, Core.Json.Options), style);

    private static void WriteJson(StringBuilder text, JsonElement value, Style style, int depth)
    {
        void NewLine(int level)
        {
            if (style == Style.Indented) text.Append('\n').Append(' ', level * 2);
        }
        var itemSeparator = style == Style.Spaced ? ", " : ",";
        var keySeparator = style == Style.Compact ? ":" : ": ";
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined: text.Append("null"); break;
            case JsonValueKind.True: text.Append("true"); break;
            case JsonValueKind.False: text.Append("false"); break;
            case JsonValueKind.Number: text.Append(Number(value)); break;
            case JsonValueKind.String: WriteJsonString(text, value.GetString()!); break;
            case JsonValueKind.Array:
            {
                if (value.GetArrayLength() == 0)
                {
                    text.Append("[]");
                    break;
                }
                text.Append('[');
                var first = true;
                foreach (var item in value.EnumerateArray())
                {
                    if (!first) text.Append(itemSeparator);
                    first = false;
                    NewLine(depth + 1);
                    WriteJson(text, item, style, depth + 1);
                }
                NewLine(depth);
                text.Append(']');
                break;
            }
            default:
            {
                var members = Members(value);
                if (members.Count == 0)
                {
                    text.Append("{}");
                    break;
                }
                text.Append('{');
                var first = true;
                foreach (var (name, member) in members)
                {
                    if (!first) text.Append(itemSeparator);
                    first = false;
                    NewLine(depth + 1);
                    WriteJsonString(text, name);
                    text.Append(keySeparator);
                    WriteJson(text, member, style, depth + 1);
                }
                NewLine(depth);
                text.Append('}');
                break;
            }
        }
    }

    private static void WriteJsonString(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (ch < 0x20) text.Append(CultureInfo.InvariantCulture, $"\\u{(int)ch:x4}");
                    else text.Append(ch);
                    break;
            }
        }
        text.Append('"');
    }
}
