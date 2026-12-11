// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// Answers that differed from the Python API when the two were run side by side on the same
/// data: how bodies and their problems are read, how numbers and times are written, and a
/// few headers. Each expected value is what the Python API answered.
/// </summary>
public class ParityTests(TestEnv env) : ApiTest(env)
{
    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    private static StringContent Raw(string text, string? contentType = "application/json")
    {
        var content = new StringContent(text, Encoding.UTF8);
        content.Headers.ContentType = contentType is null ? null : MediaTypeHeaderValue.Parse(contentType);
        return content;
    }

    private static async Task<List<(string Field, string Problem)>> Problems(Task<HttpResponseMessage> pending)
    {
        var body = await (await pending.Expect(HttpStatusCode.UnprocessableEntity)).Json();
        Assert.Equal("validation_failed", (string?)body["error"]!["code"]);
        return body["error"]!["details"]!["fields"]!.AsArray().Select(f => ((string)f!["field"]!, (string)f["problem"]!)).ToList();
    }

    private async Task<(Api Asha, Api Bikash, User Lead, User Member)> Team()
    {
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        var member = await MakeUser("member@example.com", "Bikash Member");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin", [member] = "member" });
        return (await As(lead), await As(member), lead, member);
    }

    // ---- bodies ------------------------------------------------------------------------

    public static readonly object?[][] JsonPositions =
    [
        ["{\"a\": 1", 7], ["{\"a\": 1,}", 8], ["hello", 0], ["[1,]", 3], ["[1 2]", 3], ["{\"a\" 1}", 5], ["{\"a\":}", 5],
        ["{a:1}", 1], ["\"abc", 0], ["\"a\\x\"", 2], ["\"a\\u12\"", 3], ["\"a\\u12G4\"", 3], ["{\"a\":1} x", 8], ["", 0],
        ["   ", 3], ["[", 1], ["{", 1], ["{\"a\":1,", 7], ["[1,", 3], ["-", 0], ["01", 1], ["1.", 1], ["1e", 1],
        ["{\"a\":tru}", 5], ["nul", 0], ["\"\t\"", 1], ["{\"a\":\"b\"", 8], ["[1", 2], ["{\"a\":1 \"b\":2}", 7],
        ["{\"é😀\":1,}", 8], ["[-Infinity, Infinity", 20], ["{\"a\":[1,2,{\"b\":]}}", 15], ["\"a\\", 0],
        ["\"\\ud800\\u12\"", 8], ["{\"k\":\"v\"}}", 9], ["-x", 0], ["{\"a\":-}", 5], ["[1,,2]", 3], ["{,}", 1],
        ["{\"a\":1,,}", 7], ["[,]", 1], ["{\"a\"}", 4], ["\"a\\u123\"", 3],
        ["{\"a\":NaN}", null], ["{\"a\": [1, 2.5e3, true, null, \"x\\n\\u00e9\"]} ", null], ["12", null], [" \"x\" ", null],
    ];

    [Theory]
    [MemberData(nameof(JsonPositions))]
    public void BrokenJsonIsLocatedWhereThePythonReaderStopped(string text, int? position) =>
        Assert.Equal(position, JsonPosition.Find(text));

