using System.Data.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Planwise.Data;

namespace Planwise.Tests.Support;

/// <summary>
/// The SQL statements the API sends while <see cref="Record"/> is open: for tests that are about
/// how a route asks the database (one counting statement, the order of row locks), the
/// counterpart of SQLAlchemy's <c>before_cursor_execute</c> event in the Python tests.
/// </summary>
public sealed class SqlLog : DbCommandInterceptor
{
    private readonly Lock _gate = new();
    private List<(string Sql, Dictionary<string, object?> Parameters)>? _open;

    /// <summary>An API on the in-memory test server whose database commands pass through this log.</summary>
    public WebApplication App(TestEnv env)
    {
        var app = ApiApp.Build(env.Settings, builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Services.ConfigureDbContext<PlanwiseDb>(options => options.AddInterceptors(this));
        });
        app.StartAsync().GetAwaiter().GetResult();
        return app;
    }

    /// <summary>Runs <paramref name="work"/> and returns what it answered and the statements sent meanwhile.</summary>
    public async Task<(T Result, List<(string Sql, Dictionary<string, object?> Parameters)> Commands)> Record<T>(Func<Task<T>> work)
    {
        var commands = new List<(string, Dictionary<string, object?>)>();
        lock (_gate) _open = commands;
        try
        {
            return (await work(), commands);
        }
        finally
        {
            lock (_gate) _open = null;
        }
    }

    /// <summary>The table each <c>FOR UPDATE</c> statement locks, in the order the locks were taken.</summary>
    public static List<string> Locked(IEnumerable<(string Sql, Dictionary<string, object?> Parameters)> commands) =>
        commands.Where(c => c.Sql.Contains("FOR UPDATE", StringComparison.Ordinal))
            .Select(c => c.Sql.Split("FROM ", 2)[1].Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)[0])
            .ToList();

    private void Note(DbCommand command)
    {
        lock (_gate)
            _open?.Add((command.CommandText, command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value)));
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Note(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Note(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Note(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Note(command);
        return ValueTask.FromResult(result);
    }
}
