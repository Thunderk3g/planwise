using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Planwise.Config;

namespace Planwise.Data;

/// <summary>
/// The one database context (architecture.md 3.3). The schema comes from the SQL files in
/// Data/Migrations, never from EF migrations; this class only maps it.
///
/// Conventions every service relies on:
///  * <c>SaveChangesAsync</c> is the equivalent of SQLAlchemy's flush: requests run in one
///    transaction that the unit-of-work filter commits after the handler returns.
///  * <c>updated_at</c> is set automatically for modified entities. Bulk
///    <c>ExecuteUpdateAsync</c> calls must set it themselves.
///  * JSONB columns are JsonObject / JsonArray / JsonNode; a node can only have one parent,
///    so call <c>DeepClone()</c> before putting a node from one tree into another.
/// </summary>
public sealed class PlanwiseDb(DbContextOptions<PlanwiseDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<UserActivityDay> UserActivityDays => Set<UserActivityDay>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();
    public DbSet<NotificationPref> NotificationPrefs => Set<NotificationPref>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ProjectGroup> ProjectGroups => Set<ProjectGroup>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Status> Statuses => Set<Status>();
    public DbSet<Label> Labels => Set<Label>();
    public DbSet<Sprint> Sprints => Set<Sprint>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<IssueLabel> IssueLabels => Set<IssueLabel>();
    public DbSet<IssueEvent> IssueEvents => Set<IssueEvent>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<SavedFilter> SavedFilters => Set<SavedFilter>();
    public DbSet<JobRun> JobRuns => Set<JobRun>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<Page> Pages => Set<Page>();
    public DbSet<IssueFollower> IssueFollowers => Set<IssueFollower>();
    public DbSet<CustomField> CustomFields => Set<CustomField>();
    public DbSet<WorkflowRule> WorkflowRules => Set<WorkflowRule>();
    public DbSet<Phase> Phases => Set<Phase>();
    public DbSet<TaskList> TaskLists => Set<TaskList>();
    public DbSet<IssueDependency> IssueDependencies => Set<IssueDependency>();
    public DbSet<TimeLog> TimeLogs => Set<TimeLog>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<IntegrationSetting> IntegrationSettings => Set<IntegrationSetting>();
    public DbSet<Meeting> Meetings => Set<Meeting>();
    public DbSet<MeetingPiece> MeetingPieces => Set<MeetingPiece>();
    public DbSet<MeetingProposal> MeetingProposals => Set<MeetingProposal>();
    public DbSet<AiUsage> AiUsages => Set<AiUsage>();
    public DbSet<RequestType> RequestTypes => Set<RequestType>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<SupportLevel> SupportLevels => Set<SupportLevel>();
    public DbSet<EscalationContact> EscalationContacts => Set<EscalationContact>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<UserActivityDay>().HasKey(x => new { x.UserId, x.Day });
        b.Entity<NotificationPref>().HasKey(x => x.UserId);
        b.Entity<ProjectMember>().HasKey(x => new { x.ProjectId, x.UserId });
        b.Entity<IssueLabel>().HasKey(x => new { x.IssueId, x.LabelId });
        b.Entity<TeamMember>().HasKey(x => new { x.TeamId, x.UserId });
        b.Entity<IssueFollower>().HasKey(x => new { x.IssueId, x.UserId });
        b.Entity<IssueDependency>().HasKey(x => new { x.PredecessorId, x.SuccessorId });
        b.Entity<IntegrationSetting>().HasKey(x => x.Kind);
        b.Entity<MeetingPiece>().HasKey(x => new { x.MeetingId, x.Seq });
        b.Entity<Ticket>().HasKey(x => x.IssueId);
        b.Entity<SupportLevel>().HasKey(x => new { x.ProjectId, x.Level });
        b.Entity<EscalationContact>().HasKey(x => new { x.ProjectId, x.UserId });
        // Ranks sort byte-wise (architecture.md 8, B1).
        b.Entity<Issue>().Property(x => x.Rank).UseCollation("C");

        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                // Keys are generated in .NET (Guid.NewGuid), never by EF's value generators.
                if (property.ClrType == typeof(Guid)) property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                if (property.ClrType == typeof(JsonObject)) property.SetValueConverter(JsonConverters.Object);
                if (property.ClrType == typeof(JsonObject)) property.SetValueComparer(JsonConverters.ObjectComparer);
                if (property.ClrType == typeof(JsonArray)) property.SetValueConverter(JsonConverters.Array);
                if (property.ClrType == typeof(JsonArray)) property.SetValueComparer(JsonConverters.ArrayComparer);
                if (property.ClrType == typeof(JsonNode)) property.SetValueConverter(JsonConverters.Node);
                if (property.ClrType == typeof(JsonNode)) property.SetValueComparer(JsonConverters.NodeComparer);
            }
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampUpdatedAt();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampUpdatedAt();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampUpdatedAt()
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Modified) continue;
            var updated = entry.Metadata.FindProperty("UpdatedAt");
            if (updated is null) continue;
            var prop = entry.Property("UpdatedAt");
            if (!prop.IsModified) prop.CurrentValue = now;
        }
    }

    /// <summary>
    /// A request that cannot get a pooled connection in this time is told the server is busy
    /// (503 with Retry-After, <see cref="Http.RequestIdMiddleware"/>). Longer than this people
    /// do not wait.
    /// </summary>
    public const int PoolWaitSeconds = 10;

    /// <summary>Begin the request's transaction unless one is already open.</summary>
    public async Task<IDbContextTransaction> EnsureTransactionAsync()
    {
        return Database.CurrentTransaction ?? await Database.BeginTransactionAsync();
    }

    /// <summary>
    /// Save and commit what was done so far and give the connection back to the pool (the
    /// Python release's <c>db.commit()</c> in the middle of a request). Called before anything
    /// slow that needs no database: hashing a password, waiting for a file to arrive. Later
    /// statements each run on their own until <see cref="EnsureTransactionAsync"/> begins the
    /// next transaction; the unit-of-work filter commits whichever is open at the end.
    /// </summary>
    public async Task ReleaseAsync()
    {
        await SaveChangesAsync();
        if (Database.CurrentTransaction is { } transaction)
        {
            await transaction.CommitAsync();
            await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// True when every pooled connection stayed busy for the whole wait: the server has more
    /// work than it can do, which is not a fault.
    /// </summary>
    public static bool IsPoolExhausted(Exception? error)
    {
        for (var depth = 0; error is not null && depth < 8; error = error.InnerException, depth++)
        {
            if (error is NpgsqlException { InnerException: TimeoutException } &&
                error.Message.StartsWith("The connection pool has been exhausted", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static string ConnectionString(
        Settings settings, string user, string password, int maxPool, string application = "planwise", int waitSeconds = 5)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = settings.PostgresHost,
            Port = settings.PostgresPort,
            Database = settings.PostgresDb,
            Username = user,
            Password = password,
            // The wait for a free pooled connection (and for a new connection to open).
            Timeout = waitSeconds,
            MaxPoolSize = maxPool,
            MinPoolSize = 0,
            ConnectionIdleLifetime = 300,
            ApplicationName = application,
            // Postgres keeps the session time zone UTC; local dates are worked out in .NET.
            Timezone = "UTC",
        };
        return builder.ConnectionString;
    }

    public static void Configure(DbContextOptionsBuilder options, string connectionString)
    {
        options.UseNpgsql(connectionString, npgsql => npgsql.CommandTimeout(30))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.TrackAll)
            .EnableThreadSafetyChecks(false)
            // These three only repeat, with a stack trace each, a failure that is thrown to the
            // caller anyway: the request middleware and the job runner log it once, and a
            // request refused for want of a free connection is one warning line, not three errors.
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.ConnectionError,
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.QueryIterationFailed,
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.SaveChangesFailed));
    }
}

