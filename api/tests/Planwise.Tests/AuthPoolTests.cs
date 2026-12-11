using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StackExchange.Redis;
using StackExchange.Redis.Profiling;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// Sign-in under load: no database connection is held while a password is hashed, the
/// address rule slows an office down without locking it out, and a server with no free
/// connection says it is busy (tests/test_auth.py, tests/test_health_and_errors.py).
/// </summary>
public class AuthPoolTests(TestEnv env) : ApiTest(env)
{
    private static string Token(string link) => link.Split("#token=")[1];

    private ConnectionGauge Gauge(Microsoft.AspNetCore.Builder.WebApplication? app = null) =>
        (app ?? App).Services.GetRequiredService<ConnectionGauge>();

    /// <summary>Notes the pooled connections in use each time a request begins to hash or check a password.</summary>
    private IDisposable WatchHashing(List<int> held, ConnectionGauge gauge)
    {
        Security.BeforeHashing = () => held.Add(gauge.InUse);
        return new Undo(() => Security.BeforeHashing = null);
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private async Task<IDatabase> Valkey()
    {
        var (options, db) = RateLimiter.ParseUrl(TestEnv.ValkeyUrl);
        _valkey ??= await ConnectionMultiplexer.ConnectAsync(options);
        return _valkey.GetDatabase(db);
    }

    private ConnectionMultiplexer? _valkey;

    public override async ValueTask DisposeAsync()
    {
        Security.BeforeHashing = null;
        if (_valkey is not null) await _valkey.DisposeAsync();
        await base.DisposeAsync();
    }

    private static async Task<long> Ttl(IDatabase valkey, string key) => (long)await valkey.ExecuteAsync("TTL", (RedisKey)key);

    [Fact]
    public async Task NoDatabaseConnectionIsHeldWhileAPasswordIsChecked()
    {
        var user = await MakeUser("asha@example.com");
        var gauge = Gauge();
        var held = new List<int>();
        using (WatchHashing(held, gauge))
        {
            Assert.Equal(HttpStatusCode.OK, (await Client().Login(user.Email)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client().Login(user.Email, "wrong password!")).StatusCode);
        }
        Assert.Equal([0, 0], held);
        // The gauge does count: the sign-in used a connection before and after the check.
        Assert.True(gauge.Peak >= 1);
        Assert.Equal(0, gauge.InUse);
        await using var db = Env.Db();
        Assert.NotNull(await db.Users.Select(u => u.LastLoginAt).FirstAsync());
    }

    [Fact]
    public async Task NoDatabaseConnectionIsHeldWhileANewPasswordIsHashed()
    {
        // Changing a password, accepting an invite and finishing a reset hash a password too.
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        var invited = await (await SignedIn(admin)).Post("/admin/invites", new { email = "new@example.com" }).Ok(HttpStatusCode.Created);
        var held = new List<int>();
        using var watching = WatchHashing(held, Gauge());

        await api.Post("/auth/password", new { current_password = Factories.Password, new_password = "an entirely new passphrase" })
            .Expect(HttpStatusCode.NoContent);
        await Client().Post("/auth/invites/accept",
            new { token = Token((string)invited["link"]!), display_name = "New Person", password = "a long enough passphrase" })
            .Expect(HttpStatusCode.OK);
        string reset;
        await using (var db = Env.Db())
        {
            reset = Token(await Auth.CreateResetAsync(db, Env.Settings, await db.Users.FirstAsync(u => u.Id == user.Id), null));
            await db.SaveChangesAsync();
        }
        await Client().Post("/auth/password-reset/complete", new { token = reset, password = "yet another long passphrase" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal([0, 0, 0, 0], held);
        // Each token still works once only.
        var again = await Client().Post("/auth/password-reset/complete", new { token = reset, password = "yet another long passphrase" });
        Assert.Contains((int)again.StatusCode, new[] { 400, 410, 422 });
        var usedAgain = await Client().Post("/auth/invites/accept",
            new { token = Token((string)invited["link"]!), display_name = "New Person", password = "a long enough passphrase" });
        Assert.Equal(HttpStatusCode.Gone, usedAgain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().Login(user.Email, "yet another long passphrase")).StatusCode);
        Assert.Equal([0, 0, 0, 0, 0], held); // and the sign-in just now
    }

    [Fact]
    public async Task SignInGivesItsConnectionBackBeforeTheAnswerIsBuilt()
    {
        // In a wave of sign-ins the answers queue up behind the password-hash slots, so a
        // sign-in must not still hold a connection when its answer starts to go out.
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        var invited = await (await SignedIn(admin)).Post("/admin/invites", new { email = "new@example.com" }).Ok(HttpStatusCode.Created);
        string reset;
        await using (var db = Env.Db())
        {
            reset = Token(await Auth.CreateResetAsync(db, Env.Settings, await db.Users.FirstAsync(u => u.Id == user.Id), null));
            await db.SaveChangesAsync();
        }
        var held = new List<int>();
        var app = AppWith(services: Probes.HeldWhenAnswering(held));
        Assert.Equal(HttpStatusCode.OK, (await Client(app).Login(user.Email)).StatusCode);
        await Client(app).Post("/auth/invites/accept",
            new { token = Token((string)invited["link"]!), display_name = "New Person", password = "a long enough passphrase" })
            .Expect(HttpStatusCode.OK);
        await Client(app).Post("/auth/password-reset/complete", new { token = reset, password = "yet another long passphrase" })
            .Expect(HttpStatusCode.OK);
        Assert.Equal([0, 0, 0], held);
        // What they did was saved all the same.
        Assert.Equal(HttpStatusCode.OK, (await Client().Login(user.Email, "yet another long passphrase")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client().Login("new@example.com", "a long enough passphrase")).StatusCode);
    }

    [Fact]
    public async Task NoRequestKeepsAConnectionOnceItsWorkIsDone()
    {
        // Reading, writing, a refusal and a failure: by the time the answer starts to go out
        // the connection is back in the pool, and nothing is left held afterwards.
        var user = await MakeUser("asha@example.com");
        var project = await MakeProject("MKT", new Dictionary<User, string> { [user] = "member" });
        var held = new List<int>();
        var app = AppWith(services: Probes.HeldWhenAnswering(held));
        var api = await SignedIn(user, app);
        var gauge = Gauge(app);
        held.Clear();
        await api.Get("/auth/me").Expect(HttpStatusCode.OK);
        await api.Get("/projects").Expect(HttpStatusCode.OK);
        await api.Get($"/projects/{project.Key}/board").Expect(HttpStatusCode.OK);
        await api.Post($"/projects/{project.Key}/issues", new { title = "Write the brief" }).Expect(HttpStatusCode.Created);
        await api.Post($"/projects/{project.Key}/issues", new { title = "" }).Expect((HttpStatusCode)422);
        await api.Get("/projects/NOPE/board").Expect(HttpStatusCode.NotFound);
        await api.Get("/admin/users").Expect(HttpStatusCode.Forbidden);
        await api.Post("/auth/activity").Expect(HttpStatusCode.OK);
        await api.Post("/auth/logout").Expect(HttpStatusCode.NoContent);
        Assert.Equal(9, held.Count);
        Assert.All(held, count => Assert.Equal(0, count));
        Assert.True(gauge.Peak >= 1);
        Assert.Equal(0, gauge.InUse);
    }

    [Fact]
    public async Task ASlowedDownAddressStillSignsInThePeopleItKnows()
    {
        // architecture.md 4.3: an office behind one address is slowed down, never locked out.
        using var limiter = new RateLimiter(TestEnv.ValkeyUrl, NullLogger<RateLimiter>.Instance) { IpFailureLimit = 3 };
        var valkey = await Valkey();
        const string office = "203.0.113.9";

        async Task FailThreeTimes()
        {
            for (var number = 0; number < 3; number++) // three people mistype: no account gets locked
                await limiter.RecordLoginFailureAsync($"person{number}@example.com", office);
        }

        await limiter.RecordLoginSuccessAsync(" Asha@Example.com ", office); // she works here
        await FailThreeTimes();
        await limiter.CheckLoginAllowedAsync("asha@example.com", office); // and is not held up
        // An account this address has never used.
        var waiting = await Assert.ThrowsAsync<AppError>(() => limiter.CheckLoginAllowedAsync("stranger@example.com", office));
        Assert.Equal("rate_limited", waiting.Code);
        Assert.InRange(int.Parse(waiting.Headers!["Retry-After"]), 1, 60);
        await limiter.CheckLoginAllowedAsync("stranger@example.com", "203.0.113.10"); // another address
        Assert.InRange(await Ttl(valkey, $"login:known:{office}:asha@example.com"), 29 * 86400 + 1, 30 * 86400);
        Assert.InRange(await Ttl(valkey, $"login:ipstrikes:{office}"), 3500, 3600);
        Assert.False(await valkey.KeyExistsAsync($"login:ipfail:{office}")); // the count starts again
        await valkey.KeyDeleteAsync($"login:ipwait:{office}"); // the minute passes
        await limiter.CheckLoginAllowedAsync("stranger@example.com", office);
        // More failures within the hour: the next slow-down is longer.
        await FailThreeTimes();
        Assert.InRange(await Ttl(valkey, $"login:ipwait:{office}"), 61, 120);
        // And never longer than 15 minutes.
        for (var round = 0; round < 6; round++) await FailThreeTimes();
        Assert.InRange(await Ttl(valkey, $"login:ipwait:{office}"), 841, 900);
    }

    [Fact]
    public async Task ColleaguesSignInWhileSomeoneElseKeepsFailing()
    {
        // One address for the whole office. Failures by some never stop the people who have
        // signed in from here before; an account that never has waits a minute.
        App.Services.GetRequiredService<RateLimiter>().IpFailureLimit = 6;
        var asha = await MakeUser("asha@example.com");
        var binod = await MakeUser("binod@example.com");
        var newcomer = await MakeUser("newcomer@example.com");
        Api Office() => Client().From("203.0.113.9");

        Assert.Equal(HttpStatusCode.OK, (await Office().Login(asha.Email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Office().Login(binod.Email)).StatusCode);
        for (var number = 0; number < 6; number++) // a script trying one password on many accounts
            Assert.Equal(HttpStatusCode.Unauthorized, (await Office().Login($"guess{number}@example.com", "Winter2026!")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Office().Login(asha.Email)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Office().Login(binod.Email, "a typing mistake")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Office().Login(binod.Email)).StatusCode);
        var heldUp = await Office().Login(newcomer.Email);
        Assert.Equal((HttpStatusCode)429, heldUp.StatusCode);
        Assert.Equal("rate_limited", await heldUp.ErrorCode());
        Assert.InRange(int.Parse(heldUp.Headers.GetValues("Retry-After").Single()), 1, 60);
        var guess = await Office().Login("guess7@example.com", "Winter2026!");
        Assert.Equal((HttpStatusCode)429, guess.StatusCode); // the guessing is what is slowed down
        Assert.Equal(HttpStatusCode.OK, (await Client().From("198.51.100.4").Login(newcomer.Email)).StatusCode); // from somewhere else
    }

    [Fact]
    public async Task ThePeopleListAsksForLocksInOneRoundTrip()
    {
        // One question per person made this page slower with every account added.
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var user = await MakeUser("asha@example.com");
        for (var n = 0; n < 5; n++) await MakeUser($"person{n}@example.com", $"Person {n}");
        var limiter = App.Services.GetRequiredService<RateLimiter>();
        for (var i = 0; i < 5; i++) await limiter.RecordLoginFailureAsync(user.Email, "203.0.113.9");
        Assert.Empty(await limiter.LockedEmailsAsync([]));
        Assert.Equal([user.Email], await limiter.LockedEmailsAsync([$" {user.Email.ToUpperInvariant()} ", "nobody@example.com"]));

        var adminApi = await SignedIn(admin);
        var session = new ProfilingSession();
        limiter.Connection!.RegisterProfiler(() => session);
        var users = (await adminApi.Get("/admin/users").Ok())["users"]!.AsArray();
        var asked = session.FinishProfiling().Where(c => c.Command == "EXISTS").ToList();
        limiter.Connection!.RegisterProfiler(() => null!);
        Assert.Equal(7, users.Count);
        Assert.Equal([user.Email], users.Where(u => (bool)u!["sign_in_locked"]!).Select(u => (string)u!["email"]!).ToList());
        // Seven questions, and every one of them was on its way before the first answer came
        // back: asked one account at a time, each would wait for the answer before.
        Assert.Equal(7, asked.Count);
        var lastAsked = asked.Max(c => c.CommandCreated);
        var firstAnswered = asked.Min(c => c.CommandCreated + c.CreationToEnqueued + c.EnqueuedToSending + c.SentToResponse);
        Assert.True(lastAsked <= firstAnswered, $"asked about one account at a time: {lastAsked:O} > {firstAnswered:O}");
    }

    [Fact]
    public async Task TheCurrentPasswordCannotBeGuessedThroughTheChangeForm()
    {
        var user = await MakeUser("asha@example.com");
        var api = await SignedIn(user);
        var answers = new List<int>();
        for (var i = 0; i < 12; i++)
        {
            answers.Add((int)(await api.Post("/auth/password",
                new { current_password = "not the password 1", new_password = "a brand new passphrase" })).StatusCode);
        }
        Assert.Equal(Enumerable.Repeat(422, 10).Concat(Enumerable.Repeat(429, 2)).ToList(), answers);
        // Even the right one waits now, and says for how long.
        var right = await api.Post("/auth/password", new { current_password = Factories.Password, new_password = "a brand new passphrase" });
        Assert.Equal((HttpStatusCode)429, right.StatusCode);
        Assert.Equal("rate_limited", await right.ErrorCode());
        Assert.InRange(int.Parse(right.Headers.GetValues("Retry-After").Single()), 1, Auth.PasswordTriesWindow);
        // The tries are counted per person, under the key the Python release uses.
        var valkey = await Valkey();
        var bucket = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / Auth.PasswordTriesWindow;
        var counted = new[] { bucket - 1, bucket }.Select(b => (long?)valkey.StringGet($"rl:password:{user.Id}:{b}") ?? 0).Sum();
        Assert.Equal(13, counted);
        Assert.Equal(HttpStatusCode.OK, (await Client().Login(user.Email)).StatusCode);
    }

    [Fact]
    public void ThePoolIsSizedFromTheEnvironment()
    {
        // DB_POOL_SIZE plus DB_MAX_OVERFLOW is the most connections the API opens; a request
        // waits ten seconds for one.
        var defaults = TestEnv.MakeSettings();
        Assert.Equal(Settings.DefaultDbPoolSize + Settings.DefaultDbMaxOverflow, defaults.DbMaxConnections);
        var builder = new NpgsqlConnectionStringBuilder(defaults.AppConnectionString);
        Assert.Equal(defaults.DbMaxConnections, builder.MaxPoolSize);
        Assert.Equal(PlanwiseDb.PoolWaitSeconds, builder.Timeout);
        Assert.Equal(10, PlanwiseDb.PoolWaitSeconds);

        var sized = TestEnv.MakeSettings(new Dictionary<string, string?> { ["DB_POOL_SIZE"] = "6", ["DB_MAX_OVERFLOW"] = "3" });
        Assert.Equal(9, new NpgsqlConnectionStringBuilder(sized.AppConnectionString).MaxPoolSize);
        var noOverflow = TestEnv.MakeSettings(new Dictionary<string, string?> { ["DB_POOL_SIZE"] = "4", ["DB_MAX_OVERFLOW"] = "0" });
        Assert.Equal(4, new NpgsqlConnectionStringBuilder(noOverflow.AppConnectionString).MaxPoolSize);
        Assert.Throws<InvalidOperationException>(() => TestEnv.MakeSettings(new Dictionary<string, string?> { ["DB_POOL_SIZE"] = "0" }));
        Assert.Throws<InvalidOperationException>(() => TestEnv.MakeSettings(new Dictionary<string, string?> { ["DB_MAX_OVERFLOW"] = "-1" }));
    }

    [Fact]
    public async Task AServerWithNoFreeConnectionSaysItIsBusy()
    {
        // All connections busy for the whole wait is overload, not a fault: 503 and "try again"
        // for a signed-in page, and the same when the sign-in check itself cannot get one.
        var user = await MakeUser("asha@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [user] = "member" });
        // A pool of one connection that is waited for one second (the real wait is ten).
        var settings = TestEnv.MakeSettings(new Dictionary<string, string?> { ["DB_POOL_SIZE"] = "1", ["DB_MAX_OVERFLOW"] = "0" })
            with { DbPoolWaitSeconds = 1 };
        var log = new LogSink();
        var app = AppWith(settings, services => services.AddSingleton<ILoggerProvider>(log));
        var api = await SignedIn(user, app);
        await api.Get("/projects").Expect(HttpStatusCode.OK);

        HttpResponseMessage response, signIn;
        await using (var busy = new NpgsqlConnection(settings.AppConnectionString)) // the same pool
        {
            await busy.OpenAsync();
            log.Lines.Clear();
            response = await api.Get("/projects");
            signIn = await Client(app).Login(user.Email);
        }
        try
        {
            foreach (var answer in new[] { response, signIn })
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
                Assert.Equal(RequestIdMiddleware.BusyRetrySeconds.ToString(), answer.Headers.GetValues("Retry-After").Single());
                Assert.Equal("5", answer.Headers.GetValues("Retry-After").Single());
                var error = (await answer.Json())["error"]!;
                Assert.Equal("service_unavailable", (string?)error["code"]);
                Assert.Equal(answer.Headers.GetValues("X-Request-ID").Single(), (string?)error["request_id"]);
            }
            // One warning for each, without a stack trace, and nothing logged as an error.
            var lines = log.Lines.Where(l => l.Level >= LogLevel.Warning).ToList();
            Assert.Equal(2, lines.Count);
            Assert.All(lines, line =>
            {
                Assert.Equal(LogLevel.Warning, line.Level);
                Assert.StartsWith("no free database connection", line.Text);
                Assert.Null(line.Error);
            });
            // The connection is free again: so is the page.
            await api.Get("/projects").Expect(HttpStatusCode.OK);
            Assert.Equal(HttpStatusCode.OK, (await Client(app).Login(user.Email)).StatusCode);
        }
        finally
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(settings.AppConnectionString));
        }
    }
}
