using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwise.Jobs;
using Planwise.Outside;

namespace Planwise.Tests.Support;

/// <summary>Stands in for every outside service. Records what Planwise sent. No test makes a real outside call.</summary>
public sealed class FakeOutside : HttpMessageHandler
{
    public const string SpeechKey = "sk-speech-key-1234";
    public const string AiKey = "sk-ai-key-5678";

    public sealed record Call(HttpMethod Method, Uri Url, IReadOnlyDictionary<string, string> Headers, byte[] Content)
    {
        public string Text => Encoding.UTF8.GetString(Content);
        public JsonNode Json => JsonNode.Parse(Content)!;
        public bool Contains(string text) => Content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    }

    /// <summary>What the model answers when asked for minutes (tests/test_meetings.py MINUTES).</summary>
    public static JsonObject Minutes() => new()
    {
        ["summary"] = "The team agreed the launch date.",
        ["minutes_markdown"] = "## Discussed\n- Launch plan\n\n## Decided\n- Launch on the 15th",
        ["decisions"] = new JsonArray("Launch on 15 December."),
        ["tasks"] = new JsonArray(
            new JsonObject
            {
                ["title"] = "Send the launch checklist",
                ["description"] = "Share the checklist with the whole team.",
                ["owner"] = "Asha",
                ["owner_spoken"] = "Asha",
                ["due_date"] = "2026-12-11",
                ["due_spoken"] = "by Friday",
                ["task_list"] = "Launch",
                ["priority"] = 2,
                ["quote"] = "[00:29] Asha will send the checklist by Friday.",
            },
            new JsonObject
            {
                ["title"] = "Book the hall",
                ["description"] = "",
                ["owner"] = "Somebody Else",
                ["owner_spoken"] = "Somebody",
                ["due_date"] = "soon",
                ["due_spoken"] = "soon",
                ["task_list"] = "",
                ["priority"] = 9,
                ["quote"] = "",
            }),
    };

    private readonly object _gate = new();
    public List<Call> Calls { get; } = [];
    public int SpeechStatus { get; set; } = 200;
    public int ChatStatus { get; set; } = 200;
    public List<string> ChatAnswers { get; } = [];
    public string Heard { get; set; } = "नमस्ते, launch plan";
    /// <summary>When set, answers every call instead of the built-in services (it may throw).</summary>
    public Func<Call, HttpResponseMessage>? Handler { get; set; }

    public static HttpResponseMessage Answer(int status, object? json = null, string? text = null,
        IDictionary<string, string>? headers = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status);
        if (text is not null) response.Content = new StringContent(text, Encoding.UTF8, "text/plain");
        else response.Content = new StringContent(json is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(json), Encoding.UTF8, "application/json");
        foreach (var (name, value) in headers ?? new Dictionary<string, string>()) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers) headers[name] = string.Join(", ", values);
        var content = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        if (request.Content is not null)
            foreach (var (name, values) in request.Content.Headers) headers[name] = string.Join(", ", values);
        var call = new Call(request.Method, request.RequestUri!, headers, content);
        lock (_gate)
        {
            Calls.Add(call);
            return Handler is { } custom ? custom(call) : Builtin(call);
        }
    }

    private HttpResponseMessage Builtin(Call call)
    {
        var path = call.Url.AbsolutePath;
        if (path.EndsWith("/speech-to-text", StringComparison.Ordinal))
        {
            return SpeechStatus != 200
                ? Answer(SpeechStatus, new { error = new { message = "no" } })
                : Answer(200, new { transcript = Heard });
        }
        if (path.EndsWith("/audio/transcriptions", StringComparison.Ordinal)) return Answer(200, new { text = "hello from whisper" });
        if (path.EndsWith("/v1/messages", StringComparison.Ordinal))
        {
            var body = call.Json;
            var text = body["output_config"] is not null ? "{\"ok\": true}" : "Claude says hello";
            return Answer(200, new JsonObject
            {
                ["id"] = "msg_1",
                ["type"] = "message",
                ["role"] = "assistant",
                ["model"] = body["model"]!.GetValue<string>(),
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                ["stop_reason"] = "end_turn",
                ["stop_sequence"] = null,
                ["usage"] = new JsonObject { ["input_tokens"] = 11, ["output_tokens"] = 7 },
            });
        }
        if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            if (ChatStatus != 200) return Answer(ChatStatus, new { error = new { message = $"bad {AiKey} request" } });
            var body = call.Json;
            string text;
            if (ChatAnswers.Count > 0)
            {
                text = ChatAnswers[0];
                ChatAnswers.RemoveAt(0);
            }
            else if (body["messages"]![0]!["content"]!.GetValue<string>().Contains("JSON Schema", StringComparison.Ordinal))
            {
                text = Minutes().ToJsonString();
            }
            else
            {
                text = "[00:00] नमस्ते, launch plan (corrected)";
            }
            return Answer(200, new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject
                {
                    ["message"] = new JsonObject { ["content"] = text },
                    ["finish_reason"] = "stop",
                }),
                ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 40 },
            });
        }
        return Answer(404, new { error = new { message = "unknown path" } });
    }

    public List<string> Paths()
    {
        lock (_gate) return Calls.Select(c => c.Url.Host + c.Url.AbsolutePath).ToList();
    }

    public int Count(string ending)
    {
        lock (_gate) return Calls.Count(c => c.Url.AbsolutePath.EndsWith(ending, StringComparison.Ordinal));
    }

    public List<Call> Ending(string ending)
    {
        lock (_gate) return Calls.Where(c => c.Url.AbsolutePath.EndsWith(ending, StringComparison.Ordinal)).ToList();
    }

    /// <summary>Put this fake in place of the network. Dispose the result to put everything back.</summary>
    public IDisposable Install()
    {
        OutsideHttp.Transport = this;
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose()
        {
            OutsideHttp.Transport = null;
            OutsideHttp.NoPauses = false;
            Llm.ClaudeRetries = 2;
            MeetingJobs.AudioStep = null;
        }
    }

    /// <summary>A WAV file with a steady tone: 16 kHz, mono, 16 bits (tests/test_meetings.py tone).</summary>
    public static byte[] Tone(double seconds)
    {
        var frames = (int)(16000 * seconds);
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + frames * 2);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(frames * 2);
            for (var i = 0; i < frames; i++) writer.Write((short)(3000 * Math.Sin(2 * Math.PI * 330 * i / 16000)));
        }
        return buffer.ToArray();
    }
}
