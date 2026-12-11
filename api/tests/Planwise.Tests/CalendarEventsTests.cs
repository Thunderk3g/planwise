// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>F-03: shared events and reminders on the project calendar (tests/test_calendar_events.py).</summary>
public class CalendarEventsTests(TestEnv env) : ApiTest(env)
{
    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    [Fact]
    public async Task MembersShareEventsAndOnlyTheAuthorOrAnAdminChangesThem()
    {
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        var member = await MakeUser("member@example.com", "Bikash Member");
        var other = await MakeUser("other@example.com", "Chandra Member");
        var viewer = await MakeUser("viewer@example.com", "Dipa Viewer");
        var outsider = await MakeUser("out@example.com", "Oscar Outsider");
        await MakeProject("MKT", new Dictionary<User, string>
        {
            [lead] = "admin", [member] = "member", [other] = "member", [viewer] = "viewer",
        });
        var (bikash, chandra, asha) = (await As(member), await As(other), await As(lead));

        var day = DateOnly.FromDateTime(DateTime.Today).AddDays(3);
        var created = await bikash.Post("/projects/MKT/events", new
        {
            title = "  Client  review ", on_date = Iso(day), at_time = "14:30", end_time = "15:30", note = "Room 2",
        }).Ok(HttpStatusCode.Created);
        Assert.Equal("Client review", (string?)created["title"]);
        Assert.Equal("event", (string?)created["kind"]);
        Assert.Null(created["remind_at"]);
        Assert.Equal("14:30", (string?)created["at_time"]);
        Assert.Equal("15:30", (string?)created["end_time"]);
        Assert.Equal("Room 2", (string?)created["note"]);
        Assert.Equal("MKT", (string?)created["project"]!["key"]);
        Assert.Equal("Bikash Member", (string?)created["created_by"]!["display_name"]);
        Assert.True((bool)created["can_edit"]!);
        var backwards = new { title = "x", on_date = Iso(day), at_time = "10:00", end_time = "09:00" };
        var refused = await bikash.Post("/projects/MKT/events", backwards).Expect(HttpStatusCode.UnprocessableEntity);
        Assert.Equal("end_time", (string?)(await refused.Json())["error"]!["details"]!["fields"]![0]!["field"]);

        // Everyone in the project sees it; people outside don't.
        var window = $"from={Iso(day.AddDays(-1))}&to={Iso(day.AddDays(1))}";
        foreach (var api in new[] { chandra, await As(viewer), asha })
        {
            var listed = (JsonArray)await api.Get($"/calendar/events?{window}&project=MKT").Ok();
            Assert.Equal(["Client review"], listed.Select(e => (string)e!["title"]!).ToList());
        }
        Assert.Empty((JsonArray)await (await As(outsider)).Get($"/calendar/events?{window}").Ok());
        // Only members: a global admin outside the project doesn't see it either.
        var boss = await MakeUser("boss@example.com", "Sita Admin", isAdmin: true);
        Assert.Empty((JsonArray)await (await As(boss)).Get($"/calendar/events?{window}").Ok());
        var id = (string)created["id"]!;
        var seen = ((JsonArray)await chandra.Get($"/calendar/events?{window}").Ok()).Single(e => (string)e!["id"]! == id)!;
        Assert.False((bool)seen["can_edit"]!);
        Assert.True((bool)((JsonArray)await bikash.Get($"/calendar/events?{window}").Ok())[0]!["can_edit"]!);

        // Viewers can't add; another member can't change it; the author and admins can.
        var viewerApi = await As(viewer);
        await viewerApi.Post("/projects/MKT/events", new { title = "x", on_date = Iso(day) }).Expect(HttpStatusCode.Forbidden);
        var path = $"/projects/MKT/events/{id}";
        var denied = await chandra.Patch(path, new { title = "Mine now" }).Expect(HttpStatusCode.Forbidden);
        Assert.Equal("Only the person who added this, or a project admin, can change it.",
            (string?)(await denied.Json())["error"]!["message"]);
        await chandra.Delete(path).Expect(HttpStatusCode.Forbidden);
        var moved = await bikash.Patch(path, new { on_date = Iso(day.AddDays(1)), at_time = (string?)null }).Ok();
        Assert.Null(moved["at_time"]);
        Assert.Null(moved["end_time"]); // all day again
        Assert.Equal("Room 3", (string?)(await asha.Patch(path, new { note = "Room 3" }).Ok())["note"]);
        // Title, kind, date and note can't be cleared: a null leaves them as they were.
        var kept = await asha.Patch(path, new { title = (string?)null, kind = (string?)null, note = (string?)null }).Ok();
        Assert.Equal("Client review", (string?)kept["title"]);
        Assert.Equal("Room 3", (string?)kept["note"]);
        await bikash.Post("/projects/MKT/events", new { title = " ", on_date = Iso(day) }).Expect(HttpStatusCode.UnprocessableEntity);
        await bikash.Post("/projects/MKT/events", new { title = "x", on_date = Iso(day), kind = "party" }).Expect(HttpStatusCode.UnprocessableEntity);
        await bikash.Get("/calendar/events?from=2026-01-01&to=2026-06-01").Expect(HttpStatusCode.UnprocessableEntity);
        await bikash.Get("/calendar/events?from=2026-01-01").Expect(HttpStatusCode.UnprocessableEntity);
        await asha.Delete(path).Expect(HttpStatusCode.NoContent);
        Assert.Empty((JsonArray)await bikash.Get($"/calendar/events?{window}").Ok());
    }

