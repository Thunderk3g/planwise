namespace Planwise.Http;

/// <summary>
/// Where a body stops being JSON, counted as the Python API counted it (the position its
/// JSON reader reported, in characters). The API names that position as the field of the
/// "JSON decode error" problem, so a client that sent broken JSON sees the same answer.
/// </summary>
public static class JsonPosition
{
    private sealed class Stop(int at) : Exception
    {
        public int At { get; } = at;
    }

    /// <summary>The position of the first error, or null when the text reads as JSON.</summary>
    public static int? Find(string text)
    {
        int at;
        try
        {
            var end = Value(text, Blank(text, 0));
            end = Blank(text, end);
            if (end == text.Length) return null;
            at = end; // extra data
        }
        catch (Stop stop)
        {
            at = stop.At;
        }
        // Counted in characters, not UTF-16 units.
        var pairs = 0;
        for (var i = 0; i + 1 < at && i + 1 < text.Length; i++)
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1])) pairs++;
        return at - pairs;
    }

    private static bool IsBlank(char c) => c is ' ' or '\t' or '\n' or '\r';

    private static int Blank(string s, int at)
    {
        while (at < s.Length && IsBlank(s[at])) at++;
        return at;
    }

    private static bool Digit(string s, int at) => at < s.Length && s[at] is >= '0' and <= '9';

    private static bool Word(string s, int at, string word) => string.CompareOrdinal(s, at, word, 0, word.Length) == 0;

    /// <summary>Reads one value that starts at <paramref name="at"/>; returns where it ends.</summary>
    private static int Value(string s, int at)
    {
        if (at >= s.Length) throw new Stop(at);
        switch (s[at])
        {
            case '"': return Text(s, at + 1);
            case '{': return Object(s, at + 1);
            case '[': return Array(s, at + 1);
            case 'n' when Word(s, at, "null"): return at + 4;
            case 't' when Word(s, at, "true"): return at + 4;
            case 'f' when Word(s, at, "false"): return at + 5;
            case 'N' when Word(s, at, "NaN"): return at + 3;
            case 'I' when Word(s, at, "Infinity"): return at + 8;
            case '-' when Word(s, at, "-Infinity"): return at + 9;
        }
        return Number(s, at);
    }

    private static int Number(string s, int start)
    {
        var at = start;
        if (s[at] == '-')
        {
            at++;
            if (at >= s.Length) throw new Stop(start);
        }
        if (s[at] is >= '1' and <= '9')
        {
            at++;
            while (Digit(s, at)) at++;
        }
        else if (s[at] == '0') at++;
        else throw new Stop(start);
        if (at < s.Length && s[at] == '.' && Digit(s, at + 1))
        {
            at += 2;
            while (Digit(s, at)) at++;
        }
        if (at + 1 < s.Length && s[at] is 'e' or 'E')
        {
            var exponent = at;
            at++;
            if (at + 1 < s.Length && s[at] is '-' or '+') at++;
            while (Digit(s, at)) at++;
            if (!Digit(s, at - 1)) at = exponent;
        }
        return at;
    }

    /// <summary>A string whose opening quote is just before <paramref name="at"/>.</summary>
    private static int Text(string s, int at)
    {
        var begin = at - 1;
        while (true)
        {
            if (at >= s.Length) throw new Stop(begin); // unterminated
            var c = s[at];
            if (c == '"') return at + 1;
            if (c <= '\u001f') throw new Stop(at); // a control character
            if (c != '\\')
            {
                at++;
                continue;
            }
            at++;
            if (at >= s.Length) throw new Stop(begin);
            if (s[at] != 'u')
            {
                if (s[at] is not ('"' or '\\' or '/' or 'b' or 'f' or 'n' or 'r' or 't')) throw new Stop(at - 1);
                at++;
                continue;
            }
            var end = at + 5;
            if (end >= s.Length) throw new Stop(at);
            for (var i = at + 1; i < end; i++)
                if (!Uri.IsHexDigit(s[i])) throw new Stop(at);
            at = end;
        }
    }

    private static int Object(string s, int at)
    {
        at = Blank(s, at);
        if (at < s.Length && s[at] == '}') return at + 1;
        while (true)
        {
            if (at >= s.Length || s[at] != '"') throw new Stop(at); // a property name is expected
            at = Blank(s, Text(s, at + 1));
            if (at >= s.Length || s[at] != ':') throw new Stop(at);
            at = Blank(s, Value(s, Blank(s, at + 1)));
            if (at < s.Length && s[at] == '}') return at + 1;
            if (at >= s.Length || s[at] != ',') throw new Stop(at);
            at = Blank(s, at + 1);
        }
    }

    private static int Array(string s, int at)
    {
        at = Blank(s, at);
        if (at < s.Length && s[at] == ']') return at + 1;
        while (true)
        {
            at = Blank(s, Value(s, at));
            if (at < s.Length && s[at] == ']') return at + 1;
            if (at >= s.Length || s[at] != ',') throw new Stop(at);
            at = Blank(s, at + 1);
        }
    }
}
