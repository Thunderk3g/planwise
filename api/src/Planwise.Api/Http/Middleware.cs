using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Planwise.Core;
using Planwise.Data;

namespace Planwise.Http;

/// <summary>
/// Use Caddy's X-Request-ID when it looks valid; otherwise make one. Echo it back.
/// Also the one place errors become responses: AppError -> its catalogue entry, request
/// parsing problems -> 422/413, anything else -> 500 internal_error with the request ID.
/// </summary>
public sealed partial class RequestIdMiddleware(RequestDelegate next, ILogger<RequestIdMiddleware> log)
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]{8,64}$")]
    private static partial Regex RequestIdRe();

    /// <summary>Sent with "busy" answers: long enough for a burst to drain, short enough to feel like a pause.</summary>
    public const int BusyRetrySeconds = 5;

    public async Task InvokeAsync(HttpContext http)
    {
        var incoming = http.Request.Headers["X-Request-ID"].ToString();
        var requestId = RequestIdRe().IsMatch(incoming) ? incoming : Guid.NewGuid().ToString("N");
        RequestContext.RequestId = requestId;
        http.Response.OnStarting(() =>
        {
            http.Response.Headers["X-Request-ID"] = requestId;
            return Task.CompletedTask;
        });
        try
        {
            await next(http);
        }
        catch (AppError error) when (!http.Response.HasStarted)
        {
            http.Response.Clear();
            await Errors.WriteAsync(http, error.Code, message: error.Message, details: error.Details, headers: error.Headers);
        }
        catch (BadHttpRequestException ex) when (!http.Response.HasStarted)
        {
            http.Response.Clear();
            if (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
                await Errors.WriteAsync(http, "payload_too_large");
            else
                await Errors.WriteAsync(http, "validation_failed", details: new Dictionary<string, object?>
                {
                    ["fields"] = new[] { new Dictionary<string, object?> { ["field"] = "query", ["problem"] = ex.Message } },
                });
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            // The browser went away; nothing to answer.
        }
        catch (Exception ex) when (PlanwiseDb.IsPoolExhausted(ex))
        {
            // Every database connection stayed busy for the whole wait: the server has more
            // work than it can do. Say so (503, try again shortly), not "something broke".
            // One line, no stack trace: under load there is one of these per refused request.
            log.LogWarning("no free database connection {Method} {Path}", http.Request.Method, http.Request.Path.Value);
            if (http.Response.HasStarted) throw;
            http.Response.Clear();
            http.Response.Headers.Connection = "close";
            await Errors.WriteAsync(http, "service_unavailable",
                headers: new Dictionary<string, string> { ["Retry-After"] = BusyRetrySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
        catch (Exception ex)
        {
            log.LogError(ex, "unhandled error {Method} {Path}", http.Request.Method, http.Request.Path.Value);
            if (http.Response.HasStarted) throw;
            http.Response.Clear();
            http.Response.Headers.Connection = "close";
            await Errors.WriteAsync(http, "internal_error");
        }
    }
}

/// <summary>Strict headers on every API response; a route may set its own CSP (e.g. attachments).</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext http)
    {
        http.Response.OnStarting(() =>
        {
            var headers = http.Response.Headers;
            if (!headers.ContainsKey("Content-Security-Policy")) headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            if (!headers.ContainsKey("Cache-Control")) headers.CacheControl = "no-store";
            if (!headers.ContainsKey("X-Content-Type-Options")) headers["X-Content-Type-Options"] = "nosniff";
            // The builder's credit; see NOTICE (scripts/check-attribution.sh looks for this line).
            if (!headers.ContainsKey("X-Built-By")) headers["X-Built-By"] = "Wisp-tech";
            return Task.CompletedTask;
        });
        return next(http);
    }
}

/// <summary>Reject bodies over the limit, by Content-Length and while streaming (B3).</summary>
public sealed partial class BodyLimitMiddleware(RequestDelegate next, Config.Settings settings)
{
    [GeneratedRegex(@"^/api/v1/(projects|portal/desks)/[^/]+/uploads$")]
    public static partial Regex UploadPathRe();

    public long LimitFor(HttpRequest request) =>
        request.Method == "POST" && UploadPathRe().IsMatch(request.Path.Value ?? "")
            ? settings.UploadBodyLimitBytes
            : settings.BodyLimitBytes;

    public async Task InvokeAsync(HttpContext http)
    {
        var limit = LimitFor(http.Request);
        if (http.Request.ContentLength is { } declared && declared > limit)
        {
            http.Response.Headers.Connection = "close";
            await Errors.WriteAsync(http, "payload_too_large");
            return;
        }
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = limit;
        else http.Request.Body = new LimitedStream(http.Request.Body, limit);
        await next(http);
    }

    /// <summary>For servers without a body size feature (the test server).</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));
        private int Count(int n)
        {
            _read += n;
            if (_read > limit) throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// One transaction per request: begun before the handler, committed after it returns and
/// before the response is written, so no request holds a database connection while its
/// answer goes out. An exception rolls everything back.
///
/// A handler may give the connection back in the middle (<see cref="PlanwiseDb.ReleaseAsync"/>:
/// before a password is hashed or a file arrives) and begin again afterwards; the filter
/// commits whatever is open when the handler returns.
/// </summary>
public sealed class UnitOfWorkFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<NoTransaction>() is not null)
            return await next(context);
        await ReceiveBodyAsync(context.HttpContext);
        var db = context.HttpContext.RequestServices.GetRequiredService<PlanwiseDb>();
        await db.EnsureTransactionAsync();
        object? result;
        try
        {
            result = await next(context);
            await db.ReleaseAsync();
        }
        finally
        {
            // Still open only when the handler or the commit failed: roll back.
            if (db.Database.CurrentTransaction is { } open) await open.DisposeAsync();
        }
        AfterCommit.Run(context.HttpContext);
        return result;
    }

    /// <summary>
    /// Take in the request body before the transaction begins, so a body that arrives slowly
    /// holds none of the few pooled connections. Bodies here are at most 1 MB (the body limit
    /// middleware has set that); a file upload is streamed to disk by its handler instead,
    /// which gives its connection back while the file arrives.
    /// </summary>
    private static async Task ReceiveBodyAsync(HttpContext http)
    {
        var request = http.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)) return;
        if (request.ContentLength == 0) return;
        if (HttpMethods.IsPost(request.Method) && BodyLimitMiddleware.UploadPathRe().IsMatch(request.Path.Value ?? "")) return;
        var body = new MemoryStream();
        await request.Body.CopyToAsync(body, http.RequestAborted);
        body.Position = 0;
        request.Body = body;
    }
}