    [Fact]
    public async Task EventsAreListedByDayThenTimeWithAllDayOnesFirst()
    {
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin" });
        var asha = await As(lead);
        var day = DateOnly.FromDateTime(DateTime.Today).AddDays(2);
        await asha.Post("/projects/MKT/events", new { title = "Late", on_date = Iso(day), at_time = "16:00:00" }).Expect(HttpStatusCode.Created);
        await asha.Post("/projects/MKT/events", new { title = "Early", on_date = Iso(day), at_time = "08:15" }).Expect(HttpStatusCode.Created);
        await asha.Post("/projects/MKT/events", new { title = "Whole day", on_date = Iso(day) }).Expect(HttpStatusCode.Created);
        await asha.Post("/projects/MKT/events", new { title = "Before", on_date = Iso(day.AddDays(-1)), at_time = "23:00" }).Expect(HttpStatusCode.Created);
        var listed = (JsonArray)await asha.Get($"/calendar/events?from={Iso(day.AddDays(-1))}&to={Iso(day)}").Ok();
        Assert.Equal(["Before", "Whole day", "Early", "Late"], listed.Select(e => (string)e!["title"]!).ToList());
        Assert.Equal("16:00", (string?)listed[3]!["at_time"]);
    }

    [Fact]
    public async Task RemindersReachEveryMemberOnceAtTheirTime()
    {
        var lead = await MakeUser("lead@example.com", "Asha Lead");
        var member = await MakeUser("member@example.com", "Bikash Member");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin", [member] = "member" });
        var asha = await As(lead);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var later = await asha.Post("/projects/MKT/events", new
        {
            kind = "reminder", title = "Send invoices", on_date = Iso(today.AddDays(5)),
        }).Ok(HttpStatusCode.Created);
        Assert.NotNull(later["remind_at"]);
        Assert.False((bool)later["reminded"]!);
        // With no time, it goes out at 09:00 in the Planwise time zone.
        var remindAt = DateTime.Parse((string)later["remind_at"]!, null, System.Globalization.DateTimeStyles.RoundtripKind);
        Assert.Equal(Env.Settings.LocalToUtc(today.AddDays(5), new TimeOnly(9, 0)), remindAt.ToUniversalTime());
        // A reminder set for a time already past is not sent.
        var past = await asha.Post("/projects/MKT/events", new
        {
            kind = "reminder", title = "Old", on_date = Iso(today.AddDays(-2)),
        }).Ok(HttpStatusCode.Created);
        Assert.True((bool)past["reminded"]!);

        await using (var db = Env.Db())
        {
            Assert.Equal(0, (int)(await CalendarEvents.SendRemindersAsync(db, Env.Settings))["reminders"]!);
            // Its time comes.
            var row = await db.CalendarEvents.SingleAsync(e => e.Title == "Send invoices");
            row.RemindAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            var result = await CalendarEvents.SendRemindersAsync(db, Env.Settings);
            Assert.Equal(1, (int)result["reminders"]!);
            Assert.Equal(2, (int)result["notifications"]!); // the author is reminded too
            Assert.Equal(0, (int)(await CalendarEvents.SendRemindersAsync(db, Env.Settings))["reminders"]!);
        }

        var bell = await (await As(member)).Get("/notifications").Ok();
        var items = bell is JsonObject ? (JsonArray)bell["items"]! : (JsonArray)bell;
        var reminder = items.Single(n => (string)n!["kind"]! == "calendar_reminder")!;
        Assert.StartsWith("Reminder: Send invoices (", (string)reminder["text"]!);
        Assert.EndsWith(") in Project MKT", (string)reminder["text"]!);
        Assert.Equal("/p/MKT/calendar", (string?)reminder["link"]);
        await using (var db = Env.Db())
            Assert.True(await db.Notifications.AnyAsync(n => n.UserId == lead.Id));
    }

    [Fact]
    public void TheReminderJobRunsEveryFiveMinutes()
    {
        Assert.Equal("2026-12-02T23:55", Tasks.Every5Minutes(new DateTime(2026, 12, 2, 23, 59, 0)));
        Assert.Equal("2026-12-02T09:00", Tasks.Every5Minutes(new DateTime(2026, 12, 2, 9, 4, 59)));
        Assert.Contains(Tasks.All, t => t.Name == "calendar_reminders");
        Assert.Equal("Wed 2 Dec, all day", CalendarEvents.WhenLabel(new DateOnly(2026, 12, 2), null));
        Assert.Equal("Wed 2 Dec, 14:30", CalendarEvents.WhenLabel(new DateOnly(2026, 12, 2), new TimeOnly(14, 30)));
        Assert.Equal("Wed 2 Dec, 14:30–15:00", CalendarEvents.WhenLabel(new DateOnly(2026, 12, 2), new TimeOnly(14, 30), new TimeOnly(15, 0)));
    }
}
