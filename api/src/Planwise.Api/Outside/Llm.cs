using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Planwise.Outside;

/// <param name="TokenField">The request field that limits the answer's length.</param>
/// <param name="JsonMode">
/// Whether to ask for the service's "JSON mode". Sarvam's model answers without thinking in
/// that mode and leaves parts out (measured on 2026-12-04), so there the schema goes in the
/// prompt only and the answer is checked like any other.
/// </param>
public sealed record AiProvider(string Label, string Host, string DefaultModel, string TokenField = "max_tokens", bool JsonMode = true);

public sealed record Reply(string Text, int InputTokens = 0, int OutputTokens = 0);

/// <summary>
/// AI text: one function from a system prompt and a user message to text (or JSON). Port of
/// app/integrations/llm.py.
///
/// Two wire formats cover the five services: Anthropic's Messages API for Claude, and the
/// chat format that OpenAI, Gemini, Grok and Sarvam all accept. No tools are ever offered to
/// the model: text goes in, text comes out, and Planwise decides what to do with it.
///
/// The Python release called Claude through Anthropic's SDK. Here the same request is sent
/// with HttpClient, with the SDK's retry rules, so the worker has no extra dependency.
/// </summary>
public static partial class Llm
{
    public const int MaxOutputTokens = 16000;
    public const string AnthropicVersion = "2026-10-21";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(300);

    /// <summary>How often a Claude call is tried again after a failure worth retrying. Tests set it to 0.</summary>
    public static int ClaudeRetries { get; set; } = 2;

    /// <summary>In the order the admin screen lists them.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, AiProvider>> Providers =
    [
        new("anthropic", new("Claude (Anthropic)", "https://api.anthropic.com", "claude-opus-5-5")),
        new("openai", new("OpenAI", "https://api.openai.com/v1", "", "max_completion_tokens")),
        new("gemini", new("Gemini (Google)", "https://generativelanguage.googleapis.com/v1beta/openai", "")),
        new("xai", new("Grok (xAI)", "https://api.x.ai/v1", "")),
        new("sarvam", new("Sarvam", "https://api.sarvam.ai/v1", "sarvam-105b", JsonMode: false)),
    ];

