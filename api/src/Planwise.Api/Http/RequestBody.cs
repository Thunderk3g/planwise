using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwise.Core;

namespace Planwise.Http;

/// <summary>A PATCH body: the parsed values and the JSON names of the fields that were sent.</summary>
public sealed record Patch<T>(T Value, IReadOnlySet<string> Present) where T : class
{
    /// <summary>True when the field was in the body (even if it was null).</summary>
    public bool Has(string jsonName) => Present.Contains(jsonName);
}

/// <summary>
/// Reads JSON request bodies the way the Python API did with Pydantic: unknown fields are
/// ignored, wrong types and failed rules answer 422 validation_failed with
/// <c>details.fields = [{field, problem}]</c>.
///
/// Request records use PascalCase properties (sent as snake_case), DataAnnotations for rules
/// ([MaxLength], [Range], [AllowedValues], [MinLength]) and C# <c>required</c> for required
/// fields. Nested request records and lists of them are validated too.
/// </summary>
public static class RequestBody
{
    private const string NotAnObject = "Input should be a valid dictionary or object to extract fields from";

    /// <summary>
    /// The body as JSON. As the Python API read it: nothing sent is a missing body; a body
    /// that does not say it is JSON (a Content-Type other than application/json or
    /// application/*+json) is not read as JSON at all; broken JSON names the position where
    /// it stops making sense. These problems are about the whole body: their field is "".
    /// </summary>
    public static async Task<JsonNode?> ReadNodeAsync(HttpContext http)
    {
        using var buffer = new MemoryStream();
        await http.Request.Body.CopyToAsync(buffer, http.RequestAborted);
        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        if (bytes.Length == 0) throw Invalid("", "Field required");
        if (!SaysJson(http.Request.ContentType)) throw Invalid("", NotAnObject);
        try
        {
            return JsonNode.Parse(bytes.Span);
        }
        catch (JsonException)
        {
            var at = JsonPosition.Find(System.Text.Encoding.UTF8.GetString(bytes.Span)) ?? 0;
            throw Invalid(at.ToString(CultureInfo.InvariantCulture), "JSON decode error");
        }
    }

    private static bool SaysJson(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return true;
        var media = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        var slash = media.IndexOf('/');
        if (slash < 0 || media[..slash] != "application") return false;
        var subtype = media[(slash + 1)..];
        return subtype == "json" || subtype.EndsWith("+json", StringComparison.Ordinal);
    }

    public static async Task<T> ReadAsync<T>(HttpContext http) where T : class
    {
        var node = await ReadNodeAsync(http);
        return Convert<T>(node);
    }

    public static async Task<Patch<T>> ReadPatchAsync<T>(HttpContext http) where T : class
    {
        var node = await ReadNodeAsync(http);
        var value = Convert<T>(node);
        // Only fields the request type knows count as sent: anything else in the body is ignored.
        var known = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(JsonName).ToHashSet(StringComparer.Ordinal);
        var present = node is JsonObject obj ? obj.Select(kv => kv.Key).Where(known.Contains).ToHashSet() : [];
        return new Patch<T>(value, present);
    }

    public static T Convert<T>(JsonNode? node) where T : class
    {
        if (node is null) throw Invalid("", NotAnObject);
        // Types first, as Pydantic checked them: every wrong or missing field is reported at
        // once, and values it accepted in another spelling ("12", "yes", a date with a zero
        // time) are rewritten to the plain form before the body is read.
        var shape = new List<Dictionary<string, object?>>();
        var wrong = false;
        Shape(node, typeof(T), false, "", shape, ref wrong, replace: null);
        if (wrong)
            throw new AppError("validation_failed", details: new Dictionary<string, object?> { ["fields"] = shape });
        T? value;
        try
        {
            value = node.Deserialize<T>(Json.Options);
        }
        catch (JsonException ex)
        {
            var path = (ex.Path ?? "$").TrimStart('$').TrimStart('.');
            var problem = ex.Message.Contains("missing required properties", StringComparison.OrdinalIgnoreCase)
                ? "Field required" : "Input should be a valid value";
            var field = path.Length > 0 ? path : MissingField(ex.Message) ?? "body";
            throw Invalid(field, problem);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or FormatException)
        {
            throw Invalid("body", "Input should be a valid value");
        }
        if (value is null) throw Invalid("body", "Field required");
        var errors = new List<Dictionary<string, object?>>();
        Validate(value, "", errors);
        if (errors.Count > 0)
            throw new AppError("validation_failed", details: new Dictionary<string, object?> { ["fields"] = errors });
        return value;
    }

