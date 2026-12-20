using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StackExchange.Redis;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Services;

namespace Planwise.Tests.Support;

/// <summary>
/// One migrated test database per test run, as the Python conftest did. Needs the compose
/// Postgres (with the Planwise roles) and Valkey. Environment: TEST_PG_HOST, TEST_PG_PORT,
/// POSTGRES_SUPERUSER_PASSWORD, PLANWISE_OWNER_PASSWORD, PLANWISE_APP_PASSWORD, VALKEY_URL,
/// TEST_DB (default planwise_test_dotnet), TEST_ATTACHMENTS_DIR, TEST_MEETINGS_DIR.
/// </summary>
public sealed class TestEnv : IAsyncLifetime
{
    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    public static readonly string PgHost = Env("TEST_PG_HOST", "postgres");
    public static readonly int PgPort = int.Parse(Env("TEST_PG_PORT", "5432"));
    public static readonly string Database = Env("TEST_DB", "planwise_test_dotnet");
    public static readonly string ValkeyUrl = Env("VALKEY_URL", "redis://valkey:6379/14");
    public static readonly string AttachmentsDir = Env("TEST_ATTACHMENTS_DIR", Path.Combine(Path.GetTempPath(), "planwise-test-attachments"));
    public static readonly string MeetingsDir = Env("TEST_MEETINGS_DIR", Path.Combine(Path.GetTempPath(), "planwise-test-meetings"));
    private static readonly string SuperPassword = Env("POSTGRES_SUPERUSER_PASSWORD", "dev-superuser");
    public static readonly string OwnerPassword = Env("PLANWISE_OWNER_PASSWORD", "dev-owner");
    public static readonly string AppPassword = Env("PLANWISE_APP_PASSWORD", "dev-app");

    /// <summary>TRUNCATE ... CASCADE empties everything else.</summary>
    private const string AppTables = "users, projects, job_runs, project_groups, teams, clients";

    public Settings Settings { get; private set; } = null!;

