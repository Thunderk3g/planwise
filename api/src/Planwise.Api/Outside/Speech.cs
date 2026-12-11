using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Planwise.Outside;

public sealed record SpeechProvider(string Label, string Url, string DefaultModel, string Hint);

/// <summary>
/// Speech to text: one piece of audio in, the words heard out. Port of
/// app/integrations/speech.py. Sarvam has its own request format; OpenAI and Groq share the
/// "whisper" format.
/// </summary>
public static class Speech
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);
    public const int Attempts = 3;

    /// <summary>In the order the admin screen lists them.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, SpeechProvider>> Providers =
    [
        new("sarvam", new("Sarvam", "https://api.sarvam.ai/speech-to-text", "saaras:v4",
            "Handles Nepali, Hindi, English and other Indian languages.")),
        new("openai", new("OpenAI", "https://api.openai.com/v1/audio/transcriptions", "",
            "Enter the transcription model name from your OpenAI account.")),
        new("groq", new("Groq", "https://api.groq.com/openai/v1/audio/transcriptions", "",
            "Enter the transcription model name from your Groq account.")),
    ];

    public static readonly IReadOnlyDictionary<string, SpeechProvider> SpeechProviders =
        Providers.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>What a person picks for a meeting -> the language code sent to the provider.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> LanguageList =
    [
        new("ne-IN", "Nepali"),
        new("hi-IN", "Hindi"),
        new("en-IN", "English"),
        new("unknown", "Mixed, or not sure"),
    ];

    public static readonly IReadOnlyDictionary<string, string> Languages =
        LanguageList.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static bool RetryStatus(int status) => status is 429 or 500 or 502 or 503 or 504;

    /// <summary>A multipart/form-data body laid out as httpx lays it out: the fields, then the file.</summary>
    private static ByteArrayContent Form(IReadOnlyList<KeyValuePair<string, string>> fields, byte[] audio)
    {
        var boundary = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        using var body = new MemoryStream();
        void Write(string text) => body.Write(Encoding.UTF8.GetBytes(text));
        foreach (var (name, value) in fields)
            Write($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n");
        Write($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"piece.wav\"\r\nContent-Type: audio/wav\r\n\r\n");
        body.Write(audio);
        Write($"\r\n--{boundary}--\r\n");
        var content = new ByteArrayContent(body.ToArray());
        content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/form-data; boundary={boundary}");
        return content;
    }

    private static Task<OutsideResponse> SendAsync(string provider, string model, string key, byte[] audio,
        string language, IReadOnlyList<string> terms, string mode)
    {
        var spec = SpeechProviders[provider];
        var fields = new List<KeyValuePair<string, string>>();
        var request = new HttpRequestMessage(HttpMethod.Post, spec.Url);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (provider == "sarvam")
        {
            fields.Add(new("model", model));
            fields.Add(new("language_code", language));
            fields.Add(new("mode", mode));
            if (terms.Count > 0 && model == "saaras:v4")
                fields.Add(new("keyterms", PyFormat.JsonDumps(JsonSerializer.SerializeToElement(terms.Take(50)))));
            request.Headers.TryAddWithoutValidation("api-subscription-key", key);
        }
        else
        {
            fields.Add(new("model", model));
            fields.Add(new("response_format", "json"));
            if (language != "unknown") fields.Add(new("language", language.Split('-')[0]));
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
        }
        request.Content = Form(fields, audio);
        return OutsideHttp.SendAsync(request, Timeout);
    }

    /// <summary>The text heard in one piece of audio. Throws <see cref="ProviderError"/>.</summary>
    public static async Task<string> TranscribeAsync(string provider, string model, string key, byte[] audio,
        string language = "unknown", IReadOnlyList<string>? terms = null, string mode = "transcribe", double pause = 2.0)
    {
        if (!SpeechProviders.ContainsKey(provider)) throw new ProviderError("bad_request", "Unknown speech-to-text service.");
        ProviderError? last = null;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            OutsideResponse? response = null;
            try
            {
                response = await SendAsync(provider, model, key, audio, language, terms ?? [], mode);
            }
            catch (OutsideTransportException ex)
            {
                last = OutsideHttp.ConnectionError(ex);
                if (!last.Retryable) throw last;
            }
            if (response is not null)
            {
                if (response.Status == 200)
                {
                    // An answer that is not a JSON object is a fault of its own, not a ProviderError.
                    var body = response.Json();
                    if (body.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException("the speech service's answer is not an object");
                    var heard = PyFormat.Get(body, "transcript");
                    if (!PyFormat.Truthy(heard)) heard = PyFormat.Get(body, "text");
                    return PyFormat.Truthy(heard) ? PyFormat.Str(heard!.Value).Trim() : "";
                }
                last = OutsideHttp.ErrorForStatus(response.Status, OutsideHttp.VendorDetail(response), key);
                if (!RetryStatus(response.Status)) throw last;
            }
            if (attempt < Attempts - 1) await OutsideHttp.PauseAsync(pause * (attempt + 1));
        }
        throw last!;
    }
}