/// <summary>
/// Counts the database connections the API's requests hold at this moment. Every context
/// takes its connection from the pool when it opens one and gives it back when it closes it,
/// so this is the number of pooled connections in use. The tests use it to check that none
/// is held while a password is hashed, a file arrives or an answer is written.
/// </summary>
public sealed class ConnectionGauge : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
{
    private int _inUse;
    private int _peak;

    /// <summary>Connections held right now.</summary>
    public int InUse => Volatile.Read(ref _inUse);

    /// <summary>The most held at one moment since the process started.</summary>
    public int Peak => Volatile.Read(ref _peak);

    private void Taken()
    {
        var now = Interlocked.Increment(ref _inUse);
        int seen;
        while (now > (seen = Volatile.Read(ref _peak)) && Interlocked.CompareExchange(ref _peak, now, seen) != seen) { }
    }

    private void GivenBack() => Interlocked.Decrement(ref _inUse);

    public override void ConnectionOpened(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData) => Taken();

    public override Task ConnectionOpenedAsync(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Taken();
        return Task.CompletedTask;
    }

    public override void ConnectionClosed(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData) => GivenBack();

    public override Task ConnectionClosedAsync(System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData)
    {
        GivenBack();
        return Task.CompletedTask;
    }
}

internal static class DatabaseDefaults
{
    /// <summary>
    /// Year 1 and year 9999 are ordinary dates to the Python release. Left alone, the driver stores
    /// the first and last day .NET knows as "-infinity" and "infinity", which SQL date arithmetic
    /// refuses and which read differently from every other client of the database.
    /// </summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Apply() => AppContext.SetSwitch("Npgsql.DisableDateTimeInfinityConversions", true);
}

internal static class JsonConverters
{
    public static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<JsonObject, string> Object =
        new(v => v.ToJsonString(null), s => (JsonObject)JsonNode.Parse(s, null, default)!);

    public static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<JsonArray, string> Array =
        new(v => v.ToJsonString(null), s => (JsonArray)JsonNode.Parse(s, null, default)!);

    public static readonly Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<JsonNode, string> Node =
        new(v => v.ToJsonString(null), s => JsonNode.Parse(s, null, default)!);

    public static readonly ValueComparer<JsonObject> ObjectComparer = new(
        (a, b) => JsonNode.DeepEquals(a, b),
        v => v == null ? 0 : v.ToJsonString(null).GetHashCode(),
        v => (JsonObject)v.DeepClone());

    public static readonly ValueComparer<JsonArray> ArrayComparer = new(
        (a, b) => JsonNode.DeepEquals(a, b),
        v => v == null ? 0 : v.ToJsonString(null).GetHashCode(),
        v => (JsonArray)v.DeepClone());

    public static readonly ValueComparer<JsonNode> NodeComparer = new(
        (a, b) => JsonNode.DeepEquals(a, b),
        v => v == null ? 0 : v.ToJsonString(null).GetHashCode(),
        v => v.DeepClone());
}
