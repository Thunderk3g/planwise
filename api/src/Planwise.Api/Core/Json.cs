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
    public static readonly JsonSerializerOptions Options = Create("'Z'");

    /// <summary>
    /// The same conventions with timestamps ending in +00:00 instead of Z: what the Python API
    /// wrote on the two routes that answered without a response model (the board and an issue
    /// edit), which the web app reads the same way.
    /// </summary>
    public static readonly JsonSerializerOptions OffsetOptions = Create("'+00:00'");

    private static JsonSerializerOptions Create(string utcSuffix)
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
        options.Converters.Add(new FloatConverter());
        options.Converters.Add(new SingleConverter());
        options.Converters.Add(new DecimalConverter());
        options.Converters.Add(new UtcDateTimeConverter(utcSuffix));
        options.Converters.Add(new TimeOfDayConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static JsonNode? ToNode(object? value) => value is null ? null : JsonSerializer.SerializeToNode(value, Options);

    public static JsonObject ToObject(object value) => (JsonObject)JsonSerializer.SerializeToNode(value, Options)!;

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// A float as Python writes it (repr and json.dumps): 12.0, 3.5, 1e+16. The API's numbers
    /// with a fraction keep their point when the fraction is zero, so a field never changes
    /// between "7" and "7.5" from one answer to the next.
    /// </summary>
    public static string PythonFloat(double value)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        // "R" gives the shortest digits that read back as the same number; only where the
        // point goes, and when an exponent is used, differs from Python.
        var shortest = Math.Abs(value).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var sign = double.IsNegative(value) ? "-" : "";
        var exponent = 0;
        var e = shortest.IndexOf('E');
        if (e >= 0)
        {
            exponent = int.Parse(shortest[(e + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            shortest = shortest[..e];
        }
        var point = shortest.IndexOf('.');
        var whole = point < 0 ? shortest : shortest[..point];
        var digits = whole + (point < 0 ? "" : shortest[(point + 1)..]);
        // The number is 0.DIGITS x 10^pointAt once leading zeros are gone.
        var pointAt = whole.Length + exponent;
        var leading = digits.Length - digits.TrimStart('0').Length;
        digits = digits.TrimStart('0').TrimEnd('0');
        pointAt -= leading;
        if (digits.Length == 0) return sign + "0.0";
        if (pointAt is > 16 or < -3)
        {
            var power = pointAt - 1;
            return sign + digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "")
                + "e" + (power < 0 ? "-" : "+") + Math.Abs(power).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }
        if (pointAt <= 0) return sign + "0." + new string('0', -pointAt) + digits;
        if (digits.Length <= pointAt) return sign + digits + new string('0', pointAt - digits.Length) + ".0";
        return sign + digits[..pointAt] + "." + digits[pointAt..];
    }

    private static double ReadNumber(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.GetDouble();
        if (reader.TokenType == JsonTokenType.String
            && double.TryParse(reader.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new JsonException("Input should be a valid number");
    }

    private static void WriteNumber(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value)) writer.WriteRawValue(PythonFloat(value), skipInputValidation: true);
        else writer.WriteNullValue();
    }

    private sealed class FloatConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadNumber(ref reader);
        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options) => WriteNumber(writer, value);
    }

    private sealed class SingleConverter : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => (float)ReadNumber(ref reader);
        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options) => WriteNumber(writer, value);
    }

    private sealed class DecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Number ? reader.GetDecimal() : (decimal)ReadNumber(ref reader);

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) => WriteNumber(writer, (double)value);
    }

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

    /// <summary>Timestamps are UTC and written with a Z suffix (or +00:00, see OffsetOptions).</summary>
    private sealed class UtcDateTimeConverter(string suffix) : JsonConverter<DateTime>
    {
        private readonly string _whole = "yyyy-MM-dd'T'HH:mm:ss" + suffix;
        private readonly string _fraction = "yyyy-MM-dd'T'HH:mm:ss.ffffff" + suffix;

        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var value = reader.GetDateTimeOffset();
            return value.UtcDateTime;
        }

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        {
            var utc = value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
            // Whole seconds are written without a fraction, as the Python API wrote them.
            var whole = utc.Ticks % TimeSpan.TicksPerSecond < TimeSpan.TicksPerMicrosecond;
            writer.WriteStringValue(utc.ToString(whole ? _whole : _fraction, System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
