// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Time logs, the weekly timesheet and approval (test_planning.py).</summary>
public class TimelogsTests(TestEnv env) : PlanningTestBase(env)
{
    [Fact]
    public async Task HoursByPersonAreSummedPerPerson()
    {
        var lead = await As(Lead);
        var member = await As(Member);
        var item = await Task(lead, new { title = "Shared work" });
        var url = $"/issues/{item["key"]}/time-logs";
        await member.Post(url, new { hours = 2, log_date = Iso(Today), is_billable = false }).Expect(HttpStatusCode.Created);
        await member.Post(url, new { hours = 1.5, log_date = Iso(Today.AddDays(-1)) }).Expect(HttpStatusCode.Created);
        var refused = await member.Post(url, new { hours = 8, log_date = Iso(Today.AddDays(-2)) }).Ok(HttpStatusCode.Created);
        await lead.Post($"/projects/MKT/time-logs/{refused["id"]}/reject").Expect(HttpStatusCode.OK);
        await lead.Post(url, new { hours = 1.25, log_date = Iso(Today) }).Expect(HttpStatusCode.Created);

        var rows = (await lead.Get("/projects/MKT/stats").Ok())["hours_by_person"]!.AsArray();
        Assert.Equal(
            [("Bikash Member", 3.5, 1.5), ("Asha Lead", 1.25, 1.25)],
            rows.Select(r => ((string)r!["user"]!["display_name"]!, (double)r["hours"]!, (double)r["billable_hours"]!)));
        // Written as before: a number with a fraction part, as the Python release wrote it.
        await member.Post(url, new { hours = 0.5, log_date = Iso(Today), is_billable = false }).Expect(HttpStatusCode.Created);
        var again = (await lead.Get("/projects/MKT/stats").Ok())["hours_by_person"]!.AsArray();
        Assert.Equal("""{"hours":4.0,"billable_hours":1.5}""",
            new JsonObject { ["hours"] = again[0]!["hours"]!.DeepClone(), ["billable_hours"] = again[0]!["billable_hours"]!.DeepClone() }.ToJsonString());
    }