/// <summary>Endpoint metadata: run the handler without the request transaction.</summary>
public sealed class NoTransaction
{
    public static readonly NoTransaction Instance = new();
}

public static class NoTransactionExtensions
{
    public static TBuilder NoTransaction<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(Http.NoTransaction.Instance);
}

/// <summary>
/// Work to do once the request's transaction has committed (Python's BackgroundTasks):
/// sending an email, for example. Runs after the response, in its own DI scope.
/// </summary>
public static class AfterCommit
{
    private const string Key = "planwise.after_commit";

    public static void Add(HttpContext http, Func<IServiceProvider, Task> work)
    {
        if (http.Items[Key] is not List<Func<IServiceProvider, Task>> list)
            http.Items[Key] = list = [];
        list.Add(work);
    }

    internal static void Run(HttpContext http)
    {
        if (http.Items[Key] is not List<Func<IServiceProvider, Task>> list || list.Count == 0) return;
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var log = http.RequestServices.GetRequiredService<ILogger<UnitOfWorkFilter>>();
        http.Response.OnCompleted(async () =>
        {
            foreach (var work in list)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await work(scope.ServiceProvider);
                }
                catch (Exception ex)
                {
                    log.LogError(ex, "background work failed");
                }
            }
        });
    }
}


/// <summary>
/// Once the licence has ended (Services/Licence.cs), refuses every change through the API, so
/// Planwise is read-only. Sign-in, sign-out, passwords and notifications stay open.
/// </summary>
public sealed class LicenceMiddleware(RequestDelegate next, Config.Settings settings)
{
    private static readonly HashSet<string> Reads = ["GET", "HEAD", "OPTIONS"];

    public async Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path.Value ?? "";
        if (!Reads.Contains(http.Request.Method)
            && path.StartsWith(ApiApp.ApiPrefix, StringComparison.Ordinal)
            && Services.Licence.Expired(settings)
            && !Services.Licence.WriteAllowed(path[ApiApp.ApiPrefix.Length..]))
        {
            await Errors.WriteAsync(http, "licence_ended");
            return;
        }
        await next(http);
    }
}
