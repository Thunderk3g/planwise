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
