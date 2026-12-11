using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planwise.Jobs;
using Planwise.Outside;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// The outbound calls (tests/test_meetings.py, "the adapters"): what is sent to each service and
/// how each answer or failure is named. The prompts and the request bodies are compared with
/// what the Python backend sends, by hash or by the captured text.
/// </summary>
public partial class MeetingsTests
{
    private static async Task<ProviderError> Refused(Func<Task> ask) => await Assert.ThrowsAsync<ProviderError>(ask);

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task ClaudeIsAskedThroughTheMessagesApi()
    {
        var reply = await Llm.CompleteAsync("anthropic", "claude-opus-5-5", AiKey, "Be brief.", "Say hello");
        Assert.Equal(new Reply("Claude says hello", 11, 7), reply);
        var request = _outside.Calls[0];
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Url.ToString());
        Assert.Equal($"Bearer {AiKey}", request.Headers["Authorization"]);
        Assert.Equal(Llm.AnthropicVersion, request.Headers["anthropic-version"]);
        Assert.Equal("application/json", request.Headers["Accept"]);
        Assert.Equal("application/json", request.Headers["Content-Type"]);
        // The body, byte for byte as the Python backend sends it.
        Assert.Equal("""{"max_tokens":16000,"messages":[{"role":"user","content":"Say hello"}],"model":"claude-opus-5-5","system":"Be brief."}""",
            request.Text);
        var schema = Llm.Schema("""{"type": "object", "properties": {"ok": {"type": "boolean"}}}""");
        var structured = await Llm.CompleteAsync("anthropic", "claude-opus-5-5", AiKey, "s", "u ünï", schema);
        Assert.True(Llm.ParseJson(structured.Text).GetProperty("ok").GetBoolean());
        Assert.Equal("""{"max_tokens":16000,"messages":[{"role":"user","content":"u ünï"}],"model":"claude-opus-5-5","output_config":{"format":{"type":"json_schema","schema":{"type":"object","properties":{"ok":{"type":"boolean"}}}}},"system":"s"}""",
            _outside.Calls[1].Text);
    }

    [Theory]
    [InlineData(401, "key_rejected")]
    [InlineData(403, "key_rejected")]
    [InlineData(404, "bad_model")]
    [InlineData(429, "rate_limited")]
    [InlineData(500, "unreachable")]
    [InlineData(400, "bad_request")]
    public async Task ClaudeErrorsAreNamed(int status, string code)
    {
        _outside.Handler = _ => FakeOutside.Answer(status, new { type = "error", error = new { type = "x", message = "nope" } });
        Llm.ClaudeRetries = 0;
        var error = await Refused(() => Llm.CompleteAsync("anthropic", "claude-opus-5-5", AiKey, "s", "u"));
        Assert.Equal(code, error.Code);
        Assert.Single(_outside.Calls);
    }

    [Fact]
    public async Task ClaudeIsAskedAgainTheWayItsOwnClientDoes()
    {
        OutsideHttp.NoPauses = true;
        var answers = new Queue<HttpResponseMessage>(
        [
            FakeOutside.Answer(529, new { type = "error", error = new { type = "overloaded_error", message = "busy" } }),
            FakeOutside.Answer(429, new { type = "error", error = new { type = "rate_limit_error", message = "slow" } },
                headers: new Dictionary<string, string> { ["retry-after-ms"] = "1" }),
        ]);
        _outside.Handler = call => answers.Count > 0 ? answers.Dequeue() : FakeOutside.Answer(200, new
        {
            id = "msg_1", type = "message", role = "assistant", model = "m",
            content = new object[] { new { type = "thinking", thinking = "" }, new { type = "text", text = "third " }, new { type = "text", text = "time" } },
            stop_reason = "end_turn", usage = new { input_tokens = 3, output_tokens = 2 },
        });
        Assert.Equal(new Reply("third time", 3, 2), await Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"));
        Assert.Equal(3, _outside.Calls.Count);

        // Two more tries and no more; a refusal that says not to try again is believed.
        _outside.Calls.Clear();
        _outside.Handler = _ => FakeOutside.Answer(503, new { type = "error", error = new { type = "api_error", message = "down" } });
        Assert.Equal("unreachable", (await Refused(() => Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"))).Code);
        Assert.Equal(3, _outside.Calls.Count);
        _outside.Calls.Clear();
        _outside.Handler = _ => FakeOutside.Answer(503, new { type = "error", error = new { type = "api_error", message = "down" } },
            headers: new Dictionary<string, string> { ["x-should-retry"] = "false" });
        await Refused(() => Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"));
        Assert.Single(_outside.Calls);
        _outside.Calls.Clear();
        _outside.Handler = _ => throw new HttpRequestException("no route");
        var offline = await Refused(() => Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"));
        Assert.Equal("unreachable", offline.Code);
        Assert.Equal(3, _outside.Calls.Count);
    }

    [Fact]
    public async Task ClaudeRefusalsSayWhatTheServiceSaid()
    {
        Llm.ClaudeRetries = 0;
        // The wording the Python backend stores for the same answers (captured from it).
        _outside.Handler = _ => FakeOutside.Answer(400, JsonNode.Parse(
            """{"type":"error","error":{"type":"invalid_request_error","message":"it's \"bad\" sk-ai-key-5678 nope\nline"},"n":1.5,"b":true,"z":null}"""));
        var refused = await Refused(() => Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"));
        Assert.Equal("bad_request", refused.Code);
        Assert.Equal("""The service refused the request: 400 it's "bad" [key] nope line (path: /v1/messages, type: invalid_request_error)""", refused.Message);
        _outside.Handler = _ => FakeOutside.Answer(418, text: "I am a teapot   with\n spaces");
        var teapot = await Refused(() => Llm.CompleteAsync("anthropic", "m", "kkkkkkkk", "s", "u"));
        Assert.Equal("The service refused the request: 418 I am a teapot with spaces (path: /v1/messages)", teapot.Message);
        teapot = await Refused(() => Llm.CompleteAsync("xai", "m", "kkkkkkkk", "s", "u", pause: 0));
        Assert.Equal("The service refused the request: I am a teapot with spaces", teapot.Message);
        _outside.Handler = _ => FakeOutside.Answer(400, JsonNode.Parse("""{"error": "plain string", "message": "top"}"""));
        Assert.Equal("The service refused the request: top", (await Refused(() => Llm.CompleteAsync("xai", "m", "kkkkkkkk", "s", "u", pause: 0))).Message);
        _outside.Handler = _ => FakeOutside.Answer(400, JsonNode.Parse("""[1,2,{"a":null}]"""));
        Assert.Equal("The service refused the request: [1, 2, {'a': None}]", (await Refused(() => Llm.CompleteAsync("xai", "m", "kkkkkkkk", "s", "u", pause: 0))).Message);
        _outside.Handler = _ => FakeOutside.Answer(400, JsonNode.Parse("""{"error": {"code": 5, "msg": true}}"""));
        Assert.Equal("The service refused the request: {'code': 5, 'msg': True}", (await Refused(() => Llm.CompleteAsync("xai", "m", "kkkkkkkk", "s", "u", pause: 0))).Message);
    }

    [Fact]
    public async Task ClaudeRefusalAndCutOff()
    {
        foreach (var (stopReason, code) in new[] { ("refusal", "refused"), ("max_tokens", "too_long") })
        {
            _outside.Handler = _ => FakeOutside.Answer(200, new
            {
                id = "msg_1", type = "message", role = "assistant", model = "m", content = Array.Empty<object>(),
                stop_reason = stopReason, stop_sequence = (string?)null, usage = new { input_tokens = 1, output_tokens = 0 },
            });
            Assert.Equal(code, (await Refused(() => Llm.CompleteAsync("anthropic", "claude-opus-5-5", AiKey, "s", "u"))).Code);
        }
    }

    [Fact]
    public async Task ChatAdapterHostsAndFields()
    {
        var schema = Llm.Schema("""{"type": "object"}""");
        foreach (var (provider, host, field) in new[]
        {
            ("openai", "api.openai.com", "max_completion_tokens"),
            ("gemini", "generativelanguage.googleapis.com", "max_tokens"),
            ("xai", "api.x.ai", "max_tokens"),
            ("sarvam", "api.sarvam.ai", "max_tokens"),
        })
        {
            _outside.Calls.Clear();
            await Llm.CompleteAsync(provider, "some-model", AiKey, "s", "u", schema);
            var request = _outside.Calls[0];
            var body = request.Json;
            Assert.Equal(host, request.Url.Host);
            Assert.EndsWith("/chat/completions", request.Url.AbsolutePath);
            Assert.Equal($"Bearer {AiKey}", request.Headers["Authorization"]);
            Assert.Equal(Llm.MaxOutputTokens, (int)body[field]!);
            // Sarvam's model leaves parts out in JSON mode, so it is asked in the prompt only.
            Assert.Equal(provider != "sarvam", body["response_format"] is not null);
            Assert.Contains("JSON Schema", (string)body["messages"]![0]!["content"]!);
        }
        Assert.Equal("Unknown AI service.", (await Refused(() => Llm.CompleteAsync("nobody", "m", AiKey, "s", "u"))).Message);

        // The bodies, byte for byte as the Python backend sends them.
        _outside.Calls.Clear();
        await Llm.CompleteAsync("xai", "grok", AiKey, "s", "u ünï",
            Llm.Schema("""{"type": "object", "properties": {"ok": {"type": "boolean"}}}"""), pause: 0);
        Assert.Equal("https://api.x.ai/v1/chat/completions", _outside.Calls[0].Url.ToString());
        Assert.Equal("""{"model":"grok","messages":[{"role":"system","content":"s\n\nAnswer with one JSON object and nothing else. It must match this JSON Schema:\n{\"type\": \"object\", \"properties\": {\"ok\": {\"type\": \"boolean\"}}}"},{"role":"user","content":"u ünï"}],"max_tokens":16000,"response_format":{"type":"json_object"}}""",
            _outside.Calls[0].Text);
        await Llm.CompleteAsync("openai", "gpt", AiKey, "s", "u", pause: 0);
        Assert.Equal("""{"model":"gpt","messages":[{"role":"system","content":"s"},{"role":"user","content":"u"}],"max_completion_tokens":16000}""",
            _outside.Calls[1].Text);
    }

    [Fact]
    public async Task ChatAdapterErrors()
    {
        var replies = new Queue<HttpResponseMessage>();
        _outside.Handler = _ => replies.Dequeue();
        Task<Reply> Ask() => Llm.CompleteAsync("xai", "m", AiKey, "s", "u", pause: 0);

        replies.Enqueue(FakeOutside.Answer(503, text: "busy"));
        replies.Enqueue(FakeOutside.Answer(429, new { message = "slow" }));
        replies.Enqueue(FakeOutside.Answer(200, JsonNode.Parse("""{"choices": [{"message": {"content": "ok"}}]}""")));
        Assert.Equal("ok", (await Ask()).Text);
        replies.Enqueue(FakeOutside.Answer(200, JsonNode.Parse("""{"choices": []}""")));
        Assert.Contains("could not read", (await Refused(Ask)).Message);
        replies.Enqueue(FakeOutside.Answer(200, JsonNode.Parse("""{"choices": [{"message": {"content": "cut"}, "finish_reason": "length"}]}""")));
        Assert.Equal("too_long", (await Refused(Ask)).Code);
        replies.Enqueue(FakeOutside.Answer(200, JsonNode.Parse("""{"choices": [{"message": {"content": [{"type": "text", "text": "parts"}]}}]}""")));
        Assert.Equal("parts", (await Ask()).Text);
        replies.Enqueue(FakeOutside.Answer(400, new { error = new { message = $"model {AiKey} is wrong" } }));
        var refused = await Refused(Ask);
        Assert.Equal("bad_request", refused.Code);
        Assert.DoesNotContain(AiKey, refused.Message);
        Assert.Empty(replies);

        _outside.Calls.Clear();
        _outside.Handler = _ => throw new HttpRequestException("no route");
        var offline = await Refused(Ask);
        Assert.Equal("unreachable", offline.Code);
        Assert.True(offline.Retryable);
        Assert.Equal(3, _outside.Calls.Count);
        var speech = await Refused(() => Speech.TranscribeAsync("sarvam", "saaras:v4", SpeechKey, "wav"u8.ToArray(), pause: 0));
        Assert.Equal("unreachable", speech.Code);
    }

    /// <summary>A network that inspects HTTPS re-signs it; waiting does not help, so say what to do.</summary>
    [Fact]
    public async Task AnUntrustedCertificateIsNamedAndNotRetried()
    {
        Llm.ClaudeRetries = 0;
        Exception[] failures =
        [
            new HttpRequestException("The SSL connection could not be established, see inner exception.",
                new AuthenticationException("The remote certificate is invalid because of errors in the certificate chain: PartialChain")),
            new HttpRequestException("[SSL: CERTIFICATE_VERIFY_FAILED] unable to get local issuer"),
        ];
        foreach (var failure in failures)
        {
            _outside.Handler = _ => throw failure;
            Func<Task>[] asks =
            [
                () => Llm.CompleteAsync("xai", "m", AiKey, "s", "u", pause: 0),
                () => Llm.CompleteAsync("anthropic", "m", AiKey, "s", "u"),
                () => Speech.TranscribeAsync("sarvam", "saaras:v4", SpeechKey, "wav"u8.ToArray(), pause: 0),
            ];
            foreach (var ask in asks)
            {
                _outside.Calls.Clear();
                var error = await Refused(ask);
                Assert.Equal("untrusted", error.Code);
                Assert.Contains("deploy/ca", error.Message);
                Assert.False(error.Retryable);
                Assert.Single(_outside.Calls);
            }
        }
    }

    [Fact]
    public void ExtraCertificateAuthoritiesAreTrusted()
    {
        var directory = Path.Combine(TestEnv.MeetingsDir + "-ca", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var rootRequest = new CertificateRequest("CN=Company Inspection Root", rootKey, HashAlgorithmName.SHA256);
            rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var leafRequest = new CertificateRequest("CN=api.example.test", leafKey, HashAlgorithmName.SHA256);
            using var leaf = leafRequest.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(29), [1, 2, 3, 4]);
            using var strangerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var stranger = new CertificateRequest("CN=api.example.test", strangerKey, HashAlgorithmName.SHA256)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

            File.WriteAllText(Path.Combine(directory, "company.crt"), root.ExportCertificatePem());
            File.WriteAllText(Path.Combine(directory, "notes.txt"), "not a certificate");
            File.WriteAllText(Path.Combine(directory, "broken.pem"), "not a certificate either");
            Assert.Empty(OutsideHttp.ExtraAuthorities(Path.Combine(directory, "missing")));
            var extra = OutsideHttp.ExtraAuthorities(directory);
            Assert.Single(extra);
            Assert.Equal(root.Thumbprint, extra[0].Thumbprint);

            // The usual check passed: nothing more is asked.
            Assert.True(OutsideHttp.Trusted(stranger, null, SslPolicyErrors.None, []));
            // A chain the usual authorities do not know is accepted only when it leads to an extra one.
            Assert.True(OutsideHttp.Trusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, extra));
            Assert.False(OutsideHttp.Trusted(leaf, null, SslPolicyErrors.RemoteCertificateChainErrors, []));
            Assert.False(OutsideHttp.Trusted(stranger, null, SslPolicyErrors.RemoteCertificateChainErrors, extra));
            // A certificate for another host name is never accepted, whoever signed it.
            Assert.False(OutsideHttp.Trusted(leaf, null,
                SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, extra));
            Assert.False(OutsideHttp.Trusted(leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, extra));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParseJsonToleratesFencesAndChatter()
    {
        Assert.Equal(1, Llm.ParseJson("""{"a": 1}""").GetProperty("a").GetInt32());
        Assert.Equal(1, Llm.ParseJson("```json\n{\"a\": 1}\n```").GetProperty("a").GetInt32());
        Assert.Equal(1, Llm.ParseJson("""Here you go: {"a": 1} hope it helps""").GetProperty("a").GetInt32());
        foreach (var bad in new[] { "nothing here", "[1, 2]", "{broken", "x {not json} y" })
            Assert.Equal("bad_output", Assert.Throws<ProviderError>(() => Llm.ParseJson(bad)).Code);
    }

    [Fact]
    public async Task OtherSpeechServicesUseTheWhisperFormat()
    {
        foreach (var (provider, url) in new[]
        {
            ("openai", "https://api.openai.com/v1/audio/transcriptions"),
            ("groq", "https://api.groq.com/openai/v1/audio/transcriptions"),
        })
        {
            _outside.Calls.Clear();
            var heard = await Speech.TranscribeAsync(provider, "whisper", SpeechKey, FakeOutside.Tone(1), language: "ne-IN");
            Assert.Equal("hello from whisper", heard);
            var request = _outside.Calls[0];
            Assert.Equal(url, request.Url.ToString());
            Assert.Equal($"Bearer {SpeechKey}", request.Headers["Authorization"]);
            Assert.True(request.Contains("name=\"language\"\r\n\r\nne\r\n"));
            Assert.True(request.Contains("name=\"response_format\"\r\n\r\njson\r\n"));
        }
        Assert.Equal("bad_request", (await Refused(() => Speech.TranscribeAsync("nobody", "m", SpeechKey, []))).Code);
        _outside.Calls.Clear();
        _outside.SpeechStatus = 500;
        var error = await Refused(() => Speech.TranscribeAsync("sarvam", "saaras:v4", SpeechKey, FakeOutside.Tone(1), pause: 0));
        Assert.Equal("unreachable", error.Code);
        Assert.Equal(3, _outside.Calls.Count);
    }

    [Fact]
    public async Task SpeechIsSentAsTheSameFormThePythonBackendSends()
    {
        await Speech.TranscribeAsync("sarvam", "saaras:v4", "sk-speech", "RIFFdata"u8.ToArray(), language: "ne-IN",
            terms: ["Planwise", "आशा"], mode: "codemix", pause: 0);
        var request = _outside.Calls[0];
        Assert.Equal("https://api.sarvam.ai/speech-to-text", request.Url.ToString());
        Assert.Equal("sk-speech", request.Headers["api-subscription-key"]);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        var type = request.Headers["Content-Type"];
        Assert.StartsWith("multipart/form-data; boundary=", type);
        var b = type["multipart/form-data; boundary=".Length..].Trim('"');
        Assert.Equal(
            $"--{b}\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\nsaaras:v4\r\n" +
            $"--{b}\r\nContent-Disposition: form-data; name=\"language_code\"\r\n\r\nne-IN\r\n" +
            $"--{b}\r\nContent-Disposition: form-data; name=\"mode\"\r\n\r\ncodemix\r\n" +
            $"--{b}\r\nContent-Disposition: form-data; name=\"keyterms\"\r\n\r\n[\"Planwise\", \"आशा\"]\r\n" +
            $"--{b}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"piece.wav\"\r\nContent-Type: audio/wav\r\n\r\nRIFFdata\r\n" +
            $"--{b}--\r\n",
            request.Text);
        // Another model takes no key terms; the whisper format takes the language only when it is known.
        await Speech.TranscribeAsync("sarvam", "other", "sk-speech", "RIFFdata"u8.ToArray(), terms: ["a"], pause: 0);
        Assert.False(_outside.Calls[1].Contains("keyterms"));
        Assert.True(_outside.Calls[1].Contains("name=\"language_code\"\r\n\r\nunknown\r\n"));
        Assert.True(_outside.Calls[1].Contains("name=\"mode\"\r\n\r\ntranscribe\r\n"));
        await Speech.TranscribeAsync("groq", "whisper", "sk-speech", "RIFFdata"u8.ToArray(), pause: 0);
        Assert.False(_outside.Calls[2].Contains("name=\"language\""));
        // No more than fifty terms go out.
        var many = Enumerable.Range(0, 60).Select(i => $"term{i}").ToList();
        await Speech.TranscribeAsync("sarvam", "saaras:v4", "sk-speech", "RIFFdata"u8.ToArray(), terms: many, pause: 0);
        Assert.True(_outside.Calls[3].Contains("\"term49\"]"));
        Assert.False(_outside.Calls[3].Contains("term50"));
    }

    /// <summary>The words sent to the model are the Python backend's, to the letter (hashes made by it).</summary>
    [Fact]
    public void PromptsAndSchemasAreThePythonBackendsOwn()
    {
        Assert.Equal("2ee9869db3063d843ae06809b4f494657f72c7de15bb22aae71d6a2ec125b5bd",
            Sha256(MeetingJobs.CorrectSystem("Nepali", "Planwise, आशा")));
        Assert.Equal("e712ad8d2d92ef4597404279be4ac756ef728d0d0f467ae0084d0c0ddb58a35d",
            Sha256(MeetingJobs.MinutesSystem("English", 40)));
        Assert.Equal("640f7b01fa90f5ded59ecdc4c13061331bded585b146f08222fe9700f74eb741", Sha256(Assist.DescriptionSystem));
        Assert.Equal("0aec46bb04096432dd99adc73182b4efd45331170b545604b8ea3154694e8f70", Sha256(Assist.SubtasksSystem));
        Assert.Equal("954c9c7d9605cd09475422ffd54fc47bfe0dcabd1781bf13e991e7b2bc1af323",
            Sha256(MeetingJobs.MinutesSystem("Nepali", 40)
                + "\n\nAnswer with one JSON object and nothing else. It must match this JSON Schema:\n"
                + PyFormat.JsonDumps(MeetingJobs.MinutesSchema)));
        Assert.Equal("bc1bcb66719fa683ad7e55961dd0c2ab3fbd011919ce4399483618392e3cb80b",
            Sha256(PyFormat.JsonDumps(Assist.SubtasksSchema)));
        var silence = Integrations.SilenceWav();
        Assert.Equal(32044, silence.Length);
        Assert.Equal("d9d5f95abd70859edf1c2c7d21333c3f54ea173420733205942d111a5e84e0ff", Convert.ToHexStringLower(SHA256.HashData(silence)));
        var calendar = MeetingJobs.Calendar(new DateOnly(2026, 12, 8));
        Assert.StartsWith("Tue 2026-12-08 (meeting day); Wed 2026-12-09; ", calendar);
        Assert.Equal("12e79ac57ba17ce69068b82c913c45f5292c2d0d049af2334da4dc9742728b23", Sha256(calendar));
    }

    [Fact]
    public void ModelAnswersAreReadAsStrictlyAsBefore()
    {
        static MeetingJobs.MinutesOut? Read(string json)
        {
            using var document = JsonDocument.Parse(json);
            return MeetingJobs.ReadMinutes(document.RootElement);
        }

        var whole = Read(FakeOutside.Minutes().ToJsonString());
        Assert.NotNull(whole);
        Assert.Equal(2, whole.Tasks.Count);
        Assert.Equal("Asha", whole.Tasks[0].Owner);
        // A part missing, or of the wrong kind, and the answer is not believed.
        Assert.Null(Read("""{"summary": "", "decisions": []}"""));
        Assert.Null(Read("""{"summary": "s", "minutes_markdown": "m", "decisions": "none", "tasks": []}"""));
        Assert.Null(Read("""{"summary": "s", "minutes_markdown": "m", "decisions": [], "tasks": [{"title": 5}]}"""));
        Assert.Null(Read("""[1]"""));
        var empty = Read("""{"summary": "s", "minutes_markdown": "m", "decisions": [], "tasks": []}""");
        Assert.NotNull(empty);
        Assert.Empty(empty.Tasks);

        Assert.Equal(new DateOnly(2026, 12, 11), MeetingJobs.ParseDate("2026-12-11"));
        Assert.Equal(new DateOnly(2026, 12, 11), MeetingJobs.ParseDate("20261211"));
        Assert.Equal(new DateOnly(2026, 12, 11), MeetingJobs.ParseDate("2026-W50-5"));
        foreach (var bad in new[] { "soon", "", "2026-13-01", "2026-02-30", "11/12/2026", "2026-12-11T10:00:00" })
            Assert.Null(MeetingJobs.ParseDate(bad));
    }

    [Fact]
    public void FfmpegIsRunWithTheSameArguments()
    {
        Assert.Equal(
        [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-protocol_whitelist", "file",
            "-i", "/m/source.bin",
            "-map", "0:a:0", "-vn", "-ac", "1", "-c:a", "libopus", "-b:a", "32k", "-t", "14429", "/m/master.webm",
            "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-t", "14429",
            "-f", "segment", "-segment_time", "29",
            "/m/pieces/p_%05d.wav",
        ], MeetingJobs.FfmpegArguments("/m/source.bin", "/m", 4 * 3600));
        Assert.Equal("ffmpeg", TestEnv.MakeSettings(new Dictionary<string, string?> { ["IMAGEIO_FFMPEG_EXE"] = "" }).FfmpegExe);
        Assert.Equal("/opt/ffmpeg", TestEnv.MakeSettings(new Dictionary<string, string?> { ["IMAGEIO_FFMPEG_EXE"] = "/opt/ffmpeg" }).FfmpegExe);
    }
}