    public static readonly IReadOnlyDictionary<string, AiProvider> AiProviders =
        Providers.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>A JSON Schema written once as text, so its members keep their order on the wire.</summary>
    public static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static StringContent JsonBody(JsonObject body)
    {
        // The bytes httpx and the SDK sent: compact, non-ASCII text as it is.
        var text = PyFormat.JsonDumps(JsonSerializer.SerializeToElement(body), PyFormat.Style.Compact);
        var content = new StringContent(text, new UTF8Encoding(false));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    // --- Claude ----------------------------------------------------------------------------

    private static async Task<Reply> ClaudeAsync(string model, string key, string system, string user, JsonElement? schema)
    {
        var body = new JsonObject
        {
            ["max_tokens"] = MaxOutputTokens,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = user }),
            ["model"] = model,
        };
        if (schema is { } wanted)
        {
            body["output_config"] = new JsonObject
            {
                ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = JsonNode.Parse(wanted.GetRawText()) },
            };
        }
        body["system"] = system;

        OutsideResponse response;
        for (var taken = 0; ; taken++)
        {
            var remaining = ClaudeRetries - taken;
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{AiProviders["anthropic"].Host}/v1/messages");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            request.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
            request.Content = JsonBody(body);
            try
            {
                response = await OutsideHttp.SendAsync(request, Timeout);
            }
            catch (OutsideTransportException ex)
            {
                if (remaining > 0)
                {
                    await OutsideHttp.PauseAsync(RetryDelay(taken, null));
                    continue;
                }
                throw OutsideHttp.ConnectionError(ex);
            }
            if (response.Status is >= 200 and < 300) break;
            if (remaining > 0 && ShouldRetry(response))
            {
                await OutsideHttp.PauseAsync(RetryDelay(taken, response));
                continue;
            }
            throw response.Status switch
            {
                401 or 403 => OutsideHttp.Error("key_rejected"),
                404 => OutsideHttp.Error("bad_model"),
                429 => OutsideHttp.Error("rate_limited"),
                _ => OutsideHttp.ErrorForStatus(response.Status, StatusMessage(response), key),
            };
        }

        // Past this point a body that is not a Messages answer is a fault, not a ProviderError
        // (the SDK raised an attribute error for it): the caller reports it as its own failure.
        var answer = response.Json();
        var stop = PyFormat.Get(answer, "stop_reason");
        if (stop is { ValueKind: JsonValueKind.String } reason)
        {
            if (reason.ValueEquals("refusal")) throw OutsideHttp.Error("refused");
            if (reason.ValueEquals("max_tokens")) throw OutsideHttp.Error("too_long");
        }
        if (PyFormat.Get(answer, "content") is not { ValueKind: JsonValueKind.Array } content)
            throw new InvalidOperationException("the AI service's answer has no content");
        var text = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (PyFormat.Get(block, "type") is { ValueKind: JsonValueKind.String } type && type.ValueEquals("text"))
                text.Append(PyFormat.Get(block, "text") is { ValueKind: JsonValueKind.String } part ? part.GetString() : "");
        }
        if (PyFormat.Get(answer, "usage") is not { ValueKind: JsonValueKind.Object } usage)
            throw new InvalidOperationException("the AI service's answer has no usage");
        return new Reply(text.ToString(), Count(PyFormat.Get(usage, "input_tokens")), Count(PyFormat.Get(usage, "output_tokens")));
    }

    /// <summary>The SDK's rule for trying again after an answer with an error status.</summary>
    private static bool ShouldRetry(OutsideResponse response)
    {
        if (response.Headers.TryGetValue("x-should-retry", out var told))
        {
            if (told == "true") return true;
            if (told == "false") return false;
        }
        return response.Status is 408 or 409 or 429 or >= 500;
    }

    /// <summary>The SDK's wait before the next try: what the service asks for, else 0.5 s doubling up to 8 s, less up to a quarter.</summary>
    private static double RetryDelay(int taken, OutsideResponse? response)
    {
        if (response is not null && RetryAfter(response) is { } asked && asked > 0) return Math.Min(asked, 4_294_967.0);
        var seconds = Math.Min(0.5 * Math.Pow(2.0, Math.Min(taken, 1000)), 8.0);
        return seconds * (1 - 0.25 * Random.Shared.NextDouble());
    }

    private static double? RetryAfter(OutsideResponse response)
    {
        if (response.Headers.TryGetValue("retry-after-ms", out var ms)
            && double.TryParse(ms.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds))
            return milliseconds / 1000;
        if (!response.Headers.TryGetValue("retry-after", out var after)) return null;
        if (double.TryParse(after.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return seconds;
        if (DateTimeOffset.TryParse(after, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            return (date - DateTimeOffset.UtcNow).TotalSeconds;
        return null;
    }

    private static string? NonEmptyString(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } found ? found : null;

    /// <summary>
    /// The text of an error answer, worded as the SDK worded it (it ends up in the message a
    /// person sees after "The service refused the request:").
    /// </summary>
    internal static string StatusMessage(OutsideResponse response)
    {
        var raw = response.Text.Trim();
        JsonElement? body = null;
        try
        {
            using var document = JsonDocument.Parse(raw);
            body = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Not JSON: the text itself is the body.
        }
        var error = PyFormat.Get(body, "error");
        var text = NonEmptyString(PyFormat.Get(error, "message")) ?? (body is null ? (raw.Length > 0 ? raw : null) : NonEmptyString(body));
        var details = text is not null ? PyFormat.Get(error, "details") : null;
        string message;
        if (text is null && (body is null || body is { ValueKind: JsonValueKind.String }))
        {
            message = $"{response.Status} status code (no body)";
        }
        else
        {
            text ??= PyFormat.JsonDumps(body!.Value, PyFormat.Style.Compact);
            message = response.Status >= 400 ? $"{response.Status} {text}" : text;
        }
        var requestId = response.Headers.TryGetValue("request-id", out var header) && header.Length > 0
            ? header
            : NonEmptyString(PyFormat.Get(body, "request_id"));
        var values = new (string Label, string? Value)[]
        {
            ("error_code", NonEmptyString(PyFormat.Get(PyFormat.Get(error, "details"), "error_code"))),
            ("request_id", requestId),
            ("path", "/v1/messages"),
            ("type", NonEmptyString(PyFormat.Get(error, "type"))),
        };
        message += $" ({string.Join(", ", values.Where(v => v.Value is not null).Select(v => $"{v.Label}: {v.Value}"))})";
        if (details is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } found
            && (found.ValueKind != JsonValueKind.Object || PyFormat.Members(found).Any(m => m.Key != "error_code")))
            message += "\n\n" + PyFormat.JsonDumps(found, PyFormat.Style.Indented);
        return message;
    }

    // --- the chat format -------------------------------------------------------------------

    private static async Task<Reply> ChatAsync(string provider, string model, string key, string system, string user, bool wantJson, double pause)
    {
        var spec = AiProviders[provider];
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            [spec.TokenField] = MaxOutputTokens,
        };
        if (wantJson && spec.JsonMode) body["response_format"] = new JsonObject { ["type"] = "json_object" };
        ProviderError? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{spec.Host}/chat/completions");
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            request.Content = JsonBody(body);
            OutsideResponse? response = null;
            try
            {
                response = await OutsideHttp.SendAsync(request, Timeout);
            }
            catch (OutsideTransportException ex)
            {
                last = OutsideHttp.ConnectionError(ex);
                if (!last.Retryable) throw last;
            }
            if (response is not null)
            {
                if (response.Status == 200) return ChatReply(response.Json());
                last = OutsideHttp.ErrorForStatus(response.Status, OutsideHttp.VendorDetail(response), key);
                if (!last.Retryable) throw last;
            }
            if (attempt < 2) await OutsideHttp.PauseAsync(pause * (attempt + 1));
        }
        throw last!;
    }

    private static Reply ChatReply(JsonElement body)
    {
        if (PyFormat.Get(body, "choices") is not { ValueKind: JsonValueKind.Array } choices || choices.GetArrayLength() == 0)
            throw OutsideHttp.Error("bad_output");
        var choice = choices[0];
        if (PyFormat.Get(choice, "message") is not { ValueKind: JsonValueKind.Object } message
            || PyFormat.Get(message, "content") is not { } content)
            throw OutsideHttp.Error("bad_output");
        if (PyFormat.Get(choice, "finish_reason") is { ValueKind: JsonValueKind.String } finish && finish.ValueEquals("length"))
            throw OutsideHttp.Error("too_long");
        string text;
        if (!PyFormat.Truthy(content)) text = "";
        else if (content.ValueKind == JsonValueKind.String) text = content.GetString()!;
        else if (content.ValueKind == JsonValueKind.Array)
        {
            // Some services return a list of parts.
            var joined = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object) continue;
                joined.Append(PyFormat.Get(part, "text") is { } piece ? PyFormat.Str(piece) : "");
            }
            text = joined.ToString();
        }
        else if (content.ValueKind == JsonValueKind.Object) text = "";
        else throw new InvalidOperationException("the AI service's answer is not text");
        var usage = PyFormat.Get(body, "usage");
        if (PyFormat.Truthy(usage) && usage!.Value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("the AI service's usage figures are not an object");
        return new Reply(text, Count(PyFormat.Get(usage, "prompt_tokens")), Count(PyFormat.Get(usage, "completion_tokens")));
    }

    /// <summary>Python's int(value or 0) for a token count.</summary>
    private static int Count(JsonElement? value)
    {
        if (!PyFormat.Truthy(value)) return 0;
        var found = value!.Value;
        return found.ValueKind switch
        {
            JsonValueKind.True => 1,
            JsonValueKind.Number => checked((int)Math.Truncate(found.GetDouble())),
            JsonValueKind.String when int.TryParse(found.GetString()!.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => throw new InvalidOperationException("the AI service's usage figures are not numbers"),
        };
    }

    // --- the one entry point ------------------------------------------------------------------

    /// <summary>
    /// Plain text when <paramref name="schema"/> is null; otherwise text that should be JSON for
    /// that schema (always check it with <see cref="ParseJson"/>: only Claude enforces the
    /// schema itself). <paramref name="pause"/> is the wait between tries of the chat format.
    /// </summary>
    public static Task<Reply> CompleteAsync(string provider, string model, string key, string system, string user,
        JsonElement? schema = null, double pause = 3.0)
    {
        if (!AiProviders.ContainsKey(provider)) throw new ProviderError("bad_request", "Unknown AI service.");
        if (provider == "anthropic") return ClaudeAsync(model, key, system, user, schema);
        if (schema is { } wanted)
        {
            system = $"{system}\n\nAnswer with one JSON object and nothing else. It must match this JSON Schema:\n"
                + PyFormat.JsonDumps(wanted);
        }
        return ChatAsync(provider, model, key, system, user, schema is not null, pause);
    }

    [GeneratedRegex(@"^```[a-zA-Z]*\s*|\s*```$")]
    private static partial Regex FenceRe();

    private static JsonElement? TryParse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 256 });
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The JSON object in a model's answer, tolerating code fences and stray text around it.</summary>
    public static JsonElement ParseJson(string text)
    {
        var cleaned = FenceRe().Replace(text.Trim(), "");
        var value = TryParse(cleaned);
        if (value is null)
        {
            var start = cleaned.IndexOf('{');
            var end = cleaned.LastIndexOf('}');
            if (start < 0 || end <= start) throw OutsideHttp.Error("bad_output");
            value = TryParse(cleaned[start..(end + 1)]) ?? throw OutsideHttp.Error("bad_output");
        }
        if (value.Value.ValueKind != JsonValueKind.Object) throw OutsideHttp.Error("bad_output");
        return value.Value;
    }
}
