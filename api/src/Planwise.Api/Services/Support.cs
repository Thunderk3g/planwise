using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Support reports (docs/support-operations.md, 5-7): the overview by client, level, status and
/// desk; the desk names and one client's open tickets for the support pages; the SLA report of
/// targets that crossed their SLA; and the time report that splits logged hours into support
/// and implementation work.
/// </summary>
public static class Support
{
    public const int MaxTimeReportDays = 92;

    /// <summary>The start of a local calendar day, in UTC.</summary>
    public static DateTime LocalDayStartUtc(Settings settings, DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), settings.TimeZone);

    public static DateOnly LocalDate(Settings settings, DateTime utc) => DateOnly.FromDateTime(settings.ToLocal(utc));

    /// <summary>Optional from/to dates; to must not be before from.</summary>
    public static (DateOnly? From, DateOnly? To) DateRange(Query q)
    {
        var from = q.Date("from");
        var to = q.Date("to");
        q.Check();
        CheckRange(from, to);
        return (from, to);
    }

    /// <summary><c>to</c> must not be before <c>from</c>.</summary>
    public static void CheckRange(DateOnly? from, DateOnly? to)
    {
        if (from is not null && to is not null && to < from) throw AppError.Field("to", "Use a date on or after the from date.");
    }

    public const int MaxSlaRows = 1000; // targets in one SLA report answer
    public const int SlaRows = 500;
    public const int ClientTicketsPerDesk = 50;

    private sealed class Tally
    {
        public int Open;
        public int Closed;
        public int Breached;

        public void Add(int open, int closed, int breached)
        {
            Open += open;
            Closed += closed;
            Breached += breached;
        }

        public Dictionary<string, object?> Out() => new() { ["open"] = Open, ["closed"] = Closed, ["breached"] = Breached };
    }

    private sealed class Bucket
    {
        public Tally All { get; } = new();
        public Dictionary<string, Tally> Levels { get; } = Tickets.Levels.ToDictionary(l => l, _ => new Tally());
    }

    /// <summary>
    /// The tickets are counted in the database, one row per desk, client, level and status: a
    /// few hundred rows at most, however many tickets there are. "Breached" is a ticket with a
    /// target that crossed its SLA: met late (missed), or past due and still unmet, the same
    /// rule as <see cref="Tickets.SlaState"/>.
    /// </summary>
    public static async Task<Dictionary<string, object?>> OverviewAsync(PlanwiseDb db, Settings settings, Actor actor, DateOnly? from, DateOnly? to)
    {
        var now = DateTime.UtcNow;
        var visible = Policy.VisibleProjectIds(db, actor);
        var query = from t in db.Tickets
                    join i in db.Issues on t.IssueId equals i.Id
                    join s in db.Statuses on i.StatusId equals s.Id
                    where visible.Contains(t.ProjectId) && i.DeletedAt == null
                    select new { Ticket = t, Issue = i, Status = s };
        if (from is { } f)
        {
            var start = LocalDayStartUtc(settings, f);
            query = query.Where(r => r.Ticket.CreatedAt >= start);
        }
        if (to is { } t2)
        {
            var end = LocalDayStartUtc(settings, t2.AddDays(1));
            query = query.Where(r => r.Ticket.CreatedAt < end);
        }
        var rows = await query
            .GroupBy(r => new { r.Ticket.ProjectId, r.Ticket.ClientId, r.Ticket.Level, r.Status.Name, r.Status.Category })
            .Select(g => new
            {
                g.Key.ProjectId,
                g.Key.ClientId,
                g.Key.Level,
                g.Key.Name,
                g.Key.Category,
                Open = g.Count(r => r.Issue.ResolvedAt == null),
                Closed = g.Count(r => r.Issue.ResolvedAt != null),
                Breached = g.Count(r =>
                    (r.Ticket.FirstResponseDueAt != null
                     && ((r.Ticket.FirstRespondedAt != null && r.Ticket.FirstRespondedAt > r.Ticket.FirstResponseDueAt)
                         || (r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt < now)))
                    || (r.Ticket.ResolutionDueAt != null
                        && ((r.Issue.ResolvedAt != null && r.Issue.ResolvedAt > r.Ticket.ResolutionDueAt)
                            || (r.Issue.ResolvedAt == null && r.Ticket.ResolutionDueAt < now)))),
            })
            .ToListAsync();
        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.ClientId));

        var totals = new Tally();
        var byClient = new Dictionary<Guid, Bucket>();
        var noClient = new Bucket();
        var anyWithoutClient = false;
        var byStatus = new Dictionary<(string Name, string Category), int>();
        var byDesk = new Dictionary<Guid, (Project Project, Tally Tally)>();

        // Every desk the person can see is listed, even with no tickets yet.
        foreach (var desk in await db.Projects.Where(p => visible.Contains(p.Id) && p.ServiceDeskEnabled && !p.IsArchived).ToListAsync())
            byDesk[desk.Id] = (desk, new Tally());
        // A desk that was switched off or archived still shows the tickets it has.
        var otherDesks = rows.Select(r => r.ProjectId).Where(id => !byDesk.ContainsKey(id)).Distinct().ToList();
        if (otherDesks.Count > 0)
            foreach (var desk in await db.Projects.Where(p => otherDesks.Contains(p.Id)).ToListAsync())
                byDesk[desk.Id] = (desk, new Tally());

        foreach (var row in rows)
        {
            totals.Add(row.Open, row.Closed, row.Breached);
            Bucket bucket;
            if (row.ClientId is { } clientId)
            {
                if (!byClient.TryGetValue(clientId, out bucket!)) byClient[clientId] = bucket = new Bucket();
            }
            else
            {
                bucket = noClient;
                anyWithoutClient = true;
            }
            bucket.All.Add(row.Open, row.Closed, row.Breached);
            if (bucket.Levels.TryGetValue(row.Level, out var levelTally)) levelTally.Add(row.Open, row.Closed, row.Breached);
            var statusKey = (row.Name, row.Category);
            byStatus[statusKey] = byStatus.GetValueOrDefault(statusKey) + row.Open + row.Closed;
            byDesk[row.ProjectId].Tally.Add(row.Open, row.Closed, row.Breached);
        }

        Dictionary<string, object?> ClientOut(Client? client, Bucket bucket)
        {
            var output = new Dictionary<string, object?> { ["client"] = Clients.Brief(client) };
            foreach (var (k, v) in bucket.All.Out()) output[k] = v;
            output["by_level"] = bucket.Levels.ToDictionary(l => l.Key, l => l.Value.Out());
            return output;
        }

        var clientEntries = byClient
            .Select(kv => (Client: clients.GetValueOrDefault(kv.Key), Bucket: kv.Value))
            .ToList();
        if (anyWithoutClient) clientEntries.Add((null, noClient));
        var categoryOrder = new Dictionary<string, int> { ["todo"] = 0, ["in_progress"] = 1, ["done"] = 2 };
        return new Dictionary<string, object?>
        {
            ["totals"] = totals.Out(),
            ["by_client"] = clientEntries
                .OrderByDescending(e => e.Bucket.All.Open)
                .ThenBy(e => e.Client is null)
                .ThenBy(e => e.Client?.Name.ToLowerInvariant(), StringComparer.Ordinal)
                .Select(e => ClientOut(e.Client, e.Bucket))
                .ToList(),
            ["by_status"] = byStatus
                .OrderBy(kv => categoryOrder.GetValueOrDefault(kv.Key.Category, 3))
                .ThenBy(kv => kv.Key.Name.ToLowerInvariant(), StringComparer.Ordinal)
                .Select(kv => new Dictionary<string, object?> { ["category"] = kv.Key.Category, ["name"] = kv.Key.Name, ["count"] = kv.Value })
                .ToList(),
            ["by_desk"] = byDesk.Values
                .OrderBy(d => d.Project.Name.ToLowerInvariant(), StringComparer.Ordinal)
                .ThenBy(d => d.Project.Key, StringComparer.Ordinal)
                .Select(d =>
                {
                    var output = new Dictionary<string, object?> { ["project"] = new { key = d.Project.Key, name = d.Project.Name } };
                    foreach (var (k, v) in d.Tally.Out()) output[k] = v;
                    return output;
                })
                .ToList(),
        };
    }

    /// <summary>
    /// The service desks the person can see, <c>[{key, name}]</c> by name: live projects with
    /// the help portal on, and any project that has tickets (a desk whose portal was turned
    /// off, or that was archived, still has them). The same desks as the overview's by_desk.
    /// </summary>
    public static async Task<List<object>> DesksAsync(PlanwiseDb db, Actor actor)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        var withTickets = from t in db.Tickets
                          join i in db.Issues on t.IssueId equals i.Id
                          where i.DeletedAt == null
                          select t.ProjectId;
        var rows = await db.Projects
            .Where(p => visible.Contains(p.Id) && ((p.ServiceDeskEnabled && !p.IsArchived) || withTickets.Contains(p.Id)))
            .Select(p => new { p.Key, p.Name })
            .ToListAsync();
        return rows
            .OrderBy(p => p.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => (object)new { key = p.Key, name = p.Name })
            .ToList();
    }

    /// <summary>
    /// One client's open tickets on every desk the person can see, in one answer: per desk the
    /// first <paramref name="limit"/> in the queue's order, and <c>more</c> when the desk has
    /// others. Desks without an open ticket of the client are left out. The items have the
    /// queue's shape. One statement with a window function reads at most limit + 1 tickets per
    /// desk.
    /// </summary>
    public static async Task<Dictionary<string, object?>> ClientTicketsAsync(PlanwiseDb db, Actor actor, ClientFilter client, int limit = ClientTicketsPerDesk)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        var open = Tickets.OpenQueueRows(db);
        open = client.NoClient
            ? open.Where(r => r.Ticket.ClientId == null)
            : open.Where(r => r.Ticket.ClientId == client.Id);
        var take = limit + 1;
        // Per desk the first tickets in the queue's order (ROW_NUMBER over the desk in SQL).
        var firsts =
            from p in db.Projects
            where visible.Contains(p.Id)
            from r in open.Where(r => r.Ticket.ProjectId == p.Id)
                .OrderBy(Tickets.NoUrgentDue).ThenBy(Tickets.UrgentDue)
                .ThenBy(r => r.Issue.Priority).ThenBy(r => r.Ticket.CreatedAt).ThenBy(r => r.Issue.Id)
                .Take(take) // the queue's order, as Tickets.ByUrgency
            select new Tickets.QueueRow { Ticket = r.Ticket, Issue = r.Issue, Category = r.Category, Project = p };
        // Desks by name; inside a desk the queue's order again.
        var rows = await Tickets.ThenByUrgency(firsts.OrderBy(r => r.Project!.Name.ToLower()).ThenBy(r => r.Project!.Key)).ToListAsync();

        var shown = new List<(Ticket Ticket, Issue Issue)>();
        var groups = new List<(Project Project, List<Guid> Items, bool More)>();
        foreach (var row in rows)
        {
            if (groups.Count == 0 || groups[^1].Project.Id != row.Project!.Id) groups.Add((row.Project!, [], false));
            var group = groups[^1];
            if (group.Items.Count < limit)
            {
                group.Items.Add(row.Issue.Id);
                shown.Add((row.Ticket, row.Issue));
            }
            else groups[^1] = (group.Project, group.Items, true);
        }
        var issuesOut = await Issues.IssuesOutAsync(db, shown.Select(r => r.Issue).ToList());
        var issues = shown.Select((r, index) => (r.Issue.Id, Out: issuesOut[index])).ToDictionary(r => r.Id, r => r.Out);
        var tickets = await Tickets.TicketsOutAsync(db, shown);
        return new Dictionary<string, object?>
        {
            ["desks"] = groups.Select(g => new Dictionary<string, object?>
            {
                ["project"] = new { key = g.Project.Key, name = g.Project.Name },
                ["items"] = g.Items.Select(id => new { issue = issues[id], ticket = tickets[id] }).ToList(),
                ["more"] = g.More,
            }).ToList(),
        };
    }

    /// <summary>One target of a ticket that crossed its SLA.</summary>
    private sealed class Target
    {
        public required string Name { get; init; }
        public required DateTime DueAt { get; init; }
        public required DateTime? MetAt { get; init; }
        public required string Level { get; init; }
        public required Guid? ClientId { get; init; }
        public required Guid ProjectId { get; init; }
        public required int Number { get; init; }
        public required string Title { get; init; }
        public required Guid StatusId { get; init; }
    }

    /// <summary>
    /// Every target that crossed its SLA, found, filtered, counted and sorted in the database.
    ///
    /// One answer holds at most <paramref name="limit"/> targets, starting at
    /// <paramref name="offset"/> in the report's order. <c>total</c> says how many there are;
    /// <c>total</c> and <c>summary</c> always count all of them. One statement counts the
    /// targets by level, one reads the page; past the end the count alone answers.
    /// </summary>
    public static async Task<Dictionary<string, object?>> SlaReportAsync(PlanwiseDb db, Settings settings, Actor actor,
        string? level, ClientFilter? client, string? projectKey, DateOnly? from, DateOnly? to,
        int limit = SlaRows, int offset = 0)
    {
        var now = DateTime.UtcNow;
        var visible = Policy.VisibleProjectIds(db, actor);
        var live = from t in db.Tickets
                   join i in db.Issues on t.IssueId equals i.Id
                   where visible.Contains(t.ProjectId) && i.DeletedAt == null
                   select new { Ticket = t, Issue = i };
        if (level is not null) live = live.Where(r => r.Ticket.Level == level);
        if (client is { NoClient: true }) live = live.Where(r => r.Ticket.ClientId == null);
        else if (client?.Id is { } clientId) live = live.Where(r => r.Ticket.ClientId == clientId);
        if (!string.IsNullOrEmpty(projectKey))
        {
            var key = projectKey.ToUpperInvariant();
            live = live.Where(r => db.Projects.Where(p => p.Key == key).Select(p => p.Id).Contains(r.Ticket.ProjectId));
        }

        // "Crossed": met late (missed), or past due and still unmet (breached). `from` and `to`
        // are days in the app's time zone, compared with the target's due time.
        var response = live.Where(r => r.Ticket.FirstResponseDueAt != null
            && ((r.Ticket.FirstRespondedAt != null && r.Ticket.FirstRespondedAt > r.Ticket.FirstResponseDueAt)
                || (r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt < now)));
        var resolution = live.Where(r => r.Ticket.ResolutionDueAt != null
            && ((r.Issue.ResolvedAt != null && r.Issue.ResolvedAt > r.Ticket.ResolutionDueAt)
                || (r.Issue.ResolvedAt == null && r.Ticket.ResolutionDueAt < now)));
        if (from is { } f)
        {
            var start = LocalDayStartUtc(settings, f);
            response = response.Where(r => r.Ticket.FirstResponseDueAt >= start);
            resolution = resolution.Where(r => r.Ticket.ResolutionDueAt >= start);
        }
        if (to is { } t2)
        {
            var end = LocalDayStartUtc(settings, t2.AddDays(1));
            response = response.Where(r => r.Ticket.FirstResponseDueAt < end);
            resolution = resolution.Where(r => r.Ticket.ResolutionDueAt < end);
        }
        var targets = response
            .Select(r => new Target
            {
                Name = "first_response",
                DueAt = r.Ticket.FirstResponseDueAt!.Value,
                MetAt = r.Ticket.FirstRespondedAt,
                Level = r.Ticket.Level,
                ClientId = r.Ticket.ClientId,
                ProjectId = r.Ticket.ProjectId,
                Number = r.Issue.Number,
                Title = r.Issue.Title,
                StatusId = r.Issue.StatusId,
            })
            .Concat(resolution.Select(r => new Target
            {
                Name = "resolution",
                DueAt = r.Ticket.ResolutionDueAt!.Value,
                MetAt = r.Issue.ResolvedAt,
                Level = r.Ticket.Level,
                ClientId = r.Ticket.ClientId,
                ProjectId = r.Ticket.ProjectId,
                Number = r.Issue.Number,
                Title = r.Issue.Title,
                StatusId = r.Issue.StatusId,
            }));

        var perLevel = await targets.GroupBy(t => t.Level).Select(g => new { Level = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Level, g => g.Count);
        var total = perLevel.Values.Sum();
        var rows = total > offset
            ? await (from t in targets
                     join s in db.Statuses on t.StatusId equals s.Id
                     join p in db.Projects on t.ProjectId equals p.Id
                     // By level, then the most overdue first; the rest only makes the order fixed.
                     orderby t.Level, (t.MetAt ?? now) - t.DueAt descending, p.Key, t.Number, t.Name
                     select new
                     {
                         t.Name, t.DueAt, t.MetAt, t.Level, t.ClientId, t.Number, t.Title,
                         StatusName = s.Name, s.Category, p.Key, ProjectName = p.Name,
                     }).Skip(offset).Take(limit).ToListAsync()
            : [];
        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.ClientId));
        return new Dictionary<string, object?>
        {
            ["items"] = rows.Select(row => new Dictionary<string, object?>
            {
                ["issue"] = new Dictionary<string, object?>
                {
                    ["key"] = $"{row.Key}-{row.Number}",
                    ["title"] = row.Title,
                    ["status"] = new { name = row.StatusName, category = row.Category },
                },
                ["project"] = new { key = row.Key, name = row.ProjectName },
                ["client"] = Clients.Brief(row.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null),
                ["level"] = row.Level,
                ["target"] = row.Name,
                ["state"] = row.MetAt is not null ? "missed" : "breached",
                ["due_at"] = row.DueAt,
                ["met_at"] = row.MetAt,
                ["overdue_hours"] = Math.Round(((row.MetAt ?? now) - row.DueAt).TotalHours, 1, MidpointRounding.ToEven),
            }).ToList(),
            ["summary"] = Tickets.Levels.ToDictionary(l => l, l => perLevel.GetValueOrDefault(l)),
            ["total"] = total,
        };
    }

    // --- time report ---------------------------------------------------------------------------

    private static double Hours(decimal value) => (double)Math.Round(value, 2, MidpointRounding.ToEven);

    private sealed record LogRow(DateOnly Date, Guid UserId, Guid? ClientId, string Kind, decimal Hours);

    public static async Task<Dictionary<string, object?>> TimeReportAsync(PlanwiseDb db, Actor actor,
        DateOnly fromDay, DateOnly toDay, Guid? userId, ClientFilter? client, bool includeRows = true)
    {
        if (toDay < fromDay) throw AppError.Field("to", "Use a date on or after the from date.");
        if (toDay.DayNumber - fromDay.DayNumber > MaxTimeReportDays)
            throw AppError.Field("to", $"Choose at most {MaxTimeReportDays} days.");
        // Everyone but a global admin sees only their own time.
        Guid? onlyUser = actor.IsAdmin ? userId : actor.UserId;
        var query = from l in db.TimeLogs
                    join i in db.Issues on l.IssueId equals i.Id
                    join p in db.Projects on l.ProjectId equals p.Id
                    join t in db.Tickets on i.Id equals t.IssueId into tickets
                    from t in tickets.DefaultIfEmpty()
                    // Hours an admin rejected are not counted, as in every other report.
                    where i.DeletedAt == null && l.LogDate >= fromDay && l.LogDate <= toDay && l.Approval != "rejected"
                    select new { l.LogDate, l.UserId, l.Hours, IsTicket = t != null, TicketClient = t == null ? null : t.ClientId, ProjectClient = p.ClientId };
        if (onlyUser is { } only) query = query.Where(r => r.UserId == only);
        var logs = (await query.ToListAsync())
            .Select(r => r.IsTicket
                ? new LogRow(r.LogDate, r.UserId, r.TicketClient, "support", r.Hours)
                : new LogRow(r.LogDate, r.UserId, r.ProjectClient, "implementation", r.Hours))
            .Where(r => client is null || client.Matches(r.ClientId))
            .ToList();
        var users = await Common.UsersByIdAsync(db, logs.Select(l => l.UserId));
        var clients = await Clients.ByIdAsync(db, logs.Select(l => l.ClientId));
        string UserName(Guid id) => users.TryGetValue(id, out var u) ? u.DisplayName.ToLowerInvariant() : "";
        object? UserOut(Guid id) => users.TryGetValue(id, out var u) ? Common.UserBrief(u) : new { id };
        Client? ClientOf(Guid? id) => id is { } value ? clients.GetValueOrDefault(value) : null;
        // Clients by name, "no client" last.
        string ClientSort(Guid? id) => ClientOf(id) is { } c ? "0" + c.Name.ToLowerInvariant() : "1";

        decimal Sum(IEnumerable<LogRow> rows, string? kind = null) => rows.Where(r => kind is null || r.Kind == kind).Sum(r => r.Hours);

        // The detail the totals are built from; the support page shows the totals only.
        var rows = !includeRows ? null : logs
            .GroupBy(l => (l.Date, l.UserId, l.ClientId, l.Kind))
            .OrderBy(g => g.Key.Date)
            .ThenBy(g => UserName(g.Key.UserId), StringComparer.Ordinal)
            .ThenBy(g => g.Key.UserId)
            .ThenBy(g => ClientSort(g.Key.ClientId), StringComparer.Ordinal)
            .ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
            .Select(g => new Dictionary<string, object?>
            {
                ["date"] = g.Key.Date,
                ["user"] = UserOut(g.Key.UserId),
                ["client"] = Clients.Brief(ClientOf(g.Key.ClientId)),
                ["kind"] = g.Key.Kind,
                ["hours"] = Hours(Sum(g)),
            })
            .ToList();

        var byUserDay = logs
            .GroupBy(l => (l.Date, l.UserId))
            .OrderBy(g => g.Key.Date)
            .ThenBy(g => UserName(g.Key.UserId), StringComparer.Ordinal)
            .ThenBy(g => g.Key.UserId)
            .Select(g => new Dictionary<string, object?>
            {
                ["date"] = g.Key.Date,
                ["user"] = UserOut(g.Key.UserId),
                ["support_hours"] = Hours(Sum(g, "support")),
                ["implementation_hours"] = Hours(Sum(g, "implementation")),
                ["total_hours"] = Hours(Sum(g)),
                ["clients"] = g.GroupBy(l => l.ClientId)
                    .OrderBy(c => ClientSort(c.Key), StringComparer.Ordinal)
                    .Select(c => new Dictionary<string, object?>
                    {
                        ["client"] = Clients.Brief(ClientOf(c.Key)),
                        ["support_hours"] = Hours(Sum(c, "support")),
                        ["implementation_hours"] = Hours(Sum(c, "implementation")),
                    })
                    .ToList(),
            })
            .ToList();

        var byClient = logs
            .GroupBy(l => l.ClientId)
            .OrderByDescending(g => Sum(g))
            .ThenBy(g => ClientSort(g.Key), StringComparer.Ordinal)
            .Select(g => new Dictionary<string, object?>
            {
                ["client"] = Clients.Brief(ClientOf(g.Key)),
                ["support_hours"] = Hours(Sum(g, "support")),
                ["implementation_hours"] = Hours(Sum(g, "implementation")),
                ["total_hours"] = Hours(Sum(g)),
            })
            .ToList();

        var output = new Dictionary<string, object?>();
        if (rows is not null) output["rows"] = rows;
        output["by_user_day"] = byUserDay;
        output["by_client"] = byClient;
        output["totals"] = new Dictionary<string, object?>
        {
            ["support_hours"] = Hours(Sum(logs, "support")),
            ["implementation_hours"] = Hours(Sum(logs, "implementation")),
            ["total_hours"] = Hours(Sum(logs)),
        };
        return output;
    }
}
