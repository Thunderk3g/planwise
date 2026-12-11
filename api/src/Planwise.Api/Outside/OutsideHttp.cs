using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Planwise.Core;

namespace Planwise.Outside;

/// <summary>
/// An outside service refused or failed. <see cref="Code"/> is one of: key_rejected, no_credit,
/// bad_model, rate_limited, unreachable, untrusted, bad_request, refused, too_long, bad_output.
/// </summary>
public sealed class ProviderError(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    /// <summary>Waiting and trying again can help.</summary>
    public bool Retryable => Code is "rate_limited" or "unreachable";
}

/// <summary>The call never got an answer (httpx's HTTPError in the Python release).</summary>
public sealed class OutsideTransportException(string message, Exception inner) : Exception(message, inner);

/// <summary>An answer from an outside service, read into memory.</summary>
public sealed class OutsideResponse(int status, byte[] body, IReadOnlyDictionary<string, string> headers)
{
    public int Status { get; } = status;
    public byte[] Body { get; } = body;
    /// <summary>Header names in lower case; a repeated header keeps its values joined by ", ".</summary>
    public IReadOnlyDictionary<string, string> Headers { get; } = headers;

    public string Text => Encoding.UTF8.GetString(Body);

    /// <summary>The body as JSON; a <see cref="JsonException"/> when it is not JSON.</summary>
    public JsonElement Json()
    {
        using var document = JsonDocument.Parse(Body);
        return document.RootElement.Clone();
    }

    public JsonElement? TryJson()
    {
        try
        {
            return Json();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// One place that makes HTTP calls to outside services (app/integrations/http.py), so tests
/// can swap the transport. A call goes to a fixed host or it fails: no redirects are followed.
/// The server's proxy settings (HTTPS_PROXY, NO_PROXY) apply, as they did with httpx.
/// </summary>
public static class OutsideHttp
{
    /// <summary>
    /// Extra certificate authorities to trust, as .crt, .pem or .cer files (docs/meetings.md).
    /// Needed where the company network inspects HTTPS and re-signs it with its own authority.
    /// </summary>
    public const string ExtraCaDir = "/etc/planwise/ca";

    /// <summary>Tests set this to a fake handler. In production it stays null.</summary>
    public static HttpMessageHandler? Transport { get; set; }

    /// <summary>Where this class reports a certificate file it could not read. Set at start-up.</summary>
    public static ILogger Log { get; set; } = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>
    {
        ["key_rejected"] = "The service rejected the key. Ask a Planwise admin to replace it in Admin, Meetings and AI.",
        ["no_credit"] = "The account for this key has no credit or quota left.",
        ["bad_model"] = "The service does not know this model name. Ask a Planwise admin to check it in Admin, Meetings and AI.",
        ["rate_limited"] = "The service is limiting requests right now. Try again in a few minutes.",
        ["unreachable"] = "Planwise could not reach the service. Check the server's internet access.",
        ["untrusted"] = "The connection to the service is not trusted: its certificate is signed by " +
            "an authority this server does not know. If your network inspects HTTPS traffic, add its " +
            "certificate to deploy/ca on the server (docs/meetings.md).",
        ["refused"] = "The AI service declined to process this text.",
        ["too_long"] = "This is too long for the chosen AI model.",
        ["bad_output"] = "The AI service returned an answer Planwise could not read.",
    };

    public static ProviderError Error(string code) => new(code, Messages[code]);

    // --- trust -----------------------------------------------------------------------------

    private static readonly ConcurrentDictionary<string, X509Certificate2Collection> TrustCache = new();

    /// <summary>
    /// The certificates the admin put in deploy/ca, read once per process. They are trusted in
    /// addition to the usual public authorities, never instead of them.
    /// </summary>
    public static X509Certificate2Collection ExtraAuthorities(string directory = ExtraCaDir) =>
        TrustCache.GetOrAdd(directory, static dir =>
        {
            var found = new X509Certificate2Collection();
            if (!Directory.Exists(dir)) return found;
            foreach (var file in Directory.EnumerateFiles(dir).Order(StringComparer.Ordinal))
            {
                if (Path.GetExtension(file).ToLowerInvariant() is not (".crt" or ".pem" or ".cer")) continue;
                try
                {
                    var before = found.Count;
                    found.ImportFromPemFile(file);
                    if (found.Count == before) found.Add(X509CertificateLoader.LoadCertificateFromFile(file));
                }
                catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    Log.LogWarning("certificate file {File} in {Directory} could not be read: {Reason}",
                        Path.GetFileName(file), dir, ex.Message);
                }
            }
            return found;
        });

    /// <summary>
    /// Whether the service's certificate is acceptable: the usual check passed, or the only
    /// problem is the chain and it leads to one of the extra authorities. A certificate for
    /// another host name is never accepted.
    /// </summary>
    internal static bool Trusted(X509Certificate? certificate, X509Chain? presented, SslPolicyErrors errors,
        X509Certificate2Collection extra)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || extra.Count == 0) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(extra);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (presented is not null)
            foreach (var element in presented.ChainElements) chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        using var leaf = new X509Certificate2(certificate);
        return chain.Build(leaf);
    }

    // --- sending ---------------------------------------------------------------------------

    private static readonly ConcurrentDictionary<double, HttpMessageInvoker> Clients = new();