    [Fact]
    public async Task TimeLogsTimesheetAndApproval()
    {
        var lead = await As(Lead);
        var member = await As(Member);
        var item = await Task(lead, new { title = "Print flyers", assignee_id = Member.Id, estimate_hours = 6 });
        var key = (string)item["key"]!;
        var log = await member.Post($"/issues/{key}/time-logs", new { hours = 2.5, log_date = Iso(Today), note = "Proofs" }).Ok(HttpStatusCode.Created);
        Assert.Equal("pending", (string?)log["approval"]);
        Assert.Equal("Bikash Member", (string?)log["user"]!["display_name"]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.Post($"/issues/{key}/time-logs", new { hours = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await member.Post($"/issues/{key}/time-logs", new { hours = 1, log_date = Iso(Today.AddDays(5)) })).StatusCode);
        Assert.Equal(2.5, (double)(await lead.Get($"/issues/{key}").Ok())["logged_hours"]!);
        Assert.Equal(2.5, (double)(await lead.Get($"/issues/{key}/time-logs").Ok())["total_hours"]!);

        var sheet = await member.Get($"/timesheet?week={Iso(Today)}").Ok();
        var row = ((JsonArray)sheet["rows"]!).Single(r => (string?)r!["issue"]!["key"] == key)!;
        Assert.Equal(2.5, (double)row["cells"]![Iso(Today)]!["hours"]!);
        Assert.True((bool)row["can_log"]!);
        Assert.Equal(2.5, (double)sheet["total"]!);
        Assert.Equal(7, ((JsonArray)sheet["days"]!).Count);
        Assert.Equal(DayOfWeek.Monday, DateOnly.Parse((string)sheet["week_start"]!).DayOfWeek);
        // A timesheet cell holds the day's total: setting it replaces what was there.
        var cell = await member.Put($"/issues/{key}/time-logs/day", new { log_date = Iso(Today), hours = 4 }).Ok();
        Assert.Equal(4, (double)cell["hours"]!);
        Assert.Equal(4, (double)(await member.Get($"/timesheet?week={Iso(Today)}").Ok())["total"]!);
        var logs = (JsonArray)(await member.Get($"/issues/{key}/time-logs").Ok())["items"]!;
        Assert.Single(logs);
        Assert.Equal("Proofs", (string?)logs[0]!["note"]);
        var logId = (string)logs[0]!["id"]!;

        // Only project admins decide; the author can't change an approved log.
        Assert.Empty((JsonArray)(await member.Get("/approvals").Ok())["items"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Post($"/projects/MKT/time-logs/{logId}/approve")).StatusCode);
        var waiting = await lead.Get("/approvals").Ok();
        Assert.Equal([logId], ((JsonArray)waiting["items"]!).Select(i => (string)i!["id"]!).ToList());
        Assert.Equal(key, (string?)waiting["items"]![0]!["issue"]!["key"]);
        Assert.Equal("approved", (string?)(await lead.Post($"/projects/MKT/time-logs/{logId}/approve").Ok())["approval"]);
        Assert.Equal(HttpStatusCode.Conflict, (await member.Patch($"/projects/MKT/time-logs/{logId}", new { hours = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await member.Put($"/issues/{key}/time-logs/day", new { log_date = Iso(Today), hours = 1 })).StatusCode);
        Assert.Empty((JsonArray)(await lead.Get("/approvals").Ok())["items"]!);
        Assert.Single((JsonArray)(await lead.Get("/approvals?state=approved").Ok())["items"]!);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lead.Get("/approvals?state=maybe")).StatusCode);

        // People change only their own time.
        var own = await lead.Post($"/issues/{key}/time-logs", new { hours = 1 }).Ok(HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Delete($"/projects/MKT/time-logs/{own["id"]}")).StatusCode);
        await lead.Delete($"/projects/MKT/time-logs/{own["id"]}").Expect(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task TimeOfDayOnTimeEntries()
    {
        // The time of day of the work, if given; with both times the hours follow from them.
        var lead = await As(Lead);
        var member = await As(Member);
        var item = await Task(lead, new { title = "Print flyers" });
        var url = $"/issues/{item["key"]}/time-logs";
        var plain = await member.Post(url, new { hours = 2 }).Ok(HttpStatusCode.Created);
        Assert.Null(plain["start_time"]);
        Assert.Null(plain["end_time"]);
        var timed = await member.Post(url, new { log_date = Iso(Today), start_time = "10:00", end_time = "11:30" }).Ok(HttpStatusCode.Created);
        Assert.Equal(1.5, (double)timed["hours"]!);
        Assert.Equal("10:00", (string?)timed["start_time"]);
        Assert.Equal("11:30", (string?)timed["end_time"]);
        var withBreak = await member.Post(url, new { hours = 1, start_time = "13:00", end_time = "15:00" }).Ok(HttpStatusCode.Created);
        Assert.Equal(1, (double)withBreak["hours"]!);
        var open = await member.Post(url, new { hours = 0.5, start_time = "16:00:00" }).Ok(HttpStatusCode.Created);
        Assert.Equal("16:00", (string?)open["start_time"]);
        Assert.Null(open["end_time"]);
        var bad = new (object Body, string Field, string Problem)[]
        {
            (new { start_time = "10:00" }, "hours", "Enter the hours, or a start and an end time."), // no hours and no end
            (new { hours = 1, end_time = "10:00" }, "start_time", "Give the start time too, or leave the end time empty."), // an end without a start
            (new { start_time = "11:00", end_time = "10:00" }, "end_time", "The end time must be after the start time."),
            (new { hours = 3, start_time = "10:00", end_time = "11:00" }, "hours", "That is more than the 1.00 h between the start and end time."), // more than the span
        };
        foreach (var (body, field, problem) in bad)
        {
            var refused = await member.Post(url, body).Expect(HttpStatusCode.UnprocessableEntity);
            var first = (await refused.Json())["error"]!["details"]!["fields"]![0]!;
            Assert.Equal(field, (string?)first["field"]);
            Assert.Equal(problem, (string?)first["problem"]);
        }
        var timedId = (string)timed["id"]!;
        var moved = await member.Patch($"/projects/MKT/time-logs/{timedId}", new { start_time = "09:00", end_time = "12:00" }).Ok();
        Assert.Equal(3, (double)moved["hours"]!);
        await member.Patch($"/projects/MKT/time-logs/{timedId}", new { hours = 5 }).Expect(HttpStatusCode.UnprocessableEntity);
        // Clearing the times keeps the hours.
        var cleared = await member.Patch($"/projects/MKT/time-logs/{timedId}", new { start_time = (string?)null, end_time = (string?)null }).Ok();
        Assert.Null(cleared["start_time"]);
        Assert.Equal(3, (double)cleared["hours"]!);
        foreach (var extra in (JsonArray)(await member.Get(url).Ok())["items"]!)
            if (extra!["start_time"] is not null)
                await member.Delete($"/projects/MKT/time-logs/{extra["id"]}").Expect(HttpStatusCode.NoContent);
        Assert.Equal(5, (double)(await member.Get(url).Ok())["total_hours"]!);
    }

    [Fact]
    public async Task RejectedTimeDoesNotCountAsLogged()
    {
        // B-02, as in the report: 2 h rejected + 1.5 h approved on a 2 h estimate.
        var lead = await As(Lead);
        var member = await As(Member);
        var item = await Task(lead, new { title = "Reverse calculation", estimate_hours = 2 });
        var url = $"/issues/{item["key"]}/time-logs";
        var rejected = await member.Post(url, new { hours = 2, log_date = Iso(Today), is_billable = false }).Ok(HttpStatusCode.Created);
        var approved = await member.Post(url, new { hours = 1.5, log_date = Iso(Today) }).Ok(HttpStatusCode.Created);
        await lead.Post($"/projects/MKT/time-logs/{rejected["id"]}/reject").Expect(HttpStatusCode.OK);
        await lead.Post($"/projects/MKT/time-logs/{approved["id"]}/approve").Expect(HttpStatusCode.OK);

        var logs = await lead.Get(url).Ok();
        Assert.Equal(2, ((JsonArray)logs["items"]!).Count); // the rejected entry stays listed, as a record
        Assert.Equal(1.5, (double)logs["total_hours"]!);
        Assert.Equal(1.5, (double)logs["billable_hours"]!);
        Assert.Equal(2, (double)logs["rejected_hours"]!);
        Assert.Equal(1.5, (double)(await lead.Get($"/issues/{item["key"]}").Ok())["logged_hours"]!); // not over 2 h
        var stats = await lead.Get("/projects/MKT/stats").Ok();
        Assert.Equal(1.5, (double)stats["rollup"]!["logged_hours"]!);
        Assert.Equal(1.5, (double)stats["hours_by_person"]![0]!["hours"]!);
        var sheet = await member.Get($"/timesheet?week={Iso(Today)}").Ok();
        var row = ((JsonArray)sheet["rows"]!).Single(r => (string?)r!["issue"]!["key"] == (string?)item["key"])!;
        Assert.Equal(1.5, (double)row["total"]!);
        Assert.Equal(1.5, (double)sheet["total"]!);
    }

    [Fact]
    public async Task ARejectedLogGoesBackToPendingWhenEdited()
    {
        var lead = await As(Lead);
        var member = await As(Member);
        var item = await Task(lead, new { title = "Book venue" });
        var log = await member.Post($"/issues/{item["key"]}/time-logs", new { hours = 1.5 }).Ok(HttpStatusCode.Created);
        Assert.Equal(Iso(Today), (string?)log["log_date"]);
        Assert.Equal("rejected", (string?)(await lead.Post($"/projects/MKT/time-logs/{log["id"]}/reject").Ok())["approval"]);
        var edited = await member.Patch($"/projects/MKT/time-logs/{log["id"]}", new { hours = 2, is_billable = false }).Ok();
        Assert.Equal("pending", (string?)edited["approval"]);
        Assert.Null(edited["decided_at"]);
        Assert.Equal(2, (double)edited["hours"]!);
        Assert.False((bool)edited["is_billable"]!);
        var listed = await lead.Get($"/issues/{item["key"]}/time-logs").Ok();
        Assert.Equal(2, (double)listed["total_hours"]!);
        Assert.Equal(0, (double)listed["billable_hours"]!);
        // Setting a cell to zero clears it.
        var cleared = await member.Put($"/issues/{item["key"]}/time-logs/day", new { log_date = Iso(Today), hours = 0 }).Ok();
        Assert.Equal(0, (double)cleared["hours"]!);
        Assert.Empty((JsonArray)(await lead.Get($"/issues/{item["key"]}/time-logs").Ok())["items"]!);
    }
}
