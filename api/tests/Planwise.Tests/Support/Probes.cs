using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planwise.Data;

namespace Planwise.Tests.Support;

/// <summary>Middleware that runs outside everything the API adds itself.</summary>
public sealed class OuterMiddleware(Func<HttpContext, RequestDelegate, Task> run) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(inner => http => run(http, inner));
        next(app);
    };
}

/// <summary>What the tests watch from outside a request.</summary>
public static class Probes
{
    /// <summary>The address a test request says it comes from.</summary>
    public const string AddressHeader = "X-Test-Client-Address";

    public static Task ClientAddress(HttpContext http, RequestDelegate next)
    {
        if (http.Request.Headers.TryGetValue(AddressHeader, out var address) && IPAddress.TryParse(address, out var ip))
            http.Connection.RemoteIpAddress = ip;
        return next(http);
    }

    /// <summary>A client whose requests all come from one address.</summary>
    public static Api From(this Api api, string address)
    {
        api.Http.DefaultRequestHeaders.Add(AddressHeader, address);
        return api;
    }

    /// <summary>
    /// Notes how many pooled connections the API holds at the moment each answer begins to be
    /// sent (after the endpoint has returned, before the first byte goes out).
    /// </summary>
    public static Action<IServiceCollection> HeldWhenAnswering(List<int> held) => services =>
        services.AddSingleton<IStartupFilter>(new OuterMiddleware((http, next) =>
        {
            var gauge = http.RequestServices.GetRequiredService<ConnectionGauge>();
            http.Response.OnStarting(() =>
            {
                lock (held) held.Add(gauge.InUse);
                return Task.CompletedTask;
            });
            return next(http);
        }));

    /// <summary>
    /// Notes how many pooled connections the API holds each time a request body is read, and
    /// lets the test hold the body back for a moment as a slow connection would.
    /// </summary>
    public static Action<IServiceCollection> HeldWhileReceiving(List<int> held, Func<string, bool> path) => services =>
        services.AddSingleton<IStartupFilter>(new OuterMiddleware((http, next) =>
        {
            if (path(http.Request.Path.Value ?? ""))
            {
                var gauge = http.RequestServices.GetRequiredService<ConnectionGauge>();
                http.Request.Body = new WatchedStream(http.Request.Body, () => { lock (held) held.Add(gauge.InUse); });
            }
            return next(http);
        }));

    private sealed class WatchedStream(Stream inner, Action onRead) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            onRead();
            return inner.Read(buffer, offset, count);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onRead();
            await Task.Delay(5, cancellationToken); // a body that takes a moment to arrive
            return await inner.ReadAsync(buffer, cancellationToken);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Every SQL statement the API's requests send, in order.</summary>
public sealed class StatementLog : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    private readonly List<string> _statements = [];

    public IReadOnlyList<string> Statements
    {
        get { lock (_statements) return _statements.ToList(); }
    }

    public void Clear()
    {
        lock (_statements) _statements.Clear();
    }

    /// <summary>For <c>AppWith(services: ...)</c>.</summary>
    public Action<IServiceCollection> Install => services =>
        services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>(this);

    private void Note(System.Data.Common.DbCommand command)
    {
        lock (_statements) _statements.Add(command.CommandText);
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result)
    {
        Note(command);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object>> ScalarExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }
}

/// <summary>Keeps what the API logs, for tests about what is and is not written to the log.</summary>
public sealed class LogSink : ILoggerProvider
{
    public sealed record Line(LogLevel Level, string Category, string Text, Exception? Error);

    public ConcurrentQueue<Line> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);

    public void Dispose() { }

    private sealed class Sink(LogSink owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Lines.Enqueue(new Line(logLevel, category, formatter(state, exception), exception));
    }
}
