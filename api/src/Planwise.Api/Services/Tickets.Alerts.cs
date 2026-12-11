using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;

namespace Planwise.Services;

public static partial class Tickets
{
    /// <summary>
    /// Hourly worker task: tell the assignee (or every desk admin when nobody is assigned) once
    /// per SLA target a live ticket has passed without being met. The dedupe key keeps each
    /// alert to a single notification per person, however often the task runs.
    /// </summary>
    public static async Task<JsonObject> SlaBreachAlertsAsync(PlanwiseDb db, Settings settings)
    {
        var now = DateTime.UtcNow;
        var rows = await (
            from t in db.Tickets
            join i in db.Issues on t.IssueId equals i.Id
            join p in db.Projects on t.ProjectId equals p.Id
            where i.DeletedAt == null && !p.IsArchived && i.ResolvedAt == null
                  && ((t.FirstResponseDueAt != null && t.FirstRespondedAt == null && t.FirstResponseDueAt < now)
                      || (t.ResolutionDueAt != null && t.ResolutionDueAt < now))
            select new { Ticket = t, Issue = i, Project = p }).ToListAsync();

        var clients = await Clients.ByIdAsync(db, rows.Select(r => r.Ticket.ClientId));
        var projectIds = rows.Select(r => r.Project.Id).Distinct().ToList();
        var contacts = (await db.EscalationContacts.Where(e => projectIds.Contains(e.ProjectId)).ToListAsync())
            .GroupBy(e => e.ProjectId).ToDictionary(g => g.Key, g => g.Select(e => (Guid?)e.UserId).ToList());
        var sent = 0;
        foreach (var row in rows)
        {
            List<Guid?> recipients = row.Issue.AssigneeId is { } assignee
                ? [assignee]
                : (await DeskAdminsAsync(db, row.Project.Id)).Select(id => (Guid?)id).ToList();
            // Escalation contacts hear about every missed target on their desk. Notify.SendAsync
            // sends once per person, and the dedupe key keeps it to once per target.
            recipients.AddRange(contacts.GetValueOrDefault(row.Project.Id) ?? []);
            var client = row.Ticket.ClientId is { } cid ? clients.GetValueOrDefault(cid) : null;
            var targets = new List<(string Name, DateTime Due)>();
            if (row.Ticket.FirstResponseDueAt is { } fr && row.Ticket.FirstRespondedAt is null && fr < now)
                targets.Add(("first_response", fr));
            if (row.Ticket.ResolutionDueAt is { } rd && rd < now)
                targets.Add(("resolution", rd));
            foreach (var (name, due) in targets)
            {
                sent += await Notify.SendAsync(db, settings, "sla_breached", recipients, null, row.Project.Id, row.Issue.Id,
                    new Dictionary<string, object?>
                    {
                        ["issue_key"] = Issues.IssueKey(row.Project, row.Issue),
                        ["title"] = row.Issue.Title,
                        ["issue_title"] = row.Issue.Title,
                        ["target"] = name,
                        ["due_at"] = due,
                        ["level"] = row.Ticket.Level,
                        ["client_name"] = client?.Name,
                    },
                    dedupeKey: $"sla:{row.Issue.Id}:{name}");
            }
        }
        await db.SaveChangesAsync();
        return new JsonObject { ["tickets"] = rows.Count, ["notified"] = sent };
    }
}
