using System.Globalization;
using Planwise.Core;

namespace Planwise.Http;

/// <summary>
/// Query-string parameters with FastAPI's validation: a bad value answers 422
/// validation_failed naming the parameter (and the index for repeated ones, e.g. status.0).
/// </summary>
public sealed class Query(HttpContext http)
{
    private readonly IQueryCollection _q = http.Request.Query;

    public static AppError Invalid(string field, string problem) => RequestBody.Invalid(field, problem);

    public string? Str(string name, int? maxLength = null)
    {
        if (!_q.TryGetValue(name, out var values) || values.Count == 0) return null;
        var value = values[^1];
        if (maxLength is not null && value is not null && value.Length > maxLength)
            throw Invalid(name, $"String should have at most {maxLength} characters");
        return value;
    }

    public string Str(string name, string fallback, int? maxLength = null) => Str(name, maxLength) ?? fallback;

    public List<string> List(string name) =>
        _q.TryGetValue(name, out var values) ? values.Where(v => v is not null).Select(v => v!).ToList() : [];

    public Guid? Guid(string name)
    {
        var raw = Str(name);
        if (raw is null) return null;
        return Text.ParseGuid(raw) ?? throw Invalid(name, "Input should be a valid UUID");
    }

    public List<Guid> GuidList(string name)
    {
        var raw = List(name);
        var result = new List<Guid>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
            result.Add(Text.ParseGuid(raw[i]) ?? throw Invalid($"{name}.{i}", "Input should be a valid UUID"));
        return result;
    }

    public List<string> EnumList(string name, params string[] allowed)
    {
        var raw = List(name);
        for (var i = 0; i < raw.Count; i++)
            if (!allowed.Contains(raw[i]))
                throw Invalid($"{name}.{i}", "Input should be " + string.Join(", ", allowed.Select(a => $"'{a}'")));
        return raw;
    }

    public string? Enum(string name, params string[] allowed)
    {
        var raw = Str(name);
        if (raw is not null && !allowed.Contains(raw))
            throw Invalid(name, "Input should be " + string.Join(", ", allowed.Select(a => $"'{a}'")));
        return raw;
    }

    public List<int> IntList(string name)
    {
        var raw = List(name);
        var result = new List<int>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
            result.Add(int.TryParse(raw[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v)
                ? v : throw Invalid($"{name}.{i}", "Input should be a valid integer, unable to parse string as an integer"));
        return result;
    }

    public int? Int(string name, int? min = null, int? max = null)
    {
        var raw = Str(name);
        if (raw is null) return null;
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v))
            throw Invalid(name, "Input should be a valid integer, unable to parse string as an integer");
        if (min is not null && v < min) throw Invalid(name, $"Input should be greater than or equal to {min}");
        if (max is not null && v > max) throw Invalid(name, $"Input should be less than or equal to {max}");
        return v;
    }

    public int Int(string name, int fallback, int? min = null, int? max = null) => Int(name, min, max) ?? fallback;

    public bool Bool(string name, bool fallback = false)
    {
        var raw = Str(name);
        if (raw is null) return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "t" or "yes" or "y" or "on" => true,
            "0" or "false" or "f" or "no" or "n" or "off" => false,
            _ => throw Invalid(name, "Input should be a valid boolean, unable to interpret input"),
        };
    }

    public DateOnly? Date(string name)
    {
        var raw = Str(name);
        if (raw is null) return null;
        return DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw Invalid(name, "Input should be a valid date or datetime, input is too short");
    }
}
