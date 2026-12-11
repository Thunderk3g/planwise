using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Services;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>The bell, email states, the sweep, retries, digests, reminders and admin alerts (tests/test_notifications.py).</summary>
public class NotificationsTests(TestEnv env) : ApiTest(env)
{
    private static readonly Dictionary<string, string?> Smtp = new()
    {
        ["SMTP_HOST"] = "smtp.example.com",
        ["SMTP_FROM"] = "planwise@example.com",
    };

    private readonly Settings _mailSettings = TestEnv.MakeSettings(Smtp);
    private readonly ILogger _log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private async Task<(User Asha, User Bikash, Project Project)> World()
    {
        var asha = await MakeUser("asha@example.com", "Asha");
        var bikash = await MakeUser("bikash@example.com", "Bikash");
        var project = await MakeProject("MKT", new Dictionary<User, string> { [asha] = "member", [bikash] = "member" });
        return (asha, bikash, project);
    }

    /// <summary>An issue in the project, inserted directly (issue routes are tested elsewhere).</summary>
    private async Task<Issue> MakeIssue(Project project, string title, Guid? assignee = null, DateOnly? due = null)
    {
        await using var db = Env.Db();
        var status = await db.Statuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.Position).FirstAsync();
        var number = await db.Issues.CountAsync(i => i.ProjectId == project.Id) + 1;
        var reporter = assignee ?? await db.ProjectMembers.Where(m => m.ProjectId == project.Id).Select(m => m.UserId).FirstAsync();
        var issue = new Issue
        {
            ProjectId = project.Id, Number = number, Title = title, StatusId = status.Id, Type = "task",
            ReporterId = reporter, AssigneeId = assignee, DueDate = due, Rank = $"a{number}",
        };
        db.Issues.Add(issue);
        await db.SaveChangesAsync();
        return issue;
    }

    private async Task Notify(Settings settings, string kind, User to, User? actor, Project? project, Issue? issue, JsonObject payload, Guid? ticket = null)
    {
        await using var db = Env.Db();
        await Planwise.Services.Notify.SendAsync(db, settings, kind, [to.Id], actor?.Id, project?.Id, issue?.Id, payload, ticketIssueId: ticket);
        await db.SaveChangesAsync();
    }

    private static JsonObject Payload(Project project, Issue issue, string actor = "Asha") => new()
    {
        ["issue_key"] = $"{project.Key}-{issue.Number}",
        ["issue_title"] = issue.Title,
        ["actor_name"] = actor,
    };

    private async Task SetMode(User user, string mode)
    {
        await using var db = Env.Db();
        await db.NotificationPrefs.Where(p => p.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.EmailMode, mode));
    }

    [Fact]
    public async Task TheBellListsCountsAndMarksRead()
    {
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "Flyer", bikash.Id);
        await Notify(Env.Settings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        var bikashApi = await SignedIn(bikash);
        var ashaApi = await SignedIn(asha);
        Assert.Equal(1, (int)(await bikashApi.Get("/notifications/unread-count").Ok())["unread"]!);
        var items = (await bikashApi.Get("/notifications").Ok())["items"]!.AsArray();
        Assert.Equal("Asha assigned you MKT-1: Flyer", (string?)items[0]!["text"]);
        Assert.Equal("/i/MKT-1", (string?)items[0]!["link"]);
        var id = (string)items[0]!["id"]!;
        Assert.NotNull((await bikashApi.Post($"/notifications/{id}/read").Ok())["read_at"]);
        Assert.Equal(0, (int)(await bikashApi.Get("/notifications/unread-count").Ok())["unread"]!);
        await ashaApi.Post($"/notifications/{id}/read").Expect(HttpStatusCode.NotFound);
        await Notify(Env.Settings, "commented", bikash, asha, project, issue, Payload(project, issue));
        Assert.Equal(1, (int)(await bikashApi.Post("/notifications/read-all").Ok())["marked"]!);
    }

    [Fact]
    public async Task PagesWithACursor()
    {
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "Flyer", bikash.Id);
        for (var i = 0; i < 5; i++) await Notify(Env.Settings, "commented", bikash, asha, project, issue, Payload(project, issue));
        var api = await SignedIn(bikash);
        var first = await api.Get("/notifications?limit=3").Ok();
        Assert.Equal(3, first["items"]!.AsArray().Count);
        var cursor = Uri.EscapeDataString((string)first["next_cursor"]!);
        var second = await api.Get($"/notifications?limit=3&before={cursor}").Ok();
        Assert.Equal(2, second["items"]!.AsArray().Count);
        Assert.Null(second["next_cursor"]);
        var ids = first["items"]!.AsArray().Concat(second["items"]!.AsArray()).Select(n => (string)n!["id"]!).ToHashSet();
        Assert.Equal(5, ids.Count);
        await api.Get("/notifications?before=nonsense").Expect((HttpStatusCode)422);
        await api.Get("/notifications?limit=0").Expect((HttpStatusCode)422);
    }

    [Fact]
    public async Task RemovedMembersStopSeeingNotifications()
    {
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "x", bikash.Id);
        await Notify(Env.Settings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        await using (var db = Env.Db())
            await db.ProjectMembers.Where(m => m.ProjectId == project.Id && m.UserId == bikash.Id).ExecuteDeleteAsync();
        var api = await SignedIn(bikash);
        Assert.Empty((await api.Get("/notifications").Ok())["items"]!.AsArray());
        Assert.Equal(0, (int)(await api.Get("/notifications/unread-count").Ok())["unread"]!);
    }

    [Fact]
    public async Task RequestersSeeTheirTicketNotificationsAndLinkToThePortal()
    {
        var (asha, _, project) = await World();
        var requester = await MakeUser("req@example.com", "Rita", accountType: "requester");
        var issue = await MakeIssue(project, "Laptop broken");
        await using (var db = Env.Db())
        {
            db.Tickets.Add(new Ticket { IssueId = issue.Id, ProjectId = project.Id, RequesterId = requester.Id });
            await db.SaveChangesAsync();
        }
        var payload = new JsonObject { ["issue_key"] = "MKT-1", ["title"] = "Laptop broken", ["author_name"] = "Asha", ["excerpt"] = "On it" };
        await Notify(Env.Settings, "ticket_reply", requester, asha, project, issue, payload, ticket: issue.Id);
        await Notify(Env.Settings, "ticket_status", requester, asha, project, issue,
            new JsonObject { ["issue_key"] = "MKT-1", ["title"] = "Laptop broken", ["status"] = "Done", ["category"] = "done" }, ticket: issue.Id);
        var api = await SignedIn(requester);
        var items = (await api.Get("/notifications").Ok())["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.All(items, n => Assert.Equal("/portal/t/MKT-1", (string?)n!["link"]));
        Assert.Contains("Asha replied to your request MKT-1: Laptop broken", items.Select(n => (string?)n!["text"]));
        Assert.Contains("Your request MKT-1 is now Done: Laptop broken", items.Select(n => (string?)n!["text"]));
        Assert.Equal(2, (int)(await api.Get("/notifications/unread-count").Ok())["unread"]!);
    }

    [Fact]
    public void TicketKindsHaveSentencesAndLinks()
    {
        var created = new JsonObject { ["issue_key"] = "IT-4", ["title"] = "VPN", ["requester_name"] = "Rita", ["request_type"] = "Access" };
        Assert.Equal("Rita raised IT-4 (Access): VPN", Notifications.Describe("ticket_created", created));
        Assert.Equal("/i/IT-4", Notifications.LinkFor("ticket_created", created));
        var breached = new JsonObject { ["issue_key"] = "IT-4", ["title"] = "VPN", ["target"] = "first_response", ["due_at"] = "x" };
        Assert.Equal("IT-4 missed its first response target: VPN", Notifications.Describe("sla_breached", breached));
        Assert.Equal("/portal/t/IT-4", Notifications.LinkFor("ticket_status", breached));
        Assert.Equal("/portal/t/IT-4", Notifications.LinkFor("assigned", breached, recipientIsRequester: true));
    }

    [Fact]
    public async Task EmailStateFollowsPreferences()
    {
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "x", bikash.Id);
        await SetMode(bikash, "daily");
        await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        await Notify(_mailSettings, "mentioned", bikash, asha, project, issue, Payload(project, issue));
        await using var db = Env.Db();
        var states = await db.Notifications.ToDictionaryAsync(n => n.Kind, n => n.EmailState);
        Assert.Equal("digest", states["assigned"]);
        Assert.Equal("pending", states["mentioned"]);
        await SetMode(bikash, "off");
        await Notify(_mailSettings, "commented", bikash, asha, project, issue, Payload(project, issue));
        Assert.Equal("skipped", (await db.Notifications.FirstAsync(n => n.Kind == "commented")).EmailState);
    }

    [Fact]
    public async Task SweepSendsAndRetries()
    {
        using var mail = new FakeMail();
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "Flyer", bikash.Id);
        await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        var result = await EmailJobs.SweepEmailAsync(_mailSettings, _log);
        Assert.Equal(1, (int)result["sent"]!);
        var message = mail.Sent[0];
        Assert.Equal("bikash@example.com", message.To.Mailboxes.First().Address);
        Assert.Contains("MKT-1", message.Subject);
        Assert.StartsWith("n-", message.MessageId);
        var body = message.TextBody;
        Assert.Contains("/i/MKT-1", body);
        Assert.Contains("Flyer", body);
        await using (var db = Env.Db())
        {
            var row = await db.Notifications.FirstAsync();
            Assert.Equal("sent", row.EmailState);
            Assert.NotNull(row.SentAt);
        }

        mail.FailFor.Add("bikash@example.com");
        await Notify(_mailSettings, "commented", bikash, asha, project, issue, Payload(project, issue));
        var now = DateTime.UtcNow;
        for (var attempt = 0; attempt < 6; attempt++)
            await EmailJobs.SweepEmailAsync(_mailSettings, _log, now.AddDays(attempt));
        await using (var db = Env.Db())
        {
            var failed = await db.Notifications.Where(n => n.EmailState == "failed").ToListAsync();
            Assert.Single(failed);
            Assert.Equal(6, failed[0].EmailAttempts);
        }
    }

    [Fact]
    public async Task ConnectionErrorsStopTheBatchAndShowOnTheStatusPage()
    {
        using var mail = new FakeMail { RefuseConnection = true };
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "x", bikash.Id);
        await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        Assert.Equal("connection", (string?)(await EmailJobs.SweepEmailAsync(_mailSettings, _log))["error"]);
        await using (var db = Env.Db())
        {
            var row = await db.Notifications.FirstAsync();
            Assert.Equal("pending", row.EmailState);
            Assert.Equal(0, row.EmailAttempts);
        }
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var checks = (await (await SignedIn(admin, AppWith(Smtp))).Get("/admin/status").Ok())["checks"]!.AsArray();
        Assert.Equal("critical", (string?)checks.First(c => (string?)c!["key"] == "email")!["level"]);
    }

    [Fact]
    public async Task SweepSkipsPeopleWhoCanNoLongerSeeTheProject()
    {
        using var mail = new FakeMail();
        var (asha, bikash, project) = await World();
        var issue = await MakeIssue(project, "x", bikash.Id);
        await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        await using (var db = Env.Db())
            await db.ProjectMembers.Where(m => m.ProjectId == project.Id && m.UserId == bikash.Id).ExecuteDeleteAsync();
        Assert.Equal(1, (int)(await EmailJobs.SweepEmailAsync(_mailSettings, _log))["skipped"]!);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task SweepEmailsRequestersAboutTheirOwnTickets()
    {
        using var mail = new FakeMail();
        var (asha, _, project) = await World();
        var requester = await MakeUser("req@example.com", "Rita", accountType: "requester");
        var issue = await MakeIssue(project, "Laptop");
        await using (var db = Env.Db())
        {
            db.Tickets.Add(new Ticket { IssueId = issue.Id, ProjectId = project.Id, RequesterId = requester.Id });
            await db.SaveChangesAsync();
        }
        await Notify(_mailSettings, "ticket_reply", requester, asha, project, issue,
            new JsonObject { ["issue_key"] = "MKT-1", ["title"] = "Laptop", ["author_name"] = "Asha" }, ticket: issue.Id);
        Assert.Equal(1, (int)(await EmailJobs.SweepEmailAsync(_mailSettings, _log))["sent"]!);
        Assert.Contains("/portal/t/MKT-1", mail.Sent[0].TextBody);
        Assert.Equal("[Planwise] MKT-1: Laptop", mail.Sent[0].Subject);
    }

    [Fact]
    public async Task OneTickSendsEveryBatchThatIsDue()
    {
        using var mail = new FakeMail();
        var (asha, bikash, project) = await World();
        for (var number = 0; number < 5; number++)
        {
            var issue = await MakeIssue(project, $"Task {number}", bikash.Id);
            await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        }
        EmailJobs.BatchSize = 2;
        try
        {
            var first = await EmailJobs.SweepEmailAsync(_mailSettings, _log);
            Assert.Equal(5, (int)first["sent"]!);
            Assert.Equal("""{"sent":5,"retried":0,"failed":0,"skipped":0}""", first.ToJsonString());
            Assert.Equal("""{"sent":0}""", (await EmailJobs.SweepEmailAsync(_mailSettings, _log)).ToJsonString());
        }
        finally
        {
            EmailJobs.BatchSize = EmailJobs.Batch;
        }
        Assert.Equal(5, mail.Sent.Count);
        Assert.Equal((50, 10, 40), (EmailJobs.Batch, EmailJobs.MaxBatches, EmailJobs.SweepSeconds));
    }

    [Fact]
    public async Task ATickStopsAfterTenBatches()
    {
        using var mail = new FakeMail();
        var (asha, bikash, project) = await World();
        for (var number = 0; number < 12; number++)
        {
            var issue = await MakeIssue(project, $"Task {number}", bikash.Id);
            await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        }
        EmailJobs.BatchSize = 1;
        try
        {
            Assert.Equal(EmailJobs.MaxBatches, (int)(await EmailJobs.SweepEmailAsync(_mailSettings, _log))["sent"]!);
            Assert.Equal(2, (int)(await EmailJobs.SweepEmailAsync(_mailSettings, _log))["sent"]!);
        }
        finally
        {
            EmailJobs.BatchSize = EmailJobs.Batch;
        }
        Assert.Equal(12, mail.Sent.Count);
    }

    /// <summary>Asha and Bikash both get the daily summary and each has one thing in it.</summary>
    private async Task TwoDailyReaders()
    {
        var (asha, bikash, project) = await World();
        await SetMode(asha, "daily");
        await SetMode(bikash, "daily");
        var one = await MakeIssue(project, "One", bikash.Id);
        await Notify(_mailSettings, "assigned", bikash, asha, project, one, Payload(project, one));
        var two = await MakeIssue(project, "Two", asha.Id);
        await Notify(_mailSettings, "assigned", asha, bikash, project, two, Payload(project, two, "Bikash"));
    }

    private async Task<Dictionary<string, string>> States()
    {
        await using var db = Env.Db();
        return await (from n in db.Notifications join u in db.Users on n.UserId equals u.Id select new { u.Email, n.EmailState })
            .ToDictionaryAsync(r => r.Email, r => r.EmailState);
    }

    [Fact]
    public async Task ARefusedAddressDoesNotHoldUpTheDailySummary()
    {
        using var mail = new FakeMail();
        await TwoDailyReaders();
        mail.FailFor.Add("bikash@example.com"); // first in line
        await using (var db = Env.Db())
        {
            var result = await EmailJobs.SendDigestsAsync(db, _mailSettings);
            await db.SaveChangesAsync();
            Assert.Equal((1, 1, 2), ((int)result["sent"]!, (int)result["refused"]!, (int)result["notifications"]!));
        }
        Assert.Equal(["asha@example.com"], mail.Sent.Select(m => m.To.Mailboxes.Single().Address));
        Assert.Equal(new Dictionary<string, string> { ["bikash@example.com"] = "failed", ["asha@example.com"] = "sent" }, await States());
        await using (var db = Env.Db())
        {
            var refused = await db.Notifications.SingleAsync(n => n.EmailState == "failed");
            Assert.Contains("no such user", refused.LastError);
            Assert.Null(refused.SentAt);
            Assert.NotNull((await db.Notifications.SingleAsync(n => n.EmailState == "sent")).SentAt);
            Assert.Equal(0, (int)(await EmailJobs.SendDigestsAsync(db, _mailSettings))["notifications"]!);
        }
    }

    [Fact]
    public async Task ALostConnectionNeverSendsASummaryTwice()
    {
        using var mail = new FakeMail { DropAfter = 1 };
        await TwoDailyReaders();
        await using (var db = Env.Db())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<Core.Mail.MailConnectionException>(() => EmailJobs.SendDigestsAsync(db, _mailSettings));
            await transaction.RollbackAsync(); // what the job runner does when a task fails
        }
        Assert.Equal(new Dictionary<string, string> { ["bikash@example.com"] = "sent", ["asha@example.com"] = "digest" }, await States());
        // The failure is on the status page although the run was rolled back.
        await using (var db = Env.Db())
        {
            var health = await db.JobRuns.SingleAsync(r => r.Job == "email_health");
            Assert.Equal("failed", health.Status);
            Assert.Contains("connection lost", health.Error);
        }
        mail.DropAfter = null;
        await using (var db = Env.Db())
        {
            Assert.Equal(1, (int)(await EmailJobs.SendDigestsAsync(db, _mailSettings))["sent"]!); // the retry
            await db.SaveChangesAsync();
        }
        Assert.Equal(["bikash@example.com", "asha@example.com"], mail.Sent.Select(m => m.To.Mailboxes.Single().Address));
        Assert.Equal(new Dictionary<string, string> { ["bikash@example.com"] = "sent", ["asha@example.com"] = "sent" }, await States());
    }

    [Fact]
    public async Task DailyDigestRunsOncePerDay()
    {
        using var mail = new FakeMail();
        var (asha, bikash, project) = await World();
        await SetMode(bikash, "daily");
        foreach (var title in new[] { "One", "Two" })
        {
            var issue = await MakeIssue(project, title, bikash.Id);
            await Notify(_mailSettings, "assigned", bikash, asha, project, issue, Payload(project, issue));
        }
        var digest = Tasks.All.Where(t => t.Name == "email_digest").ToList();
        var morning = new DateTime(2026, 12, 3, 3, 0, 0, DateTimeKind.Utc); // 08:45 in Kathmandu
        await Runner.RunDueTasksAsync(_mailSettings, _log, morning, digest);
        await Runner.RunDueTasksAsync(_mailSettings, _log, morning.AddHours(2), digest);
        Assert.Single(mail.Sent);
        Assert.Contains("daily summary (2)", mail.Sent[0].Subject);
        await using var db = Env.Db();
        Assert.Equal(["sent"], await db.Notifications.Select(n => n.EmailState).Distinct().ToListAsync());
    }

    [Fact]
    public async Task DueSoonRemindersOncePerDueDate()
    {
        var (_, bikash, project) = await World();
        var soon = Env.Settings.Today().AddDays(1);
        await MakeIssue(project, "Due", bikash.Id, soon);
        await MakeIssue(project, "Later", bikash.Id, new DateOnly(2099, 1, 1));
        await using var db = Env.Db();
        Assert.Equal(1, (int)(await EmailJobs.DueSoonAsync(db, Env.Settings))["reminders"]!);
        Assert.Equal(0, (int)(await EmailJobs.DueSoonAsync(db, Env.Settings))["reminders"]!);
        var reminder = await db.Notifications.FirstAsync(n => n.Kind == "due_soon");
        Assert.Equal("MKT-1", (string?)reminder.Payload["issue_key"]);
        Assert.Equal("tomorrow", (string?)reminder.Payload["due_label"]);
    }

    [Fact]
    public async Task AdminsHearAboutStatusProblemsOnceADay()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeUser("someone@example.com");
        await using (var db = Env.Db())
        {
            var first = await EmailJobs.WatchStatusAsync(db, Env.Settings);
            var again = await EmailJobs.WatchStatusAsync(db, Env.Settings);
            Assert.True((int)first["alerts"]! >= 1);
            Assert.Equal(0, (int)again["alerts"]!);
            Assert.Equal(1, await db.Notifications.Select(n => n.UserId).Distinct().CountAsync());
        }
        var items = (await (await SignedIn(admin)).Get("/notifications").Ok())["items"]!.AsArray();
        Assert.Equal("/admin/status", (string?)items[0]!["link"]);
    }

    [Fact]
    public async Task NoSmtpMeansNoEmailWork()
    {
        var result = await EmailJobs.SweepEmailAsync(Env.Settings, _log);
        Assert.Equal(0, (int)result["sent"]!);
        Assert.Equal("smtp not configured", (string?)result["skipped"]);
    }
}
