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
    public static async Task<JsonNode?> ReadNodeAsync(HttpContext http)
    {
        try
        {
            if (http.Request.ContentLength == 0) throw Invalid("body", "Field required");
            return await JsonNode.ParseAsync(http.Request.Body);
        }
        catch (JsonException ex)
        {
            throw Invalid("body", "JSON decode error: " + ex.Message);
        }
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
        var present = node is JsonObject obj ? obj.Select(kv => kv.Key).ToHashSet() : [];
        return new Patch<T>(value, present);
    }

    public static T Convert<T>(JsonNode? node) where T : class
    {
        if (node is null) throw Invalid("body", "Field required");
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

    /// <summary>An error body with extra details, as a normal response (it does not roll back).</summary>
    public static IResult Error(string code, object? details = null, string? message = null, int? status = null)
    {
        var spec = Errors.Catalogue[code];
        return Results.Json(Errors.Body(code, message ?? spec.Message, details), Json.Options, statusCode: status ?? spec.Status);
    }
}