    [Fact]
    public async Task ProblemsWithTheWholeBodyHaveNoFieldName()
    {
        var (_, bikash, _, _) = await Team();
        Task<HttpResponseMessage> Send(HttpContent content) => bikash.Send(HttpMethod.Post, "/markdown/preview", content: content);

        Assert.Equal([("", "Field required")], await Problems(Send(Raw(""))));
        Assert.Equal([("6", "JSON decode error")], await Problems(Send(Raw("{\"a\": "))));
        Assert.Equal([("8", "JSON decode error")], await Problems(Send(Raw("{\"a\": 1,}"))));
        Assert.Equal([("0", "JSON decode error")], await Problems(Send(Raw("hello"))));
        const string notAnObject = "Input should be a valid dictionary or object to extract fields from";
        foreach (var body in new[] { "null", "[]", "\"x\"", "12" })
            Assert.Equal([("", notAnObject)], await Problems(Send(Raw(body))));
        // A body that does not say it is JSON is not read as JSON.
        Assert.Equal([("", notAnObject)], await Problems(Send(Raw("{\"text\":\"x\"}", "text/plain"))));
        Assert.Equal([("", notAnObject)], await Problems(Send(Raw("a=1&b=2", "application/x-www-form-urlencoded"))));
        Assert.Equal("<p>x</p>\n", (string?)(await Send(Raw("{\"text\":\"x\"}", "application/problem+json")).Ok())["html"]);
        Assert.Equal("<p>x</p>\n", (string?)(await Send(Raw("{\"text\":\"x\"}", null)).Ok())["html"]);
        Assert.Equal([("text", "Field required")], await Problems(Send(Raw("{}"))));
    }

    [Fact]
    public async Task FieldsARequestDoesNotKnowAreNotCountedAsSent()
    {
        var (asha, _, _, _) = await Team();
        var admin = await As(await MakeUser("root@example.com", "Sita Admin", isAdmin: true));
        await asha.Patch("/projects/MKT/service-desk", new { enabled = true }).Ok();
        var type = await asha.Post("/projects/MKT/request-types", new { name = "Fault" }).Ok(HttpStatusCode.Created);
        await asha.Patch($"/projects/MKT/request-types/{type["id"]}", new { description = "Something is broken", zzz_unknown = 1 }).Ok();
        var audit = (JsonArray)await admin.Get("/admin/audit?limit=5").Ok();
        var entry = audit.First(e => (string?)e!["action"] == "request_type.updated")!;
        Assert.Equal(["description"], entry["details"]!["fields"]!.AsArray().Select(f => (string)f!).ToList());
    }