    private static HttpMessageInvoker Client(TimeSpan timeout) =>
        Clients.GetOrAdd(timeout.TotalSeconds, _ => new HttpMessageInvoker(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            // Nothing about the request that caused the call goes out with it (no trace headers).
            ActivityHeadersPropagator = null,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = timeout,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = static (_, certificate, chain, errors) =>
                    Trusted(certificate, chain, errors, ExtraAuthorities()),
            },
            // The time limit applies to each step, as httpx applies it: connecting, each write
            // and each wait for more of the answer. A long answer that keeps arriving is fine.
            ConnectCallback = async (context, cancel) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    limit.CancelAfter(timeout);
                    await socket.ConnectAsync(context.DnsEndPoint, limit.Token);
                    return new StepTimeoutStream(new NetworkStream(socket, ownsSocket: true), timeout);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        }, disposeHandler: true));

    /// <summary>
    /// Send one request and read the whole answer. Any status is an answer; only a call that got
    /// none throws (<see cref="OutsideTransportException"/>). The caller's request is not
    /// cancelled when a browser goes away: the outside call is paid for either way, and its use
    /// is recorded.
    /// </summary>
    public static async Task<OutsideResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout)
    {
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        if (!request.Headers.Contains("User-Agent"))
            request.Headers.TryAddWithoutValidation("User-Agent", $"dotnet/{Environment.Version.ToString(2)}");
        try
        {
            if (Transport is { } fake)
            {
                using var invoker = new HttpMessageInvoker(fake, disposeHandler: false);
                using var faked = await invoker.SendAsync(request, CancellationToken.None);
                return await ReadAsync(faked);
            }
            using var response = await Client(timeout).SendAsync(request, CancellationToken.None);
            return await ReadAsync(response);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException
            or AuthenticationException or OperationCanceledException or TimeoutException)
        {
            throw new OutsideTransportException(ex.Message, ex);
        }
    }

    private static async Task<OutsideResponse> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsByteArrayAsync();
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
            headers[name.ToLowerInvariant()] = string.Join(", ", values);
        return new OutsideResponse((int)response.StatusCode, body, headers);
    }

    /// <summary>Tests set this so that waits between attempts take no time. In production it stays false.</summary>
    internal static bool NoPauses { get; set; }

    /// <summary>Wait between attempts.</summary>
    public static Task PauseAsync(double seconds) =>
        seconds > 0 && !NoPauses ? Task.Delay(TimeSpan.FromSeconds(seconds)) : Task.CompletedTask;

    // --- naming what went wrong ------------------------------------------------------------------

    /// <summary>
    /// Why a call never got an answer: an untrusted certificate is named, because waiting and
    /// trying again does not fix it.
    /// </summary>
    public static ProviderError ConnectionError(Exception error)
    {
        for (var seen = error; seen is not null; seen = seen.InnerException)
        {
            if (seen.Message.Contains("CERTIFICATE_VERIFY_FAILED", StringComparison.Ordinal)
                || (seen is AuthenticationException && seen.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase)))
                return Error("untrusted");
        }
        return Error("unreachable");
    }

    /// <summary>Python's str.split() then " ".join: whitespace runs become single spaces, trimmed.</summary>
    internal static string OneLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Vendor error text, safe to store and show: one line, short, never the key.</summary>
    public static string Scrub(string text, string secret)
    {
        var cleaned = OneLine(text);
        if (secret.Length > 0) cleaned = cleaned.Replace(secret, "[key]", StringComparison.Ordinal);
        return PyFormat.Cut(cleaned, 300);
    }

    public static ProviderError ErrorForStatus(int status, string detail, string secret)
    {
        var lowered = detail.ToLowerInvariant();
        if (status is 401 or 403) return Error("key_rejected");
        if (status == 402 || lowered.Contains("quota", StringComparison.Ordinal) || lowered.Contains("credit", StringComparison.Ordinal)
            || lowered.Contains("billing", StringComparison.Ordinal))
            return Error("no_credit");
        if (status == 404) return Error("bad_model");
        if (status == 429) return Error("rate_limited");
        if (status >= 500) return Error("unreachable");
        return new ProviderError("bad_request", $"The service refused the request: {Scrub(detail, secret)}");
    }

    /// <summary>What the vendor said went wrong, from the usual places in an error body.</summary>
    public static string VendorDetail(OutsideResponse response)
    {
        if (response.TryJson() is not { } body) return PyFormat.Cut(response.Text, 300);
        var error = PyFormat.Get(body, "error");
        if (error is { ValueKind: JsonValueKind.Object } errorObject)
        {
            var message = PyFormat.Get(errorObject, "message");
            return PyFormat.Str(PyFormat.Truthy(message) ? message!.Value : errorObject);
        }
        if (body.ValueKind == JsonValueKind.Object && PyFormat.Get(body, "message") is { } top && PyFormat.Truthy(top))
            return PyFormat.Str(top);
        return PyFormat.Cut(PyFormat.Str(PyFormat.Truthy(error) ? error!.Value : body), 300);
    }

    /// <summary>
    /// A stream whose reads and writes each give up after the time limit, so a service that
    /// stops answering mid-way does not hold a worker for ever.
    /// </summary>
    private sealed class StepTimeoutStream(Stream inner, TimeSpan timeout) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                return await inner.ReadAsync(buffer, limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("The service did not answer in time.", new TimeoutException());
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await inner.WriteAsync(buffer, limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("The service did not take the request in time.", new TimeoutException());
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
