using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// Lists that come in pages and what they are given back: the people directory's pages and
/// total, cursors that the lists did not produce, and the order of row locks that keeps a
/// status change, a board move and a sprint action from waiting on each other.
/// </summary>
public class ListContractTests(TestEnv env) : ApiTest(env)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqlLog _sql = new();
    private Microsoft.AspNetCore.Builder.WebApplication? _api;

    private Microsoft.AspNetCore.Builder.WebApplication RecordedApp => _api ??= _sql.App(Env);

    public override async ValueTask DisposeAsync()
    {
        if (_api is not null) await _api.DisposeAsync();
        await base.DisposeAsync();
    }

    private async Task<Api> As(User user) => await Env.SignInDirect(Client(RecordedApp), user);

    private static string Total(HttpResponseMessage response) => response.Headers.GetValues("X-Total-Count").Single();

    private static List<string> Names(JsonNode people) => people.AsArray().Select(u => u!["display_name"]!.GetValue<string>()).ToList();

    private static async Task<string> FirstField(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Json())["error"]!["details"]!["fields"]![0]!["field"]!.GetValue<string>();
    }

    /// <summary>People after the first page can be reached, and the total says how many there are.</summary>
    [Fact]
    public async Task DirectoryPagesThroughEveryone()
    {
        var me = await MakeUser("zed@example.com", "Zed Last");
        // One hash for everyone: sixty real ones would only slow the test.
        await using (var db = Env.Db())
        {
            for (var n = 0; n < 60; n++)
                db.Users.Add(new User { Email = $"person{n:00}@example.com", DisplayName = $"Person {n:00}", PasswordHash = me.PasswordHash });
            db.Users.Add(new User { Email = "gone@example.com", DisplayName = "Aaa Gone", PasswordHash = me.PasswordHash, IsActive = false });
            await db.SaveChangesAsync(Ct);
        }
        // A portal-only account is not staff: it is on no page and is not counted.
        var portalOnly = await MakeUser("asha@example.com", "Aaa Portal", accountType: "requester");
        var api = await As(me);

        var first = await api.Get("/users");
        Assert.Equal("61", Total(first)); // active staff only
        var firstPage = (await first.Json()).AsArray();
        Assert.Equal(50, firstPage.Count);
        Assert.Equal("Person 00", firstPage[0]!["display_name"]!.GetValue<string>());
        Assert.Equal(["display_name", "email", "id"], firstPage[0]!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal));

        var rest = await api.Get("/users?offset=50");
        Assert.Equal("61", Total(rest));
        var restPage = (await rest.Json()).AsArray();
        Assert.Equal(11, restPage.Count);
        Assert.Equal("Zed Last", Names(restPage)[^1]);
        Assert.Empty(firstPage.Select(u => u!["id"]!.GetValue<string>()).Intersect(restPage.Select(u => u!["id"]!.GetValue<string>())));

        var everyone = (await api.Get("/users?limit=200").Ok()).AsArray();
        Assert.Equal(61, everyone.Count);
        Assert.DoesNotContain("asha@example.com", everyone.Select(u => u!["email"]!.GetValue<string>()));
        var byName = await api.Get("/users?q=aaa");
        Assert.Empty((await byName.Json()).AsArray());
        Assert.Equal("0", Total(byName));
        Assert.Equal(HttpStatusCode.Forbidden, (await (await As(portalOnly)).Get("/users")).StatusCode);
        Assert.Empty((await api.Get("/users?offset=61").Ok()).AsArray());

        var found = await api.Get("/users?q=person%201&limit=3");
        Assert.Equal("10", Total(found));
        Assert.Equal(["Person 10", "Person 11", "Person 12"], Names(await found.Json()));
        Assert.Equal("61", Total(await api.Get("/users?q=%20%20")));
        // A search and a page together: the total is of the search.
        var later = await api.Get("/users?q=person%201&limit=3&offset=9");
        Assert.Equal("10", Total(later));
        Assert.Equal(["Person 19"], Names(await later.Json()));

        // An offset the database cannot hold is refused like any other bad one.
        foreach (var bad in new[] { "limit=0", "limit=201", "limit=x", "offset=-1", "offset=1000001", "offset=9223372036854775808", "offset=x" })
            Assert.Equal(bad.Split('=')[0], await FirstField(await api.Get($"/users?{bad}")));
        Assert.Empty((await api.Get("/users?offset=1000000").Ok()).AsArray());
        Assert.Equal("61", Total(await api.Get("/users?offset=1000000")));
    }

    /// <summary>The page is cut by the database, and people with one name keep one order.</summary>
    [Fact]
    public async Task TheDirectoryReadsOnlyItsPage()
    {
        var me = await MakeUser("zed@example.com", "Zed Last");
        List<Guid> twins;
        await using (var db = Env.Db())
        {
            for (var n = 0; n < 4; n++)
                db.Users.Add(new User { Email = $"twin{n}@example.com", DisplayName = n % 2 == 0 ? "Same Name" : "same name", PasswordHash = me.PasswordHash });
            await db.SaveChangesAsync(Ct);
            twins = await db.Users.Where(u => u.Email.StartsWith("twin")).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(Ct);
        }
        var api = await As(me);
        var (page, commands) = await _sql.Record(() => api.Get("/users?limit=2&offset=1").Ok());
        // Without regard to case the four have one name: the id decides, on every page.
        Assert.Equal(twins.Skip(1).Take(2).Select(id => id.ToString()), page.AsArray().Select(u => u!["id"]!.GetValue<string>()));
        var reading = Assert.Single(commands, c => c.Sql.Contains("LIMIT", StringComparison.Ordinal) && c.Sql.Contains("OFFSET", StringComparison.Ordinal));
        Assert.Contains("ORDER BY", reading.Sql, StringComparison.Ordinal);
        Assert.Superset(new HashSet<int> { 2, 1 }, reading.Parameters.Values.OfType<int>().ToHashSet());
    }

    private static string Cursor(params object?[] parts) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The cursor comes back from the browser, so its value is checked like any other input: a
    /// wrong type is a 422 on <c>cursor</c>, not an error from the database.
    /// </summary>
    [Fact]
    public async Task AMadeUpCursorIsRefusedNotAnError()
    {
        var member = await MakeUser("member@example.com", "Mina");
        await MakeProject("MKT", new Dictionary<User, string> { [member] = "member" });
        var api = await As(member);
        const string someId = "00000000-0000-0000-0000-000000000001";
        var madeUp = new Dictionary<string, string[]>
        {
            ["updated"] = [Cursor("updated", "2026-12-01T00:00:00+00:00", 5), Cursor("updated", 5, someId), Cursor("updated", "yesterday", someId)],
            ["created"] = [Cursor("created", null, someId), Cursor("created", true, someId)],
            ["priority"] = [Cursor("priority", new { a = 1 }, someId), Cursor("priority", 1L << 40, someId), Cursor("priority", "2", someId), Cursor("priority", 1.5, someId),
                Cursor("priority", int.MaxValue, someId), Cursor("priority", short.MinValue - 1, someId)],
            ["key"] = [Cursor("key", "1; --", someId), Cursor("key", true, someId), Cursor("key", 1L << 31, someId)],
            ["status"] = [Cursor("status", "0", someId), Cursor("status", -(1L << 31) - 1, someId)],
            ["due"] = [Cursor("due", 20261201, someId), Cursor("due", "2026-13-01", someId), Cursor("due", "soon", someId)],
            ["title"] = [Cursor("title", new[] { "x" }, someId), Cursor("title", "a\0b", someId), Cursor("title", new string('x', 1001), someId), Cursor("title", 7, someId)],
            ["rank"] = [Cursor("rank", 7, someId), "!!!", Cursor("rank"), Cursor("rank", "a", someId, "more"), Cursor("rank", "a", "not-an-id"), Cursor("updated", "a", someId)],
        };
        foreach (var (sort, cursors) in madeUp)
        {
            foreach (var value in cursors)
            {
                foreach (var path in new[] { "/search", "/projects/MKT/issues" })
                {
                    var response = await api.Get($"{path}?sort={sort}&cursor={Uri.EscapeDataString(value)}");
                    Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{path} {sort} {value}: {(int)response.StatusCode}");
                    Assert.Equal("cursor", await FirstField(response));
                }
            }
        }
        // Values at the edge of what the lists can produce are read, and find nothing.
        foreach (var (sort, value) in new (string, object)[] { ("key", int.MaxValue), ("priority", (int)short.MaxValue), ("priority", (int)short.MinValue), ("status", 0), ("title", new string('x', 1000)), ("due", "9999-12-31") })
        {
            var edge = await api.Get($"/projects/MKT/issues?sort={sort}&cursor={Cursor(sort, value, someId)}");
            Assert.True(edge.StatusCode == HttpStatusCode.OK, $"{sort} {value}: {(int)edge.StatusCode}");
        }

        // A real one still works for every order.
        await api.Post("/projects/MKT/issues", new { title = "First" }).Ok(HttpStatusCode.Created);
        await api.Post("/projects/MKT/issues", new { title = "Second" }).Ok(HttpStatusCode.Created);
        foreach (var path in new[] { "/search", "/projects/MKT/issues" })
        {
            foreach (var sort in new[] { "updated", "created", "key", "priority", "due", "title", "status", "rank" })
            {
                var first = await api.Get($"{path}?sort={sort}&limit=1").Ok();
                var again = await api.Get($"{path}?sort={sort}&limit=1&cursor={first["next_cursor"]!.GetValue<string>()}");
                Assert.True(again.StatusCode == HttpStatusCode.OK, $"{path} {sort}: {(int)again.StatusCode}");
                Assert.NotEqual(first["items"]![0]!["key"]!.GetValue<string>(), (await again.Json())["items"]![0]!["key"]!.GetValue<string>());
            }
        }
    }

    /// <summary>The same order as a board move, so the two can never wait on each other.</summary>
    [Fact]
    public async Task AStatusChangeLocksTheProjectBeforeTheItem()
    {
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        var project = await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        var item = await api.Post("/projects/MKT/issues", new { title = "Weekly report", recurrence = new { unit = "week", interval = 1 } }).Ok(HttpStatusCode.Created);
        var key = item["key"]!.GetValue<string>();
        var done = (await Factories.Statuses(Env, project))["Done"].Id;

        var (finished, commands) = await _sql.Record(() => api.Patch($"/issues/{key}", new { status_id = done }));
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
        Assert.Equal(["projects", "issues"], SqlLog.Locked(commands).Take(2));

        var (edited, later) = await _sql.Record(() => api.Patch($"/issues/{key}", new { priority = 1 }));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(["issues"], SqlLog.Locked(later)); // other edits leave the project alone
        // Clearing nothing is not a status change either.
        var (same, quiet) = await _sql.Record(() => api.Patch($"/issues/{key}", new { title = "Weekly report, again" }));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(["issues"], SqlLog.Locked(quiet));
    }

    /// <summary>
    /// Holds the project's row lock as someone else's request would, lets <paramref name="request"/>
    /// run into it, then makes <paramref name="change"/> and lets go.
    /// </summary>
    private async Task<HttpResponseMessage> WhileItWaits(Func<Task<HttpResponseMessage>> request, string change)
    {
        await using var other = new NpgsqlConnection(Env.Settings.AppConnectionString);
        await other.OpenAsync(Ct);
        await using var hold = await other.BeginTransactionAsync(Ct);
        // Outside the transaction: inside one, pg_stat_activity is read once and kept.
        await using var watcher = new NpgsqlConnection(Env.Settings.AppConnectionString);
        await watcher.OpenAsync(Ct);

        async Task<object?> Run(string sql)
        {
            await using var command = new NpgsqlCommand(sql, other, hold);
            return await command.ExecuteScalarAsync(Ct);
        }

        async Task<long> Waiting()
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND wait_event_type = 'Lock' AND query LIKE '%FROM projects%FOR UPDATE%'", watcher);
            return (long)(await command.ExecuteScalarAsync(Ct))!;
        }

        await Run("SELECT 1 FROM projects WHERE key = 'MKT' FOR UPDATE");
        var pending = request();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            if (await Waiting() > 0) break;
            Assert.False(pending.IsCompleted, "the request did not wait for the project lock");
            Assert.True(DateTime.UtcNow < deadline, "the request never reached the project lock");
            await Task.Delay(20, Ct);
        }
        await Run(change);
        await hold.CommitAsync(Ct);
        return await pending;
    }

    /// <summary>Someone else finishes first while this request waits for the project lock.</summary>
    [Fact]
    public async Task SprintActionsUseTheStateAsItIsUnderTheLock()
    {
        var lead = await MakeUser("lead@example.com", "Lena");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin" });
        var api = await As(lead);
        await api.Patch("/projects/MKT", new { sprints_enabled = true }).Ok();
        var first = (await api.Post("/projects/MKT/sprints", new { name = "Sprint 1" }).Ok(HttpStatusCode.Created))["id"]!.GetValue<string>();
        var second = (await api.Post("/projects/MKT/sprints", new { name = "Sprint 2" }).Ok(HttpStatusCode.Created))["id"]!.GetValue<string>();
        await api.Post($"/projects/MKT/sprints/{first}/start").Ok();

        var completed = await WhileItWaits(() => api.Post($"/projects/MKT/sprints/{first}/complete", new { }),
            $"UPDATE sprints SET state = 'completed', completed_at = now() WHERE id = '{first}'");
        Assert.Equal(HttpStatusCode.Conflict, completed.StatusCode);
        var deleted = await WhileItWaits(() => api.Delete($"/projects/MKT/sprints/{second}"),
            $"UPDATE sprints SET state = 'active', started_at = now() WHERE id = '{second}'");
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        var gone = await WhileItWaits(() => api.Post($"/projects/MKT/sprints/{second}/complete", new { }),
            $"DELETE FROM sprints WHERE id = '{second}'");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal("not_found", await gone.ErrorCode());

        // Starting a sprint that was started meanwhile is refused the same way.
        var third = (await api.Post("/projects/MKT/sprints", new { name = "Sprint 3" }).Ok(HttpStatusCode.Created))["id"]!.GetValue<string>();
        var started = await WhileItWaits(() => api.Post($"/projects/MKT/sprints/{third}/start"),
            $"UPDATE sprints SET state = 'active', started_at = now() WHERE id = '{third}'");
        Assert.Equal(HttpStatusCode.Conflict, started.StatusCode);
        // The sprint is as the other request left it.
        await using var db = Env.Db();
        Assert.Equal("active", (await db.Sprints.SingleAsync(s => s.Id == Guid.Parse(third), Ct)).State);
        Assert.Equal("completed", (await db.Sprints.SingleAsync(s => s.Id == Guid.Parse(first), Ct)).State);
    }
}