    // ---- the shape of a body: JSON types against the request type ----------------------

    private static readonly object Bad = new();
    private static readonly NullabilityInfoContext Nullability = new();

    private static void Note(List<Dictionary<string, object?>> errors, string field, string problem) =>
        errors.Add(new Dictionary<string, object?> { ["field"] = field, ["problem"] = problem });

    private static bool AllowsNull(PropertyInfo property)
    {
        if (System.Nullable.GetUnderlyingType(property.PropertyType) is not null) return true;
        if (property.PropertyType.IsValueType) return false;
        lock (Nullability) return Nullability.Create(property).WriteState != NullabilityState.NotNull;
    }

    private static bool MustBeSent(PropertyInfo property, Type owner)
    {
        if (property.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), true)
            || property.IsDefined(typeof(System.Text.Json.Serialization.JsonRequiredAttribute), true)
            || property.IsDefined(typeof(RequiredAttribute), true)) return true;
        // Positional records: a constructor parameter without a default.
        var constructor = owner.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        var parameter = constructor?.GetParameters().FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
        return parameter is { HasDefaultValue: false };
    }

    /// <summary>
    /// Checks one JSON value against a CLR type. Returns the value as the type would hold it
    /// (for the rules), <see cref="Bad"/> when it does not fit; <paramref name="replace"/>
    /// rewrites the value in its parent when it was accepted in another spelling.
    /// </summary>
    private static object? Shape(JsonNode? node, Type type, bool allowsNull, string field,
        List<Dictionary<string, object?>> errors, ref bool wrong, Action<JsonNode?>? replace, PropertyInfo? property = null)
    {
        type = System.Nullable.GetUnderlyingType(type) ?? type;
        object? Fail(string problem, ref bool flag)
        {
            flag = true;
            Note(errors, field, problem);
            return Bad;
        }
        var literal = Literal(property, out var allowed);
        var kind = node?.GetValueKind() ?? JsonValueKind.Null;
        if (kind == JsonValueKind.Null && allowsNull) return null;
        var token = kind == JsonValueKind.Number ? node!.ToJsonString() : "";
        var text = kind == JsonValueKind.String ? node!.GetValue<string>() : "";

        if (type == typeof(string))
        {
            if (kind != JsonValueKind.String) return Fail(literal ?? "Input should be a valid string", ref wrong);
            return allowed is not null && !allowed.Contains(text) ? Fail(literal!, ref wrong) : text;
        }
        if (type == typeof(bool))
        {
            switch (kind)
            {
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.String when Inputs.Bool(text, out var flag) is null:
                    replace?.Invoke(JsonValue.Create(flag));
                    return flag;
                case JsonValueKind.Number when double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n is 0 or 1:
                    replace?.Invoke(JsonValue.Create(n == 1));
                    return n == 1;
                case JsonValueKind.String or JsonValueKind.Number: return Fail(Inputs.BadBool, ref wrong);
                default: return Fail("Input should be a valid boolean", ref wrong);
            }
        }
        if (type == typeof(int) || type == typeof(long) || type == typeof(short))
        {
            switch (kind)
            {
                case JsonValueKind.Number when double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var n):
                    if (n != Math.Floor(n)) return Fail("Input should be a valid integer, got a number with a fractional part", ref wrong);
                    var whole = (int)Math.Clamp(n, int.MinValue, int.MaxValue);
                    if (token != whole.ToString(CultureInfo.InvariantCulture)) replace?.Invoke(JsonValue.Create(whole));
                    return whole;
                case JsonValueKind.String:
                    if (Inputs.Int(text, out var parsed) is { } problem) return Fail(problem, ref wrong);
                    replace?.Invoke(JsonValue.Create(parsed));
                    return parsed;
                case JsonValueKind.True or JsonValueKind.False:
                    replace?.Invoke(JsonValue.Create(kind == JsonValueKind.True ? 1 : 0));
                    return kind == JsonValueKind.True ? 1 : 0;
                default: return Fail("Input should be a valid integer", ref wrong);
            }
        }
        if (type == typeof(double) || type == typeof(decimal) || type == typeof(float))
        {
            switch (kind)
            {
                case JsonValueKind.Number when double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var n):
                    return n;
                case JsonValueKind.String:
                    var plain = text.Trim().Replace("_", "");
                    if (!double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
                        return Fail(Inputs.BadNumber, ref wrong);
                    replace?.Invoke(JsonValue.Create(parsed));
                    return parsed;
                case JsonValueKind.True or JsonValueKind.False:
                    replace?.Invoke(JsonValue.Create(kind == JsonValueKind.True ? 1d : 0d));
                    return kind == JsonValueKind.True ? 1d : 0d;
                default: return Fail("Input should be a valid number", ref wrong);
            }
        }
        if (type == typeof(Guid))
        {
            if (kind != JsonValueKind.String) return Fail("UUID input should be a string, bytes or UUID object", ref wrong);
            if (Inputs.Uuid(text, out var id) is { } problem) return Fail(problem, ref wrong);
            if (text != id.ToString()) replace?.Invoke(JsonValue.Create(id.ToString()));
            return id;
        }
        if (type == typeof(DateOnly))
        {
            if (kind is not (JsonValueKind.String or JsonValueKind.Number)) return Fail("Input should be a valid date", ref wrong);
            if (Inputs.Date(kind == JsonValueKind.String ? text : token, out var day) is { } problem) return Fail(problem, ref wrong);
            var plain = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (text != plain) replace?.Invoke(JsonValue.Create(plain));
            return day;
        }
        if (type == typeof(TimeOnly))
        {
            TimeOnly time;
            string? problem;
            if (kind == JsonValueKind.String) problem = Inputs.Time(text, out time);
            else if (kind == JsonValueKind.Number) problem = Inputs.Time(double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture), out time);
            else return Fail("Input should be a valid time", ref wrong);
            if (problem is not null) return Fail(problem, ref wrong);
            replace?.Invoke(JsonValue.Create(time.ToString("HH:mm:ss.ffffff", CultureInfo.InvariantCulture)));
            return time;
        }
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            if (kind is not (JsonValueKind.String or JsonValueKind.Number)) return Fail("Input should be a valid datetime", ref wrong);
            if (Inputs.DateTime(kind == JsonValueKind.String ? text : token, out var moment) is { } problem) return Fail(problem, ref wrong);
            replace?.Invoke(JsonValue.Create(moment.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)));
            return moment;
        }
        if (type == typeof(JsonObject) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>)))
        {
            if (node is not JsonObject map) return Fail("Input should be a valid dictionary", ref wrong);
            if (type == typeof(JsonObject)) return map;
            var valueType = type.GetGenericArguments()[1];
            foreach (var (key, item) in map.ToList())
                Shape(item, valueType, true, $"{field}.{key}", errors, ref wrong, v => map[key] = v);
            return map;
        }
        if (typeof(JsonNode).IsAssignableFrom(type) || type == typeof(JsonElement) || type == typeof(object))
        {
            if (type == typeof(JsonArray) && node is not JsonArray) return Fail("Input should be a valid list", ref wrong);
            return node;
        }
        var itemType = type.IsArray ? type.GetElementType()
            : type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[0] : null;
        if (itemType is not null)
        {
            if (node is not JsonArray list) return Fail("Input should be a valid list", ref wrong);
            var items = new List<object?>(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                var at = i;
                items.Add(Shape(list[i], itemType, System.Nullable.GetUnderlyingType(itemType) is not null, $"{field}.{i}", errors, ref wrong, v => list[at] = v));
            }
            return items;
        }
        if (IsRequestType(type))
        {
            if (node is not JsonObject body)
                return Fail("Input should be a valid dictionary or object to extract fields from", ref wrong);
            var prefix = field.Length == 0 ? "" : field + ".";
            foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (member.GetIndexParameters().Length > 0 || member.SetMethod is null
                    || member.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true)) continue;
                var name = JsonName(member);
                var at = prefix + name;
                if (!body.TryGetPropertyValue(name, out var sent))
                {
                    if (MustBeSent(member, type))
                    {
                        wrong = true;
                        Note(errors, at, "Field required");
                    }
                    continue;
                }
                var before = wrong;
                var held = Shape(sent, member.PropertyType, AllowsNull(member), at, errors, ref wrong, v => body[name] = v, member);
                if (ReferenceEquals(held, Bad) || held is null or JsonNode || (wrong && !before)) continue;
                // The rules of well-formed fields, so that one answer lists them next to the type problems.
                foreach (var rule in member.GetCustomAttributes<ValidationAttribute>(inherit: true))
                {
                    if (held is List<object?> parts && parts.Any(part => ReferenceEquals(part, Bad))) break;
                    try
                    {
                        var failure = rule.GetValidationResult(held, new ValidationContext(body) { MemberName = member.Name });
                        if (failure is not null && failure != ValidationResult.Success) Note(errors, at, Problem(rule, held, failure));
                    }
                    catch (Exception ex) when (ex is InvalidCastException or InvalidOperationException or ArgumentException or NotSupportedException)
                    {
                        // A rule that needs the whole request is checked once the body is read.
                    }
                }
            }
            return body;
        }
        return node;
    }

    /// <summary>
    /// A field that takes one of a few words ([AllowedValues], or a pattern such as
    /// ^(todo|in_progress|done)$): whatever else is sent, the problem names the words.
    /// </summary>
    private static string? Literal(PropertyInfo? property, out HashSet<string>? allowed)
    {
        allowed = null;
        if (property is null) return null;
        if (property.GetCustomAttribute<AllowedValuesAttribute>() is { } values)
        {
            allowed = values.Values.OfType<string>().ToHashSet(StringComparer.Ordinal);
            return values.ErrorMessage ?? Query.OneOf(allowed.ToList());
        }
        if (property.GetCustomAttribute<RegularExpressionAttribute>() is { Pattern: var pattern }
            && pattern.StartsWith("^(", StringComparison.Ordinal) && pattern.EndsWith(")$", StringComparison.Ordinal)
            && pattern[2..^2].All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '|'))
        {
            var words = pattern[2..^2].Split('|');
            allowed = words.ToHashSet(StringComparer.Ordinal);
            return Query.OneOf(words);
        }
        return null;
    }

    private static string? MissingField(string message)
    {
        // "JSON deserialization for type 'X' was missing required properties including: 'title'."
        var marker = "including: '";
        var start = message.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = message.IndexOf('\'', start);
        return end > start ? message[start..end] : null;
    }

    public static AppError Invalid(string field, string problem) => new(
        "validation_failed",
        details: new Dictionary<string, object?>
        {
            ["fields"] = new[] { new Dictionary<string, object?> { ["field"] = field, ["problem"] = problem } },
        });

    private static string JsonName(PropertyInfo property) =>
        property.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name
        ?? JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);

    private static bool IsRequestType(Type type) =>
        type.IsClass && type != typeof(string) && type.Namespace?.StartsWith("Planwise", StringComparison.Ordinal) == true;

    private static string Plural(int count, string noun) => count == 1 ? $"{count} {noun}" : $"{count} {noun}s";

    private static string Number(object bound) => System.Convert.ToString(bound, CultureInfo.InvariantCulture) ?? "";

    /// <summary>
    /// The problem text for a failed rule, worded as Pydantic words it (the web app shows these
    /// next to the field). A rule with its own ErrorMessage keeps it.
    /// </summary>
    private static string Problem(ValidationAttribute rule, object? value, ValidationResult failure)
    {
        if (rule.ErrorMessage is not null) return failure.ErrorMessage ?? rule.ErrorMessage;
        switch (rule)
        {
            case RequiredAttribute:
                return "Field required";
            case MaxLengthAttribute max when value is string:
                return $"String should have at most {Plural(max.Length, "character")}";
            case MaxLengthAttribute max when value is ICollection items:
                return $"List should have at most {Plural(max.Length, "item")} after validation, not {items.Count}";
            case MinLengthAttribute min when value is string:
                return $"String should have at least {Plural(min.Length, "character")}";
            case MinLengthAttribute min when value is ICollection items:
                return $"List should have at least {Plural(min.Length, "item")} after validation, not {items.Count}";
            case RegularExpressionAttribute pattern:
                return $"String should match pattern '{pattern.Pattern}'";
            case RangeAttribute range when value is IConvertible number:
            {
                var actual = number.ToDouble(CultureInfo.InvariantCulture);
                var minimum = System.Convert.ToDouble(range.Minimum, CultureInfo.InvariantCulture);
                var tooSmall = range.MinimumIsExclusive ? actual <= minimum : actual < minimum;
                if (tooSmall)
                    return $"Input should be greater than {(range.MinimumIsExclusive ? "" : "or equal to ")}{Number(range.Minimum)}";
                return $"Input should be less than {(range.MaximumIsExclusive ? "" : "or equal to ")}{Number(range.Maximum)}";
            }
        }
        return failure.ErrorMessage ?? "Invalid value";
    }

    private static void Validate(object value, string prefix, List<Dictionary<string, object?>> errors)
    {
        var properties = value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var rules = property.GetCustomAttributes<ValidationAttribute>(inherit: true).ToList();
            if (rules.Count == 0) continue;
            var current = property.GetValue(value);
            var context = new ValidationContext(value) { MemberName = property.Name };
            foreach (var rule in rules)
            {
                var failure = rule.GetValidationResult(current, context);
                if (failure is null || failure == ValidationResult.Success) continue;
                errors.Add(new Dictionary<string, object?>
                {
                    ["field"] = prefix + JsonName(property),
                    ["problem"] = Problem(rule, current, failure),
                });
            }
        }
        foreach (var property in properties)
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var child = property.GetValue(value);
            if (child is null) continue;
            var name = prefix + JsonName(property);
            if (IsRequestType(child.GetType()) && child is not IEnumerable)
            {
                Validate(child, name + ".", errors);
            }
            else if (child is IList list && child is not string)
            {
                for (var i = 0; i < list.Count; i++)
                    if (list[i] is { } item && IsRequestType(item.GetType())) Validate(item, $"{name}.{i}.", errors);
            }
        }
    }
}

/// <summary>Response helpers: JSON written with the API's conventions.</summary>
public static class Respond
{
    public static IResult Ok(object? value) => Results.Json(value, Json.Options);
    public static IResult Created(object? value) => Results.Json(value, Json.Options, statusCode: 201);
    public static IResult Accepted(object? value) => Results.Json(value, Json.Options, statusCode: 202);
    public static IResult Status(object? value, int status) => Results.Json(value, Json.Options, statusCode: status);
    public static IResult NoContent() => Results.StatusCode(204);

    /// <summary>A body whose timestamps end in +00:00 (see <see cref="Json.OffsetOptions"/>).</summary>
    public static IResult OkWithOffsets(object? value) => Results.Json(value, Json.OffsetOptions);

    /// <summary>An error body with extra details, as a normal response (it does not roll back).</summary>
    public static IResult Error(string code, object? details = null, string? message = null, int? status = null, bool offsets = false)
    {
        var spec = Errors.Catalogue[code];
        return Results.Json(
            Errors.Body(code, message ?? spec.Message, details), offsets ? Json.OffsetOptions : Json.Options, statusCode: status ?? spec.Status);
    }
}
