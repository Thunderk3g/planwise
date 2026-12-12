using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Planwise.Data;

/// <summary>
/// One-shot migration entry point (<c>Planwise.Api migrate</c>).
///
/// 1. Refuse to run if the OS collation library changed since the database was created (B2),
///    because text indexes may then be silently wrong.
/// 2. Apply the embedded SQL files in Data/Migrations in order, in one transaction, as
///    planwise_owner. Applied versions are recorded in <c>schema_migrations</c>.
///
/// Databases created by the Python release (Alembic) are adopted: the file numbers are the
/// Alembic revision ids ("0001" to "0010"), so the Alembic revision tells which files already
/// ran, and only the newer ones are applied: a database at Alembic revision "0009" gets
/// 0010_performance_indexes, one at "0010" gets nothing. The SQL of each file is the SQL its
/// Alembic revision runs, so both ways give the same schema.
///
/// The first help desk releases numbered the two help desk files 0004 and 0005, before the
/// main line took 0004 to 0007. Such a database is recognised and its two entries become
/// 0008 and 0009, so the four files in between are still applied.
/// </summary>
public static class Migrator
{
    public sealed class CollationMismatchException(string message) : Exception(message);

    public sealed record Script(string Version, string Name, string Sql)
    {
        public string Checksum => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sql))).ToLowerInvariant();
    }

    public static IReadOnlyList<Script> Scripts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        const string prefix = "Planwise.Data.Migrations.";
        var scripts = new List<Script>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var name = resource[prefix.Length..^4];
            scripts.Add(new Script(name[..4], name, reader.ReadToEnd()));
        }
        return scripts;
    }

    /// <summary>The help desk files under their first numbers (old name, table it created).</summary>
    private static readonly (string OldVersion, string OldName, string Version, string Table)[] RenumberedHelpDesk =
    [
        ("0004", "0004_ticketing_portal", "0008", "tickets"),
        ("0005", "0005_support_operations", "0009", "support_levels"),
    ];

    public static async Task CheckCollationAsync(NpgsqlConnection conn)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT datcollversion, pg_database_collation_actual_version(oid) FROM pg_database WHERE datname = current_database()", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        var recorded = reader.IsDBNull(0) ? null : reader.GetString(0);
        var actual = reader.IsDBNull(1) ? null : reader.GetString(1);
        if (recorded is not null && actual is not null && recorded != actual)
        {
            throw new CollationMismatchException(
                $"The database collation version changed from {recorded} to {actual} " +
                "(the Postgres image's OS library was updated). Text indexes may be wrong. " +
                "Follow 'Collation version changed' in docs/ops.md: REINDEX DATABASE, then " +
                "ALTER DATABASE ... REFRESH COLLATION VERSION, then run migrate again.");
        }
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params (string, object?)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Apply pending migrations. Returns the versions applied.</summary>
    public static async Task<List<string>> MigrateAsync(string ownerConnectionString, ILogger? log = null)
    {
        await using var conn = new NpgsqlConnection(ownerConnectionString);
        await conn.OpenAsync();
        await CheckCollationAsync(conn);
        await using var tx = await conn.BeginTransactionAsync();
        var ran = new List<string>();
        foreach (var script in await PlanAsync(conn, tx, log))
        {
            log?.LogInformation("applying migration {Name}", script.Name);
            await ExecAsync(conn, tx, script.Sql);
            await ExecAsync(conn, tx, "INSERT INTO schema_migrations (version, name, checksum) VALUES (@v, @n, @c)",
                ("v", script.Version), ("n", script.Name), ("c", script.Checksum));
            ran.Add(script.Version);
        }
        await tx.CommitAsync();
        return ran;
    }

    /// <summary>The versions a migrate would apply now. Changes nothing.</summary>
    public static async Task<List<string>> PendingAsync(string ownerConnectionString)
    {
        await using var conn = new NpgsqlConnection(ownerConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var pending = (await PlanAsync(conn, tx, null)).Select(s => s.Version).ToList();
        await tx.RollbackAsync();
        return pending;
    }

    /// <summary>Brings the bookkeeping up to date and returns the files still to apply, in order.</summary>
    private static async Task<List<Script>> PlanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ILogger? log)
    {
        // One migrate at a time, even if two are started by mistake.
        await ExecAsync(conn, tx, "SELECT pg_advisory_xact_lock(7426_1001)");
        await ExecAsync(conn, tx, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version TEXT NOT NULL,
                name TEXT NOT NULL,
                checksum TEXT NOT NULL,
                applied_at TIMESTAMP WITH TIME ZONE DEFAULT now() NOT NULL,
                CONSTRAINT pk_schema_migrations PRIMARY KEY (version)
            )
            """);
        var scripts = Scripts();
        // A database from the first help desk release: move its two entries to the new numbers
        // (0005 first, so the numbers never clash).
        foreach (var (_, oldName, version, _) in RenumberedHelpDesk.Reverse())
        {
            var script = scripts.Single(s => s.Version == version);
            await ExecAsync(conn, tx, "UPDATE schema_migrations SET version = @v, name = @n, checksum = @c WHERE name = @old",
                ("v", script.Version), ("n", script.Name), ("c", script.Checksum), ("old", oldName));
        }
        var applied = new HashSet<string>();
        await using (var cmd = new NpgsqlCommand("SELECT version FROM schema_migrations", conn, tx))
        await using (var reader = await cmd.ExecuteReaderAsync())
            while (await reader.ReadAsync()) applied.Add(reader.GetString(0));

        if (applied.Count == 0)
        {
            // Adopt a database migrated by Alembic (the Python release).
            var hasAlembic = (bool)(await ScalarAsync(conn, tx, "SELECT to_regclass('public.alembic_version') IS NOT NULL"))!;
            if (hasAlembic && await ScalarAsync(conn, tx, "SELECT version_num FROM alembic_version LIMIT 1") is string revision)
            {
                var done = scripts.Where(s => string.CompareOrdinal(s.Version, revision) <= 0).Select(s => s.Version).ToHashSet();
                // The same renumbering for a Python help desk database: its revisions 0004 and
                // 0005 were the help desk, which shows in the tables that exist.
                foreach (var (oldVersion, _, version, table) in RenumberedHelpDesk)
                {
                    if (string.CompareOrdinal(revision, "0008") >= 0 || string.CompareOrdinal(oldVersion, revision) > 0) continue;
                    if (!(bool)(await ScalarAsync(conn, tx, $"SELECT to_regclass('public.{table}') IS NOT NULL"))!) continue;
                    done.Add(version);
                    done.RemoveWhere(v => string.CompareOrdinal(v, "0003") > 0 && string.CompareOrdinal(v, "0008") < 0);
                }
                foreach (var script in scripts.Where(s => done.Contains(s.Version)))
                {
                    await ExecAsync(conn, tx, "INSERT INTO schema_migrations (version, name, checksum) VALUES (@v, @n, @c)",
                        ("v", script.Version), ("n", script.Name), ("c", script.Checksum));
                    applied.Add(script.Version);
                }
                log?.LogInformation("adopted Alembic database at revision {Revision}", revision);
            }
        }
        return scripts.Where(s => !applied.Contains(s.Version)).ToList();
    }
}
