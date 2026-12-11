using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>A <c>client_id</c> filter: one client, or <c>none</c> for no client.</summary>
public sealed record ClientFilter(Guid? Id, bool NoClient)
{
    /// <summary>Reads the query parameter: a uuid, <c>none</c>, or absent (null).</summary>
    public static ClientFilter? FromQuery(Query q, string name = "client_id") => Parse(q.Str(name), name);

    /// <summary>The raw value of the parameter: a uuid, <c>none</c>, or nothing (null).</summary>
    public static ClientFilter? Parse(string? raw, string name = "client_id")
    {
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw == "none") return new ClientFilter(null, true);
        return new ClientFilter(Text.ParseGuid(raw) ?? throw AppError.Field(name, "Input should be a valid UUID or 'none'"), false);
    }

    public bool Matches(Guid? clientId) => NoClient ? clientId is null : clientId == Id;
}

/// <summary>
/// Support levels (docs/support-operations.md, 2-4): SLA targets per level on a desk, the due
/// times they give a ticket, escalation contacts, and the agent's client/level change.
/// </summary>
public static partial class Tickets
{
    public static readonly string[] Levels = ["L1", "L2", "L3"];

    public static string CheckLevel(string? value, string field)
    {
        if (value is null || !Levels.Contains(value)) throw AppError.Field(field, "Choose L1, L2 or L3.");
        return value;
    }

    public static async Task<List<Dictionary<string, object?>>> LevelsOutAsync(PlanwiseDb db, Guid projectId)
    {
        var rows = await db.SupportLevels.Where(l => l.ProjectId == projectId).ToDictionaryAsync(l => l.Level);
        return Levels.Select(level =>
        {
            var row = rows.GetValueOrDefault(level);
            return new Dictionary<string, object?>
            {
                ["level"] = level,
                ["first_response_hours"] = row?.FirstResponseHours,
                ["resolution_hours"] = row?.ResolutionHours,
            };
        }).ToList();
    }

    public static async Task<List<object?>> EscalationContactsOutAsync(PlanwiseDb db, Guid projectId)
    {
        var users = await (from e in db.EscalationContacts
                           join u in db.Users on e.UserId equals u.Id
                           where e.ProjectId == projectId
                           orderby u.DisplayName.ToLower(), u.Id
                           select u).ToListAsync();
        return users.Select(Common.UserBrief).ToList();
    }

    /// <summary>Each level given replaces that level's row.</summary>
    private static async Task SetLevelsAsync(PlanwiseDb db, Guid projectId, List<LevelIn> levels)
    {
        var seen = new HashSet<string>();
        for (var index = 0; index < levels.Count; index++)
        {
            var level = CheckLevel(levels[index].Level, $"levels.{index}.level");
            if (!seen.Add(level)) throw AppError.Field($"levels.{index}.level", "Give each level once.");
        }
        var existing = await db.SupportLevels.Where(l => l.ProjectId == projectId).ToDictionaryAsync(l => l.Level);
        foreach (var item in levels)
        {
            if (existing.TryGetValue(item.Level!, out var row))
            {
                row.FirstResponseHours = item.FirstResponseHours;
                row.ResolutionHours = item.ResolutionHours;
                row.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                db.SupportLevels.Add(new SupportLevel
                {
                    ProjectId = projectId,
                    Level = item.Level!,
                    FirstResponseHours = item.FirstResponseHours,
                    ResolutionHours = item.ResolutionHours,
                });
            }
        }
    }

