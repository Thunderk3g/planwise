using System.Collections;
using System.ComponentModel.DataAnnotations;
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

    private static void Validate(object value, string prefix, List<Dictionary<string, object?>> errors)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(value, new ValidationContext(value), results, validateAllProperties: true);
        var properties = value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var result in results)
        {
            var member = result.MemberNames.FirstOrDefault();
            var property = member is null ? null : properties.FirstOrDefault(p => p.Name == member);
            var name = property is null ? member ?? "body" : JsonName(property);
            errors.Add(new Dictionary<string, object?>
            {
                ["field"] = prefix + name,
                ["problem"] = result.ErrorMessage ?? "Invalid value",
            });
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
