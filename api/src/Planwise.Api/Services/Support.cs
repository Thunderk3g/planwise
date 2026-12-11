using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Support reports (docs/support-operations.md, 5-7): the overview by client, level, status and
/// desk; the SLA report of targets that crossed their SLA; and the time report that splits
/// logged hours into support and implementation work.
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
        if (from is not null && to is not null && to < from) throw AppError.Field("to", "Use a date on or after the from date.");
        return (from, to);
    }

    private sealed class TicketRow
    {
        public required Ticket Ticket { get; init; }
        public required Issue Issue { get; init; }
        public required Status Status { get; init; }
        public required Project Project { get; init; }
    }

    /// <summary>Live tickets on the desks the person can see (project member, or global admin).</summary>
    private static IQueryable<TicketRow> VisibleTickets(PlanwiseDb db, Actor actor)
    {
        var visible = Policy.VisibleProjectIds(db, actor);
        return from t in db.Tickets
               join i in db.Issues on t.IssueId equals i.Id
               join s in db.Statuses on i.StatusId equals s.Id
               join p in db.Projects on t.ProjectId equals p.Id
               where visible.Contains(t.ProjectId) && i.DeletedAt == null
               select new TicketRow { Ticket = t, Issue = i, Status = s, Project = p };
    }

    private static bool Crossed(string state) => state is "missed" or "breached";

    /// <summary>At least one target was missed, or is past due and still unmet.</summary>
    public static bool IsBreached(Ticket ticket, Issue issue, DateTime now) =>
        Crossed(Tickets.SlaState(ticket.CreatedAt, ticket.FirstResponseDueAt, ticket.FirstRespondedAt, now))
        || Crossed(Tickets.SlaState(ticket.CreatedAt, ticket.ResolutionDueAt, issue.ResolvedAt, now));

    private sealed class Tally
    {
        public int Open;
        public int Closed;
        public int Breached;

        public void Add(bool open, bool breached)
        {
            if (open) Open++;
            else Closed++;
            if (breached) Breached++;
        }

        public Dictionary<string, object?> Out() => new() { ["open"] = Open, ["closed"] = Closed, ["breached"] = Breached };
    }

    public static async Task<Dictionary<string, object?>> OverviewAsync(PlanwiseDb db, Settings settings, Actor actor, DateOnly? from, DateOnly? to)
    {
        var now = DateTime.UtcNow;
        var query = VisibleTickets(db, actor);
        if (from is { } f)
        {
            var start = LocalDayStartUtc(settings, f);
            query = query.Where(r => r.Ticket.CreatedAt >= start);
        }
        if (to is { } t)
        {
            var end = LocalDayStartUtc(settings, t.AddDays(1));
            query = query.Where(r => r.Ticket.CreatedAt < end);
        }
        var rows = await query.ToListAsync();
        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.Ticket.ClientId));

        var totals = new Tally();
        var byClient = new Dictionary<Guid, (Tally All, Dictionary<string, Tally> Levels)>();
        var noClient = (All: new Tally(), Levels: Tickets.Levels.ToDictionary(l => l, _ => new Tally()));
        var anyWithoutClient = false;
        var byStatus = new Dictionary<(string Name, string Category), int>();
        var byDesk = new Dictionary<Guid, (Project Project, Tally Tally)>();

        // Every desk the person can see is listed, even with no tickets yet.
        var visible = Policy.VisibleProjectIds(db, actor);
        foreach (var desk in await db.Projects.Where(p => visible.Contains(p.Id) && p.ServiceDeskEnabled && !p.IsArchived).ToListAsync())
            byDesk[desk.Id] = (desk, new Tally());

        foreach (var row in rows)
        {
            var open = row.Issue.ResolvedAt is null;
            var breached = IsBreached(row.Ticket, row.Issue, now);
            totals.Add(open, breached);
            (Tally All, Dictionary<string, Tally> Levels) bucket;
            if (row.Ticket.ClientId is { } clientId)
            {
                if (!byClient.TryGetValue(clientId, out bucket))
                {
                    bucket = (new Tally(), Tickets.Levels.ToDictionary(l => l, _ => new Tally()));
                    byClient[clientId] = bucket;
                }
            }
            else
            {
                bucket = noClient;
                anyWithoutClient = true;
            }
            bucket.All.Add(open, breached);
            if (bucket.Levels.TryGetValue(row.Ticket.Level, out var levelTally)) levelTally.Add(open, breached);
            var statusKey = (row.Status.Name, row.Status.Category);
            byStatus[statusKey] = byStatus.GetValueOrDefault(statusKey) + 1;
            if (!byDesk.TryGetValue(row.Project.Id, out var desk))
            {
                desk = (row.Project, new Tally());
                byDesk[row.Project.Id] = desk;
            }
            desk.Tally.Add(open, breached);
        }

        Dictionary<string, object?> ClientOut(Client? client, (Tally All, Dictionary<string, Tally> Levels) bucket)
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
                .ThenBy(kv => kv.Key.Name, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new Dictionary<string, object?> { ["category"] = kv.Key.Category, ["name"] = kv.Key.Name, ["count"] = kv.Value })
                .ToList(),
            ["by_desk"] = byDesk.Values
                .OrderBy(d => d.Project.Name, StringComparer.OrdinalIgnoreCase)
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

    public static async Task<Dictionary<string, object?>> SlaReportAsync(PlanwiseDb db, Settings settings, Actor actor,
        string? level, ClientFilter? client, string? projectKey, DateOnly? from, DateOnly? to)
    {
        var now = DateTime.UtcNow;
        var query = VisibleTickets(db, actor)
            .Where(r => (r.Ticket.FirstResponseDueAt != null
                         && ((r.Ticket.FirstRespondedAt != null && r.Ticket.FirstRespondedAt > r.Ticket.FirstResponseDueAt)
                             || (r.Ticket.FirstRespondedAt == null && r.Ticket.FirstResponseDueAt < now)))
                        || (r.Ticket.ResolutionDueAt != null
                            && ((r.Issue.ResolvedAt != null && r.Issue.ResolvedAt > r.Ticket.ResolutionDueAt)
                                || (r.Issue.ResolvedAt == null && r.Ticket.ResolutionDueAt < now))));
        if (level is not null) query = query.Where(r => r.Ticket.Level == level);
        if (client is { NoClient: true }) query = query.Where(r => r.Ticket.ClientId == null);
        else if (client?.Id is { } clientId) query = query.Where(r => r.Ticket.ClientId == clientId);
        if (!string.IsNullOrEmpty(projectKey))
        {
            var key = projectKey.ToUpperInvariant();
            query = query.Where(r => r.Project.Key == key);
        }
        var rows = await query.ToListAsync();
        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.Ticket.ClientId));

        var items = new List<(string Level, double Overdue, string Key, string Target, Dictionary<string, object?> Out)>();
        foreach (var row in rows)
        {
            var ticket = row.Ticket;
            foreach (var (target, due, met) in new[]
                     {
                         ("first_response", ticket.FirstResponseDueAt, ticket.FirstRespondedAt),
                         ("resolution", ticket.ResolutionDueAt, row.Issue.ResolvedAt),
                     })
            {
                if (due is not { } dueAt) continue;
                var state = Tickets.SlaState(ticket.CreatedAt, dueAt, met, now);
                if (!Crossed(state)) continue;
                var dueDay = LocalDate(settings, dueAt);
                if ((from is { } f && dueDay < f) || (to is { } t && dueDay > t)) continue;
                var overdue = Math.Round(((met ?? now) - dueAt).TotalHours, 1, MidpointRounding.ToEven);
                var key = Issues.IssueKey(row.Project, row.Issue);
                items.Add((ticket.Level, overdue, key, target, new Dictionary<string, object?>
                {
                    ["issue"] = new Dictionary<string, object?>
                    {
                        ["key"] = key,
                        ["title"] = row.Issue.Title,
                        ["status"] = new { name = row.Status.Name, category = row.Status.Category },
                    },
                    ["project"] = new { key = row.Project.Key, name = row.Project.Name },
                    ["client"] = Clients.Brief(ticket.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null),
                    ["level"] = ticket.Level,
                    ["target"] = target,
                    ["state"] = state,
                    ["due_at"] = dueAt,
                    ["met_at"] = met,
                    ["overdue_hours"] = overdue,
                }));
            }
        }
        var sorted = items
            .OrderBy(i => i.Level, StringComparer.Ordinal)
            .ThenByDescending(i => i.Overdue)
            .ThenBy(i => i.Key, StringComparer.Ordinal)
            .ThenBy(i => i.Target, StringComparer.Ordinal)
            .ToList();
        return new Dictionary<string, object?>
        {
            ["items"] = sorted.Select(i => i.Out).ToList(),
            ["summary"] = Tickets.Levels.ToDictionary(l => l, l => sorted.Count(i => i.Level == l)),
        };
    }

    // --- time report ---------------------------------------------------------------------------

    private static double Hours(decimal value) => (double)Math.Round(value, 2, MidpointRounding.ToEven);

    private sealed record LogRow(DateOnly Date, Guid UserId, Guid? ClientId, string Kind, decimal Hours);

    public static async Task<Dictionary<string, object?>> TimeReportAsync(PlanwiseDb db, Actor actor,
        DateOnly fromDay, DateOnly toDay, Guid? userId, ClientFilter? client)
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

        var rows = logs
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

        return new Dictionary<string, object?>
        {
            ["rows"] = rows,
            ["by_user_day"] = byUserDay,
            ["by_client"] = byClient,
            ["totals"] = new Dictionary<string, object?>
            {
                ["support_hours"] = Hours(Sum(logs, "support")),
                ["implementation_hours"] = Hours(Sum(logs, "implementation")),
                ["total_hours"] = Hours(Sum(logs)),
            },
        };
    }
}
