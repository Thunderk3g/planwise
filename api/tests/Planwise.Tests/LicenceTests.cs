using System.Net;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The licence fixed in Services/Licence.cs: read-only outside its dates, and at most 40 staff.</summary>
public class LicenceTests(TestEnv env) : ApiTest(env)
{
    private Microsoft.AspNetCore.Builder.WebApplication On(string day) =>
        AppWith(new Dictionary<string, string?> { ["PLANWISE_TEST_LICENCE_DATE"] = day });

    [Fact]
    public void TheLicenceIsHardCoded()
    {
        Assert.Equal(new DateOnly(2026, 1, 1), Licence.Start);
        Assert.Equal(new DateOnly(2027, 1, 1), Licence.End);
        Assert.Equal(40, Licence.MaxUsers);
    }

    [Fact]
    public void TheTestDateIsIgnoredOutsideTests()
    {
        var production = TestEnv.MakeSettings(new Dictionary<string, string?> { ["PLANWISE_ENV"] = "production" });
        Assert.Null(production.LicenceTestDate);
    }

    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-12-31")]
    public async Task ChangesAreAllowedInsideThePeriod(string day)
    {
        var api = await SignedIn(await MakeUser("admin@example.com", isAdmin: true), On(day));
        await api.Post("/projects", new { key = "MKT", name = "Marketing" }).Expect(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("2027-01-01")]
    [InlineData("2027-06-01")]
    [InlineData("2025-12-31")]
    public async Task PlanwiseIsReadOnlyOutsideThePeriod(string day)
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeProject("MKT");
        var app = On(day);
        var api = await SignedIn(admin, app); // signing in still works

        var refused = await api.Post("/projects", new { key = "OPS", name = "Operations" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("licence_ended", await refused.ErrorCode());
        Assert.Equal("licence_ended", await (await api.Post("/projects/MKT/issues", new { title = "x" })).ErrorCode());
        Assert.Equal("licence_ended", await (await api.Patch("/projects/MKT", new { name = "y" })).ErrorCode());
        Assert.Equal("licence_ended", await (await api.Delete("/projects/MKT")).ErrorCode());
        Assert.Equal("licence_ended", await (await api.Post("/admin/invites", new { email = "x@example.com" })).ErrorCode());

        // Reading still works, and people can still get in and out.
        await api.Get("/projects").Ok();
        await api.Get("/home").Ok();
        var licence = (await api.Get("/auth/me").Ok())["licence"]!;
        Assert.True((bool)licence["expired"]!);
        Assert.Equal("2027-01-01", (string?)licence["end"]);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await api.Post("/notifications/read-all")).StatusCode);
        var check = (await api.Get("/admin/status").Ok())["checks"]!.AsArray().First(c => (string?)c!["key"] == "licence")!;
        Assert.Equal("critical", (string?)check["level"]);
        Assert.Contains("read-only", (string)check["summary"]!);
        await api.Post("/auth/logout").Expect(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AdminsAreWarnedInTheLast30Days()
    {
        var api = await SignedIn(await MakeUser("admin@example.com", isAdmin: true), On("2026-12-20"));
        var licence = (await api.Get("/auth/me").Ok())["licence"]!;
        Assert.True((bool)licence["ending_soon"]!);
        Assert.Equal(12, (int)licence["days_left"]!);
        var check = (await api.Get("/admin/status").Ok())["checks"]!.AsArray().First(c => (string?)c!["key"] == "licence")!;
        Assert.Equal("warn", (string?)check["level"]);
        Assert.Contains("1 Jan 2027, in 12 days", (string)check["summary"]!);
    }

    private async Task Fill(int count)
    {
        for (var n = 0; n < count; n++) await MakeUser($"person{n}@example.com");
    }

    [Fact]
    public async Task InvitesStopAt40People()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await Fill(Licence.MaxUsers - 2); // 39 accounts with the admin
        var api = await SignedIn(admin);
        await api.Post("/admin/invites", new { email = "last@example.com" }).Expect(HttpStatusCode.Created);
        // The open invite holds the 40th place.
        var full = await api.Post("/admin/invites", new { email = "one.more@example.com" });
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("user_limit", await full.ErrorCode());
        Assert.Equal(0, (int)(await api.Get("/auth/me").Ok())["licence"]!["places_left"]!);

        // Cancelling the invite frees the place again.
        Guid inviteId;
        await using (var db = Env.Db()) inviteId = (await db.Invites.SingleAsync(i => i.Email == "last@example.com")).Id;
        await api.Delete($"/admin/invites/{inviteId}").Expect(HttpStatusCode.NoContent);
        await api.Post("/admin/invites", new { email = "one.more@example.com" }).Expect(HttpStatusCode.Created);
    }

    [Fact]
    public async Task AnOldInviteCannotMakeA41stAccount()
    {
        var api = await SignedIn(await MakeUser("admin@example.com", isAdmin: true));
        var link = (string)(await api.Post("/admin/invites", new { email = "late@example.com" }).Ok(HttpStatusCode.Created))["link"]!;
        var token = link.Split("#token=")[1];
        await Fill(Licence.MaxUsers - 1); // accounts made some other way fill every place
        var accepted = await Client().Post("/auth/invites/accept", new { token, display_name = "Late", password = Factories.Password });
        Assert.Equal(HttpStatusCode.Conflict, accepted.StatusCode);
        Assert.Equal("user_limit", await accepted.ErrorCode());
    }

    [Fact]
    public async Task ReactivatingSomeoneNeedsAFreePlace()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var gone = await MakeUser("gone@example.com");
        var api = await SignedIn(admin);
        await api.Patch($"/admin/users/{gone.Id}", new { is_active = false }).Ok();
        await Fill(Licence.MaxUsers - 1);
        var refused = await api.Patch($"/admin/users/{gone.Id}", new { is_active = true });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("user_limit", await refused.ErrorCode());
        // Deactivating someone else frees a place.
        Guid other;
        await using (var db = Env.Db()) other = (await db.Users.SingleAsync(u => u.Email == "person0@example.com")).Id;
        await api.Patch($"/admin/users/{other}", new { is_active = false }).Ok();
        await api.Patch($"/admin/users/{gone.Id}", new { is_active = true }).Ok();
    }

    [Fact]
    public async Task PortalRequestersDoNotTakeAPlace()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await Fill(Licence.MaxUsers - 1); // every staff place is taken
        var customer = await MakeUser("customer0@example.com", accountType: "requester");
        await using (var db = Env.Db()) Assert.Equal(Licence.MaxUsers, await Licence.ActiveUsersAsync(db));
        var api = await SignedIn(admin);
        Assert.Equal("user_limit", await (await api.Post("/admin/invites", new { email = "staff@example.com" })).ErrorCode());
        await api.Post("/admin/invites", new { email = "customer@example.com", account_type = "requester" }).Expect(HttpStatusCode.Created);
        // Turning a requester into staff needs a place too.
        var promoted = await api.Patch($"/admin/users/{customer.Id}", new { account_type = "staff" });
        Assert.Equal("user_limit", await promoted.ErrorCode());
    }
}