    public static Settings MakeSettings(IDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["PLANWISE_ENV"] = "test",
            ["POSTGRES_HOST"] = PgHost,
            ["POSTGRES_PORT"] = PgPort.ToString(),
            ["POSTGRES_DB"] = Database,
            ["PLANWISE_APP_PASSWORD"] = AppPassword,
            ["PLANWISE_OWNER_PASSWORD"] = OwnerPassword,
            ["VALKEY_URL"] = ValkeyUrl,
            ["PLANWISE_TZ"] = "Asia/Kathmandu",
            ["PLANWISE_SECRET_KEY"] = "test-secret-key-0123456789",
            ["FAST_PASSWORD_HASHING"] = "1",
            ["ATTACHMENTS_DIR"] = AttachmentsDir,
            ["MEETINGS_DIR"] = MeetingsDir,
            // The developer's own environment must not leak into the tests.
            ["CADDY_TLS"] = "internal",
            ["PLANWISE_DOMAIN"] = "localhost",
            ["PLANWISE_HTTPS_PORT"] = "443",
            ["PLANWISE_HTTP_PORT"] = "80",
            ["DISK_MIN_FREE_BYTES"] = "1024",
            ["DISK_MIN_FREE_RATIO"] = "0",
            ["SMTP_HOST"] = "",
            ["SMTP_FROM"] = "",
            // The licence (Services/Licence.cs) has fixed dates; tests run as if on a day inside
            // them, so the suite keeps passing after the licence ends. LicenceTests moves it.
            ["PLANWISE_TEST_LICENCE_DATE"] = "2026-06-15",
        };
        foreach (var (k, v) in overrides ?? new Dictionary<string, string?>()) values[k] = v;
        return Settings.FromEnvironment(values);
    }

    private static string SuperuserCs(string db) => new NpgsqlConnectionStringBuilder
    {
        Host = PgHost, Port = PgPort, Username = "postgres", Password = SuperPassword, Database = db,
        Pooling = false,
    }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await using (var conn = new NpgsqlConnection(SuperuserCs("postgres")))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Database}\" WITH (FORCE)", conn).ExecuteNonQueryAsync();
            await new NpgsqlCommand($"CREATE DATABASE \"{Database}\" OWNER planwise_owner", conn).ExecuteNonQueryAsync();
        }
        await using (var conn = new NpgsqlConnection(SuperuserCs(Database)))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand(await File.ReadAllTextAsync(DatabaseSqlPath()), conn).ExecuteNonQueryAsync();
        }
        Settings = MakeSettings();
        await Migrator.MigrateAsync(Settings.OwnerConnectionString);
        Security.UseFastHashing(true);
    }

    private static string DatabaseSqlPath()
    {
        if (Environment.GetEnvironmentVariable("PLANWISE_DATABASE_SQL") is { Length: > 0 } p) return p;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "deploy", "postgres", "database.sql")))
            dir = dir.Parent;
        return dir is null
            ? throw new FileNotFoundException("deploy/postgres/database.sql not found; set PLANWISE_DATABASE_SQL")
            : Path.Combine(dir.FullName, "deploy", "postgres", "database.sql");
    }

    /// <summary>Empties every table and the Valkey test database (call between tests).</summary>
    public async Task ResetAsync()
    {
        await using (var conn = new NpgsqlConnection(Settings.OwnerConnectionString))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand($"TRUNCATE {AppTables} CASCADE", conn).ExecuteNonQueryAsync();
        }
        var (options, db) = RateLimiter.ParseUrl(ValkeyUrl);
        options.AllowAdmin = true;
        await using var redis = await ConnectionMultiplexer.ConnectAsync(options);
        await redis.GetServer(redis.GetEndPoints()[0]).FlushDatabaseAsync(db);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A database context for arranging test data (call SaveChangesAsync yourself).</summary>
    public PlanwiseDb Db()
    {
        var options = new DbContextOptionsBuilder<PlanwiseDb>();
        PlanwiseDb.Configure(options, Settings.AppConnectionString);
        return new PlanwiseDb(options.Options);
    }

    /// <summary>
    /// The API on an in-memory test server. A request may name the address it comes from
    /// (<see cref="Probes.AddressHeader"/>): the test server has none of its own.
    /// </summary>
    public WebApplication App(Settings? settings = null, Action<IServiceCollection>? services = null)
    {
        var app = ApiApp.Build(settings ?? Settings, b =>
        {
            b.WebHost.UseTestServer();
            b.Services.AddSingleton<IStartupFilter>(new OuterMiddleware(Probes.ClientAddress));
            services?.Invoke(b.Services);
        });
        app.StartAsync().GetAwaiter().GetResult();
        return app;
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<TestEnv>;

/// <summary>Base class for API tests: a clean database and Valkey before every test.</summary>
[Collection("api")]
public abstract class ApiTest(TestEnv env) : IAsyncLifetime
{
    protected TestEnv Env { get; } = env;
    private WebApplication? _app;
    private readonly List<WebApplication> _extraApps = [];

    protected WebApplication App => _app ??= Env.App();

    protected WebApplication AppWith(IDictionary<string, string?> overrides)
    {
        var app = Env.App(TestEnv.MakeSettings(overrides));
        _extraApps.Add(app);
        return app;
    }

    /// <summary>An app with other settings (a record: <c>settings with { ... }</c>) or extra services.</summary>
    protected WebApplication AppWith(Settings? settings = null, Action<IServiceCollection>? services = null)
    {
        var app = Env.App(settings, services);
        _extraApps.Add(app);
        return app;
    }

    public virtual async ValueTask InitializeAsync() => await Env.ResetAsync();

    public virtual async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        foreach (var app in _extraApps) await app.DisposeAsync();
    }

    protected Api Client(WebApplication? app = null) => new((app ?? App).GetTestClient());

    protected async Task<Api> SignedIn(User user, WebApplication? app = null)
    {
        var api = Client(app);
        var response = await api.Login(user.Email);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return api;
    }

    protected Task<User> MakeUser(string email, string? name = null, bool isAdmin = false, string password = Factories.Password, string accountType = "staff")
        => Factories.MakeUser(Env, email, name, isAdmin, password, accountType);

    protected Task<Project> MakeProject(string key, IDictionary<User, string>? members = null, string? name = null)
        => Factories.MakeProject(Env, key, members, name);
}

public static class Factories
{
    public const string Password = "correct horse battery";

