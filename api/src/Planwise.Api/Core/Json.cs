using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Planwise.Core;

/// <summary>
/// JSON conventions. Responses are built from anonymous objects or dictionaries with
/// snake_case names written exactly as the Python API returned them
/// (<c>new { id = x.Id, display_name = x.DisplayName }</c>); typed request/response records
/// use PascalCase properties and are converted to snake_case. Dictionary keys are never
/// renamed (custom field values are keyed by UUID).
/// </summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NumberHandling = JsonNumberHandling.Strict,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.Converters.Add(new UtcDateTimeConverter());
        options.Converters.Add(new TimeOfDayConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static JsonNode? ToNode(object? value) => value is null ? null : JsonSerializer.SerializeToNode(value, Options);

    public static JsonObject ToObject(object value) => (JsonObject)JsonSerializer.SerializeToNode(value, Options)!;

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// A time of day as the Python API read and wrote it: "10:00", "10:00:30" or with a
    /// fraction of a second on the way in (a number is seconds since midnight); written as
    /// HH:MM:SS, with the fraction only when there is one.
    /// </summary>
    private sealed class TimeOfDayConverter : JsonConverter<TimeOnly>
    {
        private static readonly string[] Formats =
        [
            "HH:mm", "HH:mm:ss", "HH:mm:ss.f", "HH:mm:ss.ff", "HH:mm:ss.fff", "HH:mm:ss.ffff", "HH:mm:ss.fffff", "HH:mm:ss.ffffff",
        ];

        public static bool TryParse(string? text, out TimeOnly value) => TimeOnly.TryParseExact(
            text, Formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out value);

        public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var seconds) && seconds is >= 0 and < 86400)
                return TimeOnly.FromTimeSpan(TimeSpan.FromSeconds(seconds));
            if (reader.TokenType == JsonTokenType.String && TryParse(reader.GetString(), out var value)) return value;
            throw new JsonException("Input should be a valid time");
        }

        public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(value.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.ffffff", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Timestamps are UTC and written with a Z suffix.</summary>
    private sealed class UtcDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var value = reader.GetDateTimeOffset();
            return value.UtcDateTime;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            var utc = value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
            writer.WriteStringValue(utc.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