    [Fact]
    public async Task EveryProblemInABodyIsReportedAndOtherSpellingsAreRead()
    {
        var (asha, bikash, _, _) = await Team();
        var problems = await Problems(bikash.Post("/projects/MKT/issues", new
        {
            title = 12, priority = "high", due_date = "soon", assignee_id = "zzz", story_points = 1.5, label_ids = "x", estimate_hours = "many",
        }));
        Assert.Equal(
        [
            ("title", "Input should be a valid string"),
            ("priority", "Input should be a valid integer, unable to parse string as an integer"),
            ("assignee_id", "Input should be a valid UUID, invalid character: found `z` at 0"),
            ("due_date", "Input should be a valid date or datetime, input is too short"),
            ("story_points", "Input should be a valid integer, got a number with a fractional part"),
            ("label_ids", "Input should be a valid list"),
            ("estimate_hours", "Input should be a valid number, unable to parse string as a number"),
        ], problems);

        // Numbers and dates sent as text, as Pydantic read them.
        var made = await bikash.Post("/projects/MKT/issues", new
        {
            title = "Lax", priority = "2", story_points = "3", estimate_hours = "1.5", due_date = "2030-01-02T00:00:00",
        }).Ok(HttpStatusCode.Created);
        Assert.Equal(2, (int)made["priority"]!);
        Assert.Equal(3, (int)made["story_points"]!);
        Assert.Equal(1.5, (double)made["estimate_hours"]!);
        Assert.Equal("2030-01-02", (string?)made["due_date"]);
        var prefs = await asha.Put("/me/preferences", new { email_mode = "off", mentions_immediately = "yes" }).Ok();
        Assert.True((bool)prefs["mentions_immediately"]!);

        // A field that is not optional refuses null; a blank title is the service's own message.
        Assert.Equal([("description_md", "Input should be a valid string")],
            await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", description_md = (string?)null })));
        Assert.Equal([("label_ids", "Input should be a valid list")],
            await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", label_ids = (string?)null })));
        Assert.Equal([("custom_fields", "Input should be a valid dictionary")],
            await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", custom_fields = (string?)null })));
        Assert.Equal([("goal", "Input should be a valid string")],
            await Problems(asha.Post("/projects/MKT/sprints", new { name = "S", goal = (string?)null })));
        var blank = await (await bikash.Post("/projects/MKT/issues", new { title = "   " }).Expect(HttpStatusCode.UnprocessableEntity)).Json();
        Assert.Equal("Give it a short title.", (string?)blank["error"]!["message"]);
        Assert.Equal("Give it a short title.", (string?)blank["error"]!["details"]!["fields"]![0]!["problem"]);
    }

    [Fact]
    public async Task AFieldThatTakesOneOfAFewWordsNamesThem()
    {
        var (asha, bikash, _, _) = await Team();
        const string categories = "Input should be 'todo', 'in_progress' or 'done'";
        foreach (var category in new object?[] { "bogus", "TODO", "", 3, null, new[] { "todo" } })
            Assert.Equal([("category", categories)], await Problems(asha.Post("/projects/MKT/statuses", new { name = "Waiting", category })));
        const string types = "Input should be 'task', 'bug', 'story' or 'epic'";
        Assert.Equal([("type", types)], await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", type = "" })));
        Assert.Equal([("type", types)], await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", type = 7 })));
        Assert.Equal([("recurrence.unit", "Input should be 'day', 'week' or 'month'")],
            await Problems(bikash.Post("/projects/MKT/issues", new { title = "x", recurrence = new { unit = "year" } })));
        // In the query string too, and every bad parameter at once.
        Assert.Equal(
        [
            ("type.0", types),
            ("priority.0", "Input should be a valid integer, unable to parse string as an integer"),
            ("due_from", "Input should be a valid date or datetime, input is too short"),
            ("limit", "Input should be a valid integer, unable to parse string as an integer"),
        ], await Problems(bikash.Get("/projects/MKT/issues?limit=x&due_from=soon&priority=high&type=nope")));
    }

    [Fact]
    public async Task AnIdInThePathIsNamedAndCheckedLikeAnyOtherId()
    {
        var admin = await As(await MakeUser("root@example.com", "Sita Admin", isAdmin: true));
        Assert.Equal([("user_id", "Input should be a valid UUID, invalid character: found `z` at 0")],
            await Problems(admin.Patch("/admin/users/zzz", new { display_name = "x" })));
        Assert.Equal([("client_id", "Input should be a valid UUID, invalid length: found 3")],
            await Problems(admin.Patch("/admin/clients/123", new { name = "x" })));
        Assert.Equal([("notification_id", "Input should be a valid UUID, invalid length: found 3")],
            await Problems(admin.Post("/notifications/123/read")));
    }

    // ---- what is written -----------------------------------------------------------------

    [Theory]
    [InlineData(0d, "0.0")]
    [InlineData(12d, "12.0")]
    [InlineData(-3d, "-3.0")]
    [InlineData(3.5, "3.5")]
    [InlineData(0.1, "0.1")]
    [InlineData(1234567.125, "1234567.125")]
    [InlineData(1e16, "1e+16")]
    [InlineData(1.5e-5, "1.5e-05")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(123456789012345680d, "1.2345678901234568e+17")]
    public void NumbersWithAFractionKeepTheirPoint(double value, string written)
    {
        Assert.Equal(written, Json.PythonFloat(value));
        Assert.Equal($"{{\"hours\":{written},\"count\":3}}", Json.Serialize(new { hours = value, count = 3 }));
    }

    [Fact]
    public void DecimalsAreWrittenTheSameWay()
    {
        Assert.Equal("[4.0,2.25,0.0]", Json.Serialize(new[] { 4m, 2.25m, 0m }));
        Assert.Equal("{\"hours\":null}", Json.Serialize(new { hours = (decimal?)null }));
    }

    [Fact]
    public void TimestampsOnAWholeSecondHaveNoFraction()
    {
        var whole = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        Assert.Equal("\"2026-03-04T05:06:07Z\"", Json.Serialize(whole));
        Assert.Equal("\"2026-03-04T05:06:07.250000Z\"", Json.Serialize(whole.AddMilliseconds(250)));
        Assert.Equal("\"2026-03-04T05:06:07+00:00\"", System.Text.Json.JsonSerializer.Serialize(whole, Json.OffsetOptions));
        Assert.Equal("\"2026-03-04T05:06:07.250000+00:00\"", System.Text.Json.JsonSerializer.Serialize(whole.AddMilliseconds(250), Json.OffsetOptions));
    }

    [Fact]
    public async Task HoursAreWrittenWithAPointAndEmptyTotalsAreAWholeZero()
    {
        var (asha, bikash, _, _) = await Team();
        var phase = await asha.Post("/projects/MKT/phases", new { name = "Plan" }).Ok(HttpStatusCode.Created);
        await asha.Post("/projects/MKT/phases", new { name = "Empty" }).Ok(HttpStatusCode.Created);
        var list = await asha.Post("/projects/MKT/task-lists", new { name = "Research", phase_id = (string?)phase["id"] }).Ok(HttpStatusCode.Created);
        var issue = await (await bikash.Post("/projects/MKT/issues", new { title = "Estimated", estimate_hours = 4, task_list_id = (string?)list["id"] })
            .Expect(HttpStatusCode.Created)).Content.ReadAsStringAsync();
        Assert.Contains("\"estimate_hours\":4.0,", issue);
        Assert.Contains("\"logged_hours\":0.0,", issue);

        var outline = await (await bikash.Get("/projects/MKT/outline").Expect(HttpStatusCode.OK)).Content.ReadAsStringAsync();
        // The phase with a task adds floats up; the one without adds nothing up.
        Assert.Contains("\"estimate_hours\":4.0,\"logged_hours\":0.0,", outline);
        Assert.Contains("\"estimate_hours\":0,\"logged_hours\":0,", outline);
    }

    [Fact]
    public async Task AnEditedTimeSpanThatRoundsToNothingIsRefused()
    {
        // The Python release fails with a 500 here (the database refuses zero hours); this one says what is wrong.
        var (_, bikash, _, _) = await Team();
        var issue = await bikash.Post("/projects/MKT/issues", new { title = "Timed" }).Ok(HttpStatusCode.Created);
        var log = await bikash.Post($"/issues/{issue["key"]}/time-logs", new { hours = 0.5 }).Ok(HttpStatusCode.Created);
        Assert.Equal([("end_time", "The end time must be after the start time.")],
            await Problems(bikash.Patch($"/projects/MKT/time-logs/{log["id"]}", new { start_time = "09:00", end_time = "09:00:01" })));
        var kept = await bikash.Patch($"/projects/MKT/time-logs/{log["id"]}", new { start_time = "09:00", end_time = "09:30" }).Ok();
        Assert.Equal(0.5, (double)kept["hours"]!);
    }

    [Fact]
    public async Task TakingATaskOutOfADeletedListCountsAsAChangeToTheTask()
    {
        var (asha, bikash, _, _) = await Team();
        var list = await asha.Post("/projects/MKT/task-lists", new { name = "Going away" }).Ok(HttpStatusCode.Created);
        var issue = await bikash.Post("/projects/MKT/issues", new { title = "Listed", task_list_id = (string?)list["id"] }).Ok(HttpStatusCode.Created);
        var before = (DateTime)(await bikash.Get($"/issues/{issue["key"]}").Ok())["updated_at"]!;
        await asha.Delete($"/projects/MKT/task-lists/{list["id"]}").Expect(HttpStatusCode.NoContent);
        var after = await bikash.Get($"/issues/{issue["key"]}").Ok();
        Assert.Null(after["task_list"]);
        Assert.True((DateTime)after["updated_at"]! > before);
    }

    [Fact]
    public async Task TheFirstAndLastDayAreStoredAsDates()
    {
        var (_, bikash, _, _) = await Team();
        var first = await bikash.Post("/projects/MKT/issues", new { title = "Year one", due_date = "0001-01-01" }).Ok(HttpStatusCode.Created);
        var last = await bikash.Post("/projects/MKT/issues", new { title = "Year 9999", due_date = "9999-12-31" }).Ok(HttpStatusCode.Created);
        Assert.Equal("0001-01-01", (string?)first["due_date"]);
        Assert.Equal("9999-12-31", (string?)last["due_date"]);
        await using var db = Env.Db();
        var stored = await db.Database.SqlQueryRaw<string>(
            "SELECT due_date::text AS \"Value\" FROM issues WHERE title IN ('Year one', 'Year 9999') ORDER BY due_date").ToListAsync();
        Assert.Equal(["0001-01-01", "9999-12-31"], stored);
    }

    [Fact]
    public async Task TheBoardAndAnIssueEditWriteTimestampsWithAnOffset()
    {
        var (_, bikash, _, _) = await Team();
        var issue = await bikash.Post("/projects/MKT/issues", new { title = "Card" }).Ok(HttpStatusCode.Created);
        Assert.EndsWith("Z", (string?)issue["created_at"]);
        var board = await bikash.Get("/projects/MKT/board").Ok();
        Assert.EndsWith("+00:00", (string?)board["issues"]![0]!["created_at"]);
        var edited = await bikash.Patch($"/issues/{issue["key"]}", new { title = "Card, renamed" }).Ok();
        Assert.EndsWith("+00:00", (string?)edited["updated_at"]);
        var conflict = await (await bikash.Patch($"/issues/{issue["key"]}", new { title = "Mine", title_base = "Card" })
            .Expect(HttpStatusCode.Conflict)).Json();
        Assert.EndsWith("+00:00", (string?)conflict["error"]!["details"]!["issue"]!["updated_at"]);
        Assert.EndsWith("Z", (string?)(await bikash.Get($"/issues/{issue["key"]}").Ok())["updated_at"]);
    }

    [Fact]
    public async Task AReminderTimeIsAnsweredInTheServerZoneWhenItIsSet()
    {
        var (_, bikash, _, _) = await Team();
        var day = DateOnly.FromDateTime(DateTime.Today).AddDays(5).ToString("yyyy-MM-dd");
        var made = await bikash.Post("/projects/MKT/events", new { kind = "reminder", title = "Send the report", on_date = day, at_time = "10:30" })
            .Ok(HttpStatusCode.Created);
        Assert.Equal($"{day}T10:30:00+05:45", (string?)made["remind_at"]);
        var moved = await bikash.Patch($"/projects/MKT/events/{made["id"]}", new { at_time = "11:00" }).Ok();
        Assert.Equal($"{day}T11:00:00+05:45", (string?)moved["remind_at"]);
        // A change that leaves the timing alone, and every read, give the same moment in UTC.
        var renamed = await bikash.Patch($"/projects/MKT/events/{made["id"]}", new { title = "Send it" }).Ok();
        Assert.Equal($"{day}T05:15:00Z", (string?)renamed["remind_at"]);
        var listed = (JsonArray)await bikash.Get($"/calendar/events?from={day}&to={day}").Ok();
        Assert.Equal($"{day}T05:15:00Z", (string?)listed[0]!["remind_at"]);
    }

    [Fact]
    public async Task MarkdownIsWrittenAsThePythonRendererWroteIt()
    {
        var (_, bikash, _, _) = await Team();
        async Task<string?> Html(string text) => (string?)(await bikash.Post("/markdown/preview", new { text }).Ok())["html"];

        Assert.Equal("<p>plain</p>\n", await Html("plain"));
        Assert.Equal("", await Html("   "));
        Assert.Equal("<p><s>gone</s> <strong>kept</strong></p>\n", await Html("~~gone~~ **kept**"));
        Assert.Equal("<ul>\n<li>a</li>\n<li>b</li>\n</ul>\n", await Html("- a\n- b"));
        Assert.Equal("<ul>\n<li>\n<p>a</p>\n</li>\n<li>\n<p>b</p>\n</li>\n</ul>\n", await Html("- a\n\n- b"));
        Assert.Equal("<ul>\n<li>\n<h1>title</h1>\n</li>\n</ul>\n", await Html("- # title"));
        Assert.Equal("<pre><code>code\n</code></pre>\n", await Html("```\ncode\n```"));
        var issue = await bikash.Post("/projects/MKT/issues", new { title = "Described", description_md = "One.\n\nTwo." }).Ok(HttpStatusCode.Created);
        Assert.Equal("<p>One.</p>\n<p>Two.</p>\n", (string?)issue["description_html"]);
    }

    // ---- headers -------------------------------------------------------------------------

    [Fact]
    public async Task PartOfAFileCanBeAskedFor()
    {
        var (asha, _, _, _) = await Team();
        var content = Encoding.UTF8.GetBytes("plain text\nsecond line\n");
        var file = await AttachmentsTests.Upload(asha, content, "notes.txt").Ok(HttpStatusCode.Created);
        var path = $"/attachments/{file["id"]}/content";

        var whole = await asha.Get(path).Expect(HttpStatusCode.OK);
        Assert.Equal("bytes", whole.Headers.AcceptRanges.Single());
        var tag = whole.Headers.ETag!;
        Assert.False(tag.IsWeak);
        Assert.Matches("^\"[0-9a-f]{32}\"$", tag.Tag);
        Assert.NotNull(whole.Content.Headers.LastModified);
        Assert.Equal(content, await whole.Content.ReadAsByteArrayAsync());

        var part = await asha.Get(path, new Dictionary<string, string> { ["Range"] = "bytes=6-9" }).Expect(HttpStatusCode.PartialContent);
        Assert.Equal("text", await part.Content.ReadAsStringAsync());
        Assert.Equal($"bytes 6-9/{content.Length}", part.Content.Headers.ContentRange!.ToString());
        Assert.Equal("attachment; filename*=UTF-8''notes.txt", part.Content.Headers.ContentDisposition!.ToString());
        var tail = await asha.Get(path, new Dictionary<string, string> { ["Range"] = "bytes=-5" }).Expect(HttpStatusCode.PartialContent);
        Assert.Equal("line\n", await tail.Content.ReadAsStringAsync());
        var past = await asha.Get(path, new Dictionary<string, string> { ["Range"] = "bytes=500-" }).Expect(HttpStatusCode.RequestedRangeNotSatisfiable);
        Assert.Equal($"bytes */{content.Length}", past.Content.Headers.ContentRange!.ToString());
        Assert.Null(past.Content.Headers.ContentDisposition);
        Assert.Null(past.Headers.ETag);
        Assert.Equal("no-store", past.Headers.CacheControl!.ToString());

        // The file is always sent when asked for whole: no "not modified" answers.
        var again = await asha.Get(path, new Dictionary<string, string> { ["If-None-Match"] = tag.Tag }).Expect(HttpStatusCode.OK);
        Assert.Equal(content, await again.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task AWrongMethodNamesTheOneTheRouteTakes()
    {
        var (asha, _, _, _) = await Team();
        var refused = await asha.Send(HttpMethod.Put, "/markdown/preview", new { text = "x" }).Expect(HttpStatusCode.MethodNotAllowed);
        Assert.Equal("POST", string.Join(", ", refused.Content.Headers.Allow));
        Assert.Equal("method_not_allowed", await refused.ErrorCode());
        // Where a path takes several methods, the first route declared for it is named.
        var projects = await asha.Send(HttpMethod.Delete, "/projects").Expect(HttpStatusCode.MethodNotAllowed);
        Assert.Equal("GET", string.Join(", ", projects.Content.Headers.Allow));
    }

    [Fact]
    public async Task AccountsAreListedWithTheirFieldsInThePythonOrder()
    {
        var admin = await MakeUser("root@example.com", "Sita Admin", isAdmin: true);
        var listed = await (await As(admin)).Get("/admin/users").Ok();
        var names = listed["users"]![0]!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal(
        [
            "id", "email", "display_name", "is_admin", "is_active", "account_type", "client", "ai_access",
            "last_login_at", "created_at", "deactivated_at", "projects", "sign_in_locked",
        ], names);
    }
}