    public static async Task<User> MakeUser(TestEnv env, string email, string? name = null, bool isAdmin = false, string password = Password, string accountType = "staff")
    {
        await using var db = env.Db();
        var user = new User
        {
            Email = email,
            DisplayName = name ?? char.ToUpperInvariant(email[0]) + email.Split('@')[0][1..],
            PasswordHash = Security.HashPassword(password),
            IsAdmin = isAdmin,
            AccountType = accountType,
        };
        db.Users.Add(user);
        // No relationship is mapped, so EF doesn't order the inserts: save the user first.
        await db.SaveChangesAsync();
        db.NotificationPrefs.Add(new NotificationPref { UserId = user.Id });
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task<Project> MakeProject(TestEnv env, string key, IDictionary<User, string>? members = null, string? name = null)
    {
        await using var db = env.Db();
        await using var tx = await db.Database.BeginTransactionAsync();
        var project = await Projects.CreateProjectAsync(db, null, key, name ?? $"Project {key}");
        foreach (var (user, role) in members ?? new Dictionary<User, string>())
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = role });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return project;
    }

    public static async Task<Dictionary<string, Status>> Statuses(TestEnv env, Project project)
    {
        await using var db = env.Db();
        return await db.Statuses.Where(s => s.ProjectId == project.Id).ToDictionaryAsync(s => s.Name);
    }
}

/// <summary>A browser-like client for one person: cookie jar plus CSRF token.</summary>
public sealed class Api(HttpClient client)
{
    private readonly CookieContainer _cookies = new();
    private static readonly Uri Base = new("https://testserver");
    public HttpClient Http { get; } = client;
    public string? Csrf { get; set; }
    public JsonNode? User { get; private set; }

    public async Task<HttpResponseMessage> Login(string email, string password = Factories.Password)
    {
        var response = await Post("/auth/login", new { email, password });
        if (response.StatusCode == HttpStatusCode.OK)
        {
            var body = await response.Json();
            Csrf = body["csrf_token"]!.GetValue<string>();
            User = body["user"];
        }
        return response;
    }

    public async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? json = null, HttpContent? content = null, IDictionary<string, string>? headers = null)
    {
        var url = new Uri(Base, "/api/v1" + path);
        using var request = new HttpRequestMessage(method, url);
        if (content is not null) request.Content = content;
        else if (json is not null) request.Content = JsonContent.Create(json, options: Json.Options);
        if (Csrf is not null) request.Headers.TryAddWithoutValidation("X-CSRF-Token", Csrf);
        var cookieHeader = _cookies.GetCookieHeader(url);
        if (cookieHeader.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        foreach (var (k, v) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Remove(k);
            request.Headers.TryAddWithoutValidation(k, v);
        }
        var response = await Http.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            foreach (var c in setCookies) _cookies.SetCookies(url, c);
        return response;
    }

    public Task<HttpResponseMessage> Get(string path, IDictionary<string, string>? headers = null) => Send(HttpMethod.Get, path, headers: headers);
    public Task<HttpResponseMessage> Post(string path, object? json = null, IDictionary<string, string>? headers = null) => Send(HttpMethod.Post, path, json ?? new { }, headers: headers);
    public Task<HttpResponseMessage> Patch(string path, object json) => Send(HttpMethod.Patch, path, json);
    public Task<HttpResponseMessage> Put(string path, object json) => Send(HttpMethod.Put, path, json);
    public Task<HttpResponseMessage> Delete(string path) => Send(HttpMethod.Delete, path);
    public CookieCollection Cookies => _cookies.GetAllCookies();
}

public static class ResponseExtensions
{
    public static async Task<JsonNode> Json(this HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? throw new InvalidOperationException("empty body");

    public static async Task<string> ErrorCode(this HttpResponseMessage response) =>
        (await response.Json())["error"]!["code"]!.GetValue<string>();

    public static async Task<HttpResponseMessage> Expect(this Task<HttpResponseMessage> pending, HttpStatusCode status)
    {
        var response = await pending;
        if (response.StatusCode != status)
            Assert.Fail($"expected {(int)status}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    public static async Task<JsonNode> Ok(this Task<HttpResponseMessage> pending, HttpStatusCode status = HttpStatusCode.OK) =>
        await (await pending.Expect(status)).Json();
}
