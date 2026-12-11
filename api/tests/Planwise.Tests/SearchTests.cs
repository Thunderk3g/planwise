// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Search, My Work, calendar and saved filters (test_search.py; architecture.md 7, G9).</summary>
public class SearchTests(TestEnv env) : ApiTest(env)
{
    private User _member = null!;
    private Api _api = null!;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _member = await MakeUser("member@example.com", "Mina");
        var other = await MakeUser("other@example.com");
        await MakeProject("MKT", new Dictionary<User, string> { [_member] = "member" });
        await MakeProject("OPS", new Dictionary<User, string> { [other] = "member" });
        _api = await Env.SignInDirect(Client(), _member);
    }

    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    private static string Qs(params (string Key, object Value)[] parameters) =>
        "?" + string.Join("&", parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)!)}"));

    private async Task<JsonNode> New(string title, object? fields = null)
    {
        var body = fields is null ? new JsonObject() : (JsonObject)Core.Json.ToNode(fields)!;
        body["title"] = title;
        return await _api.Post("/projects/MKT/issues", body).Ok(HttpStatusCode.Created);
    }

    private async Task<List<string>> Titles(string q, params (string Key, object Value)[] parameters)
    {
        var body = await _api.Get("/search" + Qs([("q", q), .. parameters])).Ok();
        return body["items"]!.AsArray().Select(i => (string)i!["title"]!).ToList();
    }

    [Fact]
    public async Task SearchAnswersTheSameForFewAndForManyMatches()
    {
        // Few text matches are looked up by id, many by one statement over what the person may
        // see. Both give the same items in the same order, and neither shows a hidden project.
        await using var db = Env.Db();
        var other = await As(db.Users.Single(u => u.Email == "other@example.com"));
        await other.Post("/projects/OPS/issues", new { title = "Budget for the server room" }).Expect(HttpStatusCode.Created);
        await New("Budget review", new { priority = 1 });
        await New("Plan the budget", new { description_md = "Budget, budget and more budget" });
        await New("Team lunch", new { description_md = "Nothing about money" });
        await New("Yearly budgets");
        await New("Old budget"); // deleted: in neither answer
        var now = DateTime.UtcNow;
        await db.Issues.Where(i => i.Title == "Old budget").ExecuteUpdateAsync(i => i.SetProperty(x => x.DeletedAt, now));

        async Task<List<string>> TitlesFor(Api api, string q, params (string Key, object Value)[] parameters)
        {
            var body = await api.Get("/search" + Qs([("q", q), .. parameters])).Ok();
            Assert.Null(body["next_cursor"]);
            return body["items"]!.AsArray().Select(i => (string)i!["title"]!).ToList();
        }

        async Task<List<(List<string> Mine, List<string> Theirs)>> Answers()
        {
            var answers = new List<(List<string>, List<string>)>();
            foreach (var (q, parameters) in new (string, (string, object)[])[]
                     {
                         ("budget", []), ("budget", [("priority", 1)]), ("bud", []), ("lunch", []), ("no such thing", []),
                     })
                answers.Add((await TitlesFor(_api, q, parameters), await TitlesFor(other, q)));
            return answers;
        }

        var byId = await Answers();
        Assert.Equal(["Budget review", "Plan the budget", "Yearly budgets"], byId[0].Mine.Order());
        Assert.Equal(["Budget for the server room"], byId[0].Theirs);
        Assert.Equal(["Budget review"], byId[1].Mine);
        Assert.Equal(["Team lunch"], byId[3].Mine);
        Assert.Empty(byId[4].Mine);
        Assert.Empty(byId[4].Theirs);
        Assert.Equal(300, Services.Search.FewMatches);
        Services.Search.FewMatches = 1; // four items match "budget": the other way
        try
        {
            var inOne = await Answers();
            Assert.Equal(byId.Count, inOne.Count);
            for (var i = 0; i < byId.Count; i++)
            {
                Assert.Equal(byId[i].Mine, inOne[i].Mine);
                Assert.Equal(byId[i].Theirs, inOne[i].Theirs);
            }
        }
        finally
        {
            Services.Search.FewMatches = 300;
        }
    }

    [Fact]
    public async Task MyWorkUsesTheLocalDay()
    {
        // At 01:45 in Kathmandu the date in UTC is still yesterday; work due yesterday is late.
        var today = Env.Settings.Today(new DateTime(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateOnly(2026, 12, 12), today);
        await New("Due on the 11th", new { assignee_id = _member.Id, due_date = "2026-12-11" });
        await New("Due on the 12th", new { assignee_id = _member.Id, due_date = "2026-12-12" });
        await New("Due on the 19th", new { assignee_id = _member.Id, due_date = "2026-12-19" });
        await New("Due on the 20th", new { assignee_id = _member.Id, due_date = "2026-12-20" });
        var actor = new Authz.Actor(_member.Id, Guid.NewGuid(), _member.Email, _member.DisplayName, false, "staff", DateTime.UtcNow, DateTime.UtcNow);
        await using var db = Env.Db();
        var work = await Services.Search.MyWorkAsync(db, actor, today);
        static List<string> TitlesIn(object? items) =>
            ((IEnumerable<Dictionary<string, object?>>)items!).Select(i => (string)i["title"]!).ToList();
        Assert.Equal(["Due on the 11th"], TitlesIn(work["overdue"]));
        Assert.Equal(["Due on the 12th", "Due on the 19th"], TitlesIn(work["due_soon"]));
        Assert.Equal(["Due on the 20th"], TitlesIn(work["assigned"]));

        // The page itself, at whatever time the test runs: yesterday here is late, today is not.
        var here = Env.Settings.Today();
        await New("Due yesterday here", new { assignee_id = _member.Id, due_date = here.AddDays(-1).ToString("yyyy-MM-dd") });
        await New("Due today here", new { assignee_id = _member.Id, due_date = here.ToString("yyyy-MM-dd") });
        await New("Due in a week here", new { assignee_id = _member.Id, due_date = here.AddDays(7).ToString("yyyy-MM-dd") });
        await New("Due in eight days here", new { assignee_id = _member.Id, due_date = here.AddDays(8).ToString("yyyy-MM-dd") });
        var page = await _api.Get("/my-work").Ok();
        List<string> Named(string group) =>
            page[group]!.AsArray().Select(i => (string)i!["title"]!).Where(t => t.EndsWith(" here", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Due yesterday here"], Named("overdue"));
        Assert.Equal(["Due today here", "Due in a week here"], Named("due_soon"));
        Assert.Equal(["Due in eight days here"], Named("assigned"));
    }

    [Fact]
    public async Task TeamSampleQueries()
    {
        await New("Print flyers for the launch event");
        await New("कार्यक्रमको तयारी गर्नुहोस्", new { description_md = "सबै टोलीलाई जानकारी" });
        await New("Karyakram ko budget", new { description_md = "Hall booking and khana" });
        await New("Fix login page", new { description_md = "The **Reset password** link is broken" });
        Assert.Equal(["Print flyers for the launch event"], await Titles("flyer"));
        Assert.Equal(["Print flyers for the launch event"], await Titles("events"));
        Assert.Equal(["कार्यक्रमको तयारी गर्नुहोस्"], await Titles("कार्यक्रम"));
        Assert.Equal(["कार्यक्रमको तयारी गर्नुहोस्"], await Titles("टोलीलाई"));
        Assert.Equal(["Karyakram ko budget"], await Titles("karyakram"));
        Assert.Equal(["Karyakram ko budget"], await Titles("karyakaram")); // a common spelling variant
        Assert.Equal(["Karyakram ko budget"], await Titles("khana"));
        Assert.Equal(["Fix login page"], await Titles("reset password"));
        Assert.Empty(await Titles("nothing like this"));
    }

    [Fact]
    public async Task ZeroWidthJoinersDoNotMatter()
    {
        await New("रक्‍षा बजेट");
        Assert.Equal(["रक्‍षा बजेट"], await Titles("रक्षा"));
    }

    [Fact]
    public async Task UnchangedTemplatePromptsAreNotSearchable()
    {
        var body = "**What happened?**\n_Describe what went wrong._\n\nPrinter jams on page two";
        await New("Printer problem", new { template_key = "bug", description_md = body });
        Assert.Empty(await Titles("Describe what went wrong"));
        Assert.Equal(["Printer problem"], await Titles("jams"));
    }

    [Fact]
    public async Task TypingAKeyJumpsToTheIssue()
    {
        var issue = await New("Anything");
        foreach (var query in new[] { ((string)issue["key"]!).ToLowerInvariant(), "MKT-१", " mkt-1 " })
            Assert.Equal("MKT-1", (string?)(await _api.Get("/search" + Qs(("q", query))).Ok())["jump"]);
        Assert.Null((await _api.Get("/search" + Qs(("q", "OPS-1"))).Ok())["jump"]);
    }

    [Fact]
    public async Task SearchOnlyCoversVisibleProjects()
    {
        var other = await As(await MakeUser("x@example.com"));
        await New("Secret plan");
        Assert.Empty((await other.Get("/search" + Qs(("q", "secret"))).Ok())["items"]!.AsArray());
        await _api.Get("/search" + Qs(("q", "x"), ("project", "OPS"))).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FiltersWithoutTextPageWithACursor()
    {
        for (var number = 0; number < 5; number++)
            await New($"Item {number}", new { priority = number % 2 == 1 ? 1 : 4 });
        var first = await _api.Get("/search" + Qs(("priority", 1), ("limit", 1), ("project", "MKT"))).Ok();
        Assert.Single(first["items"]!.AsArray());
        var cursor = (string?)first["next_cursor"];
        Assert.False(string.IsNullOrEmpty(cursor));
        var second = await _api.Get("/search" + Qs(("priority", 1), ("limit", 1), ("project", "MKT"), ("cursor", cursor!))).Ok();
        Assert.NotEqual((string?)first["items"]![0]!["key"], (string?)second["items"]![0]!["key"]);
    }

    [Fact]
    public async Task MyWorkSections()
    {
        var me = _member.Id;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await New("Late", new { assignee_id = me, due_date = today.AddDays(-2).ToString("yyyy-MM-dd") });
        await New("Soon", new { assignee_id = me, due_date = today.AddDays(3).ToString("yyyy-MM-dd") });
        await New("Someday", new { assignee_id = me });
        await New("Reported only");
        var work = await _api.Get("/my-work").Ok();
        List<string> Section(string name) => work[name]!.AsArray().Select(i => (string)i!["title"]!).ToList();
        Assert.Equal(["Late"], Section("overdue"));
        Assert.Equal(["Soon"], Section("due_soon"));
        Assert.Equal(["Someday"], Section("assigned"));
        Assert.Equal(["Reported only"], Section("reported"));
    }

    [Fact]
    public async Task CalendarRange()
    {
        await New("In range", new { due_date = "2026-12-10" });
        await New("Out of range", new { due_date = "2027-03-10" });
        var items = await _api.Get("/calendar" + Qs(("from", "2026-12-01"), ("to", "2026-12-31"))).Ok();
        Assert.Equal(["In range"], items.AsArray().Select(i => (string)i!["title"]!));
        await _api.Get("/calendar" + Qs(("from", "2026-01-01"), ("to", "2026-12-31"))).Expect(HttpStatusCode.UnprocessableEntity);
        await _api.Get("/calendar" + Qs(("from", "2026-01-01"))).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task SavedFiltersArePrivateAndChecked()
    {
        var created = await _api.Post("/saved-filters", new { name = "My urgent", query = new { priority = new[] { 1 }, project = "mkt" } }).Ok(HttpStatusCode.Created);
        Assert.Equal("MKT", (string?)created["project"]!["key"]);
        Assert.Equal(1, (int)created["query"]!["priority"]![0]!);
        await _api.Post("/saved-filters", new { name = "my URGENT", query = new { } }).Expect(HttpStatusCode.Conflict);
        // A project the person can't see is refused (architecture.md 4.1).
        await _api.Post("/saved-filters", new { name = "Spy", query = new { project = "OPS" } }).Expect(HttpStatusCode.NotFound);
        await _api.Post("/saved-filters", new { name = "Bad", query = new { priority = "high" } }).Expect(HttpStatusCode.UnprocessableEntity);
        var other = await As(await MakeUser("x@example.com"));
        Assert.Empty((await other.Get("/saved-filters").Ok()).AsArray());
        var filterId = (string)created["id"]!;
        await other.Patch($"/saved-filters/{filterId}", new { name = "mine now" }).Expect(HttpStatusCode.NotFound);
        var renamed = await _api.Patch($"/saved-filters/{filterId}", new { name = "Urgent" }).Ok();
        Assert.Equal("Urgent", (string?)renamed["name"]);
        Assert.Single((await _api.Get("/saved-filters").Ok()).AsArray());
        await _api.Delete($"/saved-filters/{filterId}").Expect(HttpStatusCode.NoContent);
        Assert.Empty((await _api.Get("/saved-filters").Ok()).AsArray());
        await _api.Delete($"/saved-filters/{filterId}").Expect(HttpStatusCode.NotFound);
    }
}