    /// <summary>
    /// Replaces the desk's escalation contacts. Each must be an active staff member of the
    /// project, or a global admin. Returns how many there are now.
    /// </summary>
    private static async Task<int> SetEscalationContactsAsync(PlanwiseDb db, Guid projectId, List<Guid> userIds)
    {
        var wanted = userIds.Distinct().ToList();
        var allowed = await (from u in db.Users
                             where wanted.Contains(u.Id) && u.IsActive && u.AccountType == "staff"
                                   && (u.IsAdmin || db.ProjectMembers.Any(m => m.ProjectId == projectId && m.UserId == u.Id))
                             select u.Id).ToListAsync();
        if (allowed.Count != wanted.Count)
            throw AppError.Field("escalation_user_ids", "Choose people who work on this desk, or Planwise admins.");
        await db.EscalationContacts.Where(e => e.ProjectId == projectId && !wanted.Contains(e.UserId)).ExecuteDeleteAsync();
        var kept = await db.EscalationContacts.Where(e => e.ProjectId == projectId).Select(e => e.UserId).ToListAsync();
        foreach (var id in wanted.Where(id => !kept.Contains(id)))
            db.EscalationContacts.Add(new EscalationContact { ProjectId = projectId, UserId = id });
        return wanted.Count;
    }

    /// <summary>
    /// The due times of a ticket at a level: each target from the level's hours when they are
    /// set, else from the request type's hours, else none; counted from <paramref name="createdAt"/>.
    /// </summary>
    public static async Task<(DateTime? FirstResponse, DateTime? Resolution)> DueTimesAsync(
        PlanwiseDb db, Guid projectId, RequestType? type, string level, DateTime createdAt)
    {
        var row = await db.SupportLevels.FirstOrDefaultAsync(l => l.ProjectId == projectId && l.Level == level);
        var firstResponse = row?.FirstResponseHours ?? type?.FirstResponseHours;
        var resolution = row?.ResolutionHours ?? type?.ResolutionHours;
        return (firstResponse is { } fr ? createdAt.AddHours(fr) : null, resolution is { } rh ? createdAt.AddHours(rh) : null);
    }

    public sealed class TicketPatch
    {
        public Guid? ClientId { get; set; }
        [MaxLength(10)] public string? Level { get; set; }
    }

    /// <summary>PATCH /issues/{issue_key}/ticket: an agent changes the ticket's client or level.</summary>
    public static async Task<Dictionary<string, object?>> UpdateTicketAsync(Ctx ctx, Patch<TicketPatch> patch)
    {
        var db = ctx.Db;
        var issue = ctx.Res<Issue>();
        Issues.RequireLive(issue);
        var ticket = await db.Tickets.FindAsync(issue.Id) ?? throw new AppError("not_found", "This issue is not a ticket.");
        var now = DateTime.UtcNow;
        var changed = new List<string>();
        if (patch.Has("client_id"))
        {
            var clientId = await Clients.CheckAsync(db, patch.Value.ClientId);
            if (clientId != ticket.ClientId)
            {
                var names = await Clients.ByIdAsync(db, [ticket.ClientId, clientId]);
                Issues.Event(db, issue, ctx.Actor.UserId, "field_changed", "client",
                    ticket.ClientId is { } o && names.TryGetValue(o, out var before) ? JsonValue.Create(before.Name) : null,
                    clientId is { } n && names.TryGetValue(n, out var after) ? JsonValue.Create(after.Name) : null);
                ticket.ClientId = clientId;
                changed.Add("client_id");
            }
        }
        if (patch.Has("level"))
        {
            var level = CheckLevel(patch.Value.Level, "level");
            if (level != ticket.Level)
            {
                Issues.Event(db, issue, ctx.Actor.UserId, "field_changed", "level", JsonValue.Create(ticket.Level), JsonValue.Create(level));
                ticket.Level = level;
                var type = ticket.RequestTypeId is { } typeId ? await db.RequestTypes.FindAsync(typeId) : null;
                var (firstResponse, resolution) = await DueTimesAsync(db, ticket.ProjectId, type, level, ticket.CreatedAt);
                // A target that is already met keeps its due time.
                if (ticket.FirstRespondedAt is null) ticket.FirstResponseDueAt = firstResponse;
                if (issue.ResolvedAt is null) ticket.ResolutionDueAt = resolution;
                changed.Add("level");
            }
        }
        if (changed.Count > 0)
        {
            ticket.UpdatedAt = now;
            issue.UpdatedAt = now;
        }
        await db.SaveChangesAsync();
        return (await TicketsOutAsync(db, [(ticket, issue)]))[issue.Id];
    }
}
