using Planwise.Core;

namespace Planwise.Http;

/// <summary>
/// Query-string parameters with FastAPI's validation: a bad value answers 422
/// validation_failed naming the parameter (and the index for repeated ones, e.g. status.0).
///
/// A route with several checked parameters reads them through <see cref="Collect"/> and then
/// calls <see cref="Check"/>: every bad parameter is reported in one answer, in the order
/// read, before the route looks anything up.
/// </summary>
public sealed class Query(HttpContext http)
{
    private readonly IQueryCollection _q = http.Request.Query;
    private List<object?>? _problems;

    /// <summary>A reader that notes bad values (returning null or the fallback) until <see cref="Check"/>.</summary>
    public static Query Collect(HttpContext http) => new(http) { _problems = [] };

    public static AppError Invalid(string field, string problem) => RequestBody.Invalid(field, problem);

    /// <summary>A path UUID; a malformed one answers 422 naming the path parameter.</summary>
    public static Guid PathGuid(string raw, string name) =>
        Inputs.Uuid(raw, out var id) is { } problem ? throw Invalid(name, problem) : id;

    /// <summary>"Input should be 'a', 'b' or 'c'".</summary>
    public static string OneOf(IReadOnlyList<string> allowed)
    {
        var quoted = allowed.Select(a => $"'{a}'").ToList();
        return "Input should be " + (quoted.Count > 1 ? string.Join(", ", quoted.Take(quoted.Count - 1)) + " or " + quoted[^1] : quoted[0]);
    }

    /// <summary>A problem found outside the query string (a path value), listed with the rest.</summary>
    public void Note(string field, string problem) => Fail(field, problem);

    private void Fail(string field, string problem)
    {
        if (_problems is null) throw Invalid(field, problem);
        _problems.Add(new Dictionary<string, object?> { ["field"] = field, ["problem"] = problem });
    }

    /// <summary>Answers 422 with everything noted so far.</summary>
    public void Check()
    {
        if (_problems is { Count: > 0 })
            throw new AppError("validation_failed", details: new Dictionary<string, object?> { ["fields"] = _problems });
    }

    /// <summary>
    /// Reads several parameters and reports every bad one in a single 422, in the order given,
    /// as FastAPI does when more than one parameter of a route is wrong.
    /// </summary>
    public static void All(params Action[] reads)
    {
        var fields = new List<object?>();
        foreach (var read in reads)
        {
            try
            {
                read();
            }
            catch (AppError error) when (error.Code == "validation_failed"
                && error.Details is IDictionary<string, object?> details
                && details.TryGetValue("fields", out var found) && found is System.Collections.IEnumerable list)
            {
                foreach (var field in list) fields.Add(field);
            }
        }
        if (fields.Count > 0)
            throw new AppError("validation_failed", details: new Dictionary<string, object?> { ["fields"] = fields });
    }

    public string? Str(string name, int? maxLength = null)
    {
        if (!_q.TryGetValue(name, out var values) || values.Count == 0) return null;
        var value = values[^1];
        if (maxLength is not null && value is not null && Text.CodePoints(value) > maxLength)
        {
            Fail(name, $"String should have at most {maxLength} characters");
            return null;
        }
        return value;
    }

    public string Str(string name, string fallback, int? maxLength = null) => Str(name, maxLength) ?? fallback;

    /// <summary>A text parameter that must be sent ("Field required" when it is not).</summary>
    public string? RequiredStr(string name, int? minLength = null, int? maxLength = null)
    {
        if (!_q.ContainsKey(name))
        {
            Fail(name, "Field required");
            return null;
        }
        var value = Str(name, maxLength);
        if (value is not null && minLength is not null && Text.CodePoints(value) < minLength)
        {
            Fail(name, $"String should have at least {minLength} character{(minLength == 1 ? "" : "s")}");
            return null;
        }
        return value;
    }

    public List<string> List(string name) =>
        _q.TryGetValue(name, out var values) ? values.Where(v => v is not null).Select(v => v!).ToList() : [];

    public Guid? Guid(string name)
    {
        var raw = Str(name);
        if (raw is null) return null;
        if (Inputs.Uuid(raw, out var id) is not { } problem) return id;
        Fail(name, problem);
        return null;
    }

    public List<Guid> GuidList(string name)
    {
        var raw = List(name);
        var result = new List<Guid>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            if (Inputs.Uuid(raw[i], out var id) is { } problem) Fail($"{name}.{i}", problem);
            else result.Add(id);
        }
        return result;
    }

    public List<string> EnumList(string name, params string[] allowed)
    {
        var raw = List(name);
        for (var i = 0; i < raw.Count; i++)
            if (!allowed.Contains(raw[i])) Fail($"{name}.{i}", OneOf(allowed));
        return raw;
    }

    public string? Enum(string name, params string[] allowed)
    {
        var raw = Str(name);
        if (raw is null || allowed.Contains(raw)) return raw;
        Fail(name, OneOf(allowed));
        return null;
    }

    public List<int> IntList(string name)
    {
        var raw = List(name);
        var result = new List<int>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            if (Inputs.Int(raw[i], out var v) is { } problem) Fail($"{name}.{i}", problem);
            else result.Add(v);
        }
        return result;
    }

    public int? Int(string name, int? min = null, int? max = null)
    {
        var raw = Str(name);
        if (raw is null) return null;
        string? problem;
        if ((problem = Inputs.Int(raw, out var v)) is null)
        {
            if (min is not null && v < min) problem = $"Input should be greater than or equal to {min}";
            else if (max is not null && v > max) problem = $"Input should be less than or equal to {max}";
            else return v;
        }
        Fail(name, problem);
        return null;
    }

    public int Int(string name, int fallback, int? min = null, int? max = null) => Int(name, min, max) ?? fallback;

    /// <summary>The furthest <c>offset</c> a paged list takes. No real list is this long.</summary>
    public const int MaxOffset = 1_000_000;

    /// <summary>The <c>offset</c> of a paged list: 0 to <see cref="MaxOffset"/>, default 0.</summary>
    public int Offset(string name = "offset") => Int(name, 0, min: 0, max: MaxOffset);

    public bool Bool(string name, bool fallback = false)
    {
        var raw = Str(name);
        if (raw is null) return fallback;
        if (Inputs.Bool(raw, out var value) is not { } problem) return value;
        Fail(name, problem);
        return fallback;
    }

    public DateOnly? Date(string name)
    {
        var raw = Str(name);
        if (raw is null) return null;
        if (Inputs.Date(raw, out var value) is not { } problem) return value;
        Fail(name, problem);
        return null;
    }

    /// <summary>A date that must be sent ("Field required" when it is not).</summary>
    public DateOnly RequiredDate(string name)
    {
        if (Str(name) is null)
        {
            Fail(name, "Field required");
            return default;
        }
        return Date(name) ?? default;
    }

    /// <summary>A moment: ISO 8601, a date, or a Unix timestamp.</summary>
    public DateTime? Moment(string name)
    {
        var raw = Str(name);
        if (raw is null) return null;
        if (Inputs.DateTime(raw, out var value) is not { } problem) return value;
        Fail(name, problem);
        return null;
    }
}
