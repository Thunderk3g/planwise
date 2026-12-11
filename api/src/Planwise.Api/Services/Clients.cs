using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Core;
using Planwise.Data;
using Planwise.Http;

namespace Planwise.Services;

/// <summary>
/// Clients: the companies the team supports (docs/support-operations.md, 1). A requester, a
/// project and a ticket can each belong to one client.
/// </summary>
public static class Clients
{
    public const int MaxName = 120;

    public sealed class ClientIn
    {
        [MaxLength(1000)] public required string Name { get; set; }
    }

    public sealed class ClientPatch
    {
        [MaxLength(1000)] public string? Name { get; set; }
        public bool? IsActive { get; set; }
    }

    /// <summary>{id, name}, or null.</summary>
    public static object? Brief(Client? client) => client is null ? null : new { id = client.Id, name = client.Name };

    public static async Task<Dictionary<Guid, Client>> ByIdAsync(PlanwiseDb db, IEnumerable<Guid?> ids)
    {
        var wanted = ids.Where(i => i.HasValue).Select(i => i!.Value).Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await db.Clients.Where(c => wanted.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
    }

    public static async Task<object?> BriefAsync(PlanwiseDb db, Guid? id) =>
        id is { } value ? Brief(await db.Clients.FindAsync(value)) : null;

    /// <summary>The client id from a request body: null clears it, an unknown id is a 422 on the field.</summary>
    public static async Task<Guid?> CheckAsync(PlanwiseDb db, Guid? id, string field = "client_id")
    {
        if (id is null) return null;
        if (!await db.Clients.AnyAsync(c => c.Id == id)) throw AppError.Field(field, "Choose one of the clients.");
        return id;
    }

    /// <summary>Active clients for pickers, by name.</summary>
    public static async Task<List<object>> ListActiveAsync(PlanwiseDb db)
    {
        var rows = await db.Clients.Where(c => c.IsActive).OrderBy(c => c.Name.ToLower()).ThenBy(c => c.Id).ToListAsync();
        return rows.Select(c => (object)new { id = c.Id, name = c.Name }).ToList();
    }

    private static async Task<List<Dictionary<string, object?>>> AdminRowsAsync(PlanwiseDb db, IReadOnlyList<Client> clients)
    {
        var ids = clients.Select(c => c.Id).ToList();
        var users = await db.Users.Where(u => u.ClientId != null && ids.Contains(u.ClientId.Value))
            .GroupBy(u => u.ClientId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var projects = await db.Projects.Where(p => p.ClientId != null && ids.Contains(p.ClientId.Value))
            .GroupBy(p => p.ClientId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        var open = await (from t in db.Tickets
                          join i in db.Issues on t.IssueId equals i.Id
                          where t.ClientId != null && ids.Contains(t.ClientId.Value) && i.DeletedAt == null && i.ResolvedAt == null
                          group t by t.ClientId!.Value into g
                          select new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
        return clients.Select(c => new Dictionary<string, object?>
        {
            ["id"] = c.Id,
            ["name"] = c.Name,
            ["is_active"] = c.IsActive,
            ["user_count"] = users.GetValueOrDefault(c.Id),
            ["project_count"] = projects.GetValueOrDefault(c.Id),
            ["open_tickets"] = open.GetValueOrDefault(c.Id),
        }).ToList();
    }

    public static async Task<List<Dictionary<string, object?>>> AdminListAsync(PlanwiseDb db)
    {
        var clients = await db.Clients.OrderBy(c => c.Name.ToLower()).ThenBy(c => c.Id).ToListAsync();
        return await AdminRowsAsync(db, clients);
    }

    private static string CheckName(string? value)
    {
        var name = Text.CleanLine(value ?? "").Trim();
        if (name.Length == 0) throw AppError.Field("name", "Give the client a name.");
        if (Text.CodePoints(name) > MaxName) throw AppError.Field("name", $"Use at most {MaxName} characters.");
        return name;
    }

    private static async Task CheckUniqueAsync(PlanwiseDb db, string name, Guid? ownId)
    {
        var lowered = name.ToLower();
        if (await db.Clients.AnyAsync(c => c.Name.ToLower() == lowered && c.Id != ownId))
            throw new AppError("conflict", "A client with this name already exists.");
    }

    public static async Task<Dictionary<string, object?>> CreateAsync(Ctx ctx, ClientIn body)
    {
        var name = CheckName(body.Name);
        await CheckUniqueAsync(ctx.Db, name, null);
        var client = new Client { Name = name };
        ctx.Db.Clients.Add(client);
        await ctx.Db.SaveChangesAsync();
        Common.Audit(ctx.Db, ctx.Actor.UserId, "client.created", "client", client.Id, ctx.Ip, new { name });
        await ctx.Db.SaveChangesAsync();
        return (await AdminRowsAsync(ctx.Db, [client]))[0];
    }

    public static async Task<Dictionary<string, object?>> UpdateAsync(Ctx ctx, Guid clientId, Patch<ClientPatch> patch)
    {
        var client = await ctx.Db.Clients.FindAsync(clientId) ?? throw new AppError("not_found", "We can't find that client.");
        var changes = new Dictionary<string, object?>();
        if (patch.Has("name"))
        {
            var name = CheckName(patch.Value.Name);
            await CheckUniqueAsync(ctx.Db, name, client.Id);
            if (name != client.Name)
            {
                changes["name"] = new { from = client.Name, to = name };
                client.Name = name;
            }
        }
        if (patch.Has("is_active"))
        {
            if (patch.Value.IsActive is not { } active) throw AppError.Field("is_active", "Choose true or false.");
            if (active != client.IsActive)
            {
                changes["is_active"] = active;
                client.IsActive = active;
            }
        }
        if (changes.Count > 0)
        {
            client.UpdatedAt = DateTime.UtcNow;
            Common.Audit(ctx.Db, ctx.Actor.UserId, "client.updated", "client", client.Id, ctx.Ip, changes);
        }
        await ctx.Db.SaveChangesAsync();
        return (await AdminRowsAsync(ctx.Db, [client]))[0];
    }
}
