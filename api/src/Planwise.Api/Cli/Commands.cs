using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Jobs;
using Planwise.Services;

namespace Planwise.Cli;

/// <summary>
/// Admin command line (app/cli.py), run inside the api container:
///
/// docker compose exec api dotnet Planwise.Api.dll cli invite-admin you@example.com
///     Prints a one-time link (valid 72 hours) to create the first admin account.
///     Also creates the "Planwise feedback" project (architecture.md 1) if it is missing.
///
/// docker compose exec api dotnet Planwise.Api.dll cli create-user EMAIL NAME [--admin] [--requester]
///     Creates an account directly; the password is read from PLANWISE_NEW_PASSWORD.
///     --requester makes a portal-only account (docs/ticketing.md).
///
/// docker compose exec api dotnet Planwise.Api.dll cli seed-demo
///     Development only: demo people, projects and items (password from PLANWISE_NEW_PASSWORD,
///     default "demo password 1"). seed-e2e prepares the end-to-end test accounts, the E2E
///     project and a help desk (DESK); seed-load the accounts for scripts/load-test.sh.
/// </summary>
public static class Commands
{
    public const string FeedbackKey = "FEED";
    public const string E2EPassword = "e2e password 123";

    public static readonly (string Email, string Name, bool Admin, string? Role)[] E2EPeople =
    [
        ("e2e-admin@example.com", "Erin Admin", true, null),
        ("e2e-member@example.com", "Manish Member", false, "member"),
        ("e2e-viewer@example.com", "Vina Viewer", false, "viewer"),
        ("e2e-outsider@example.com", "Oscar Outsider", false, null),
    ];

    // The help desk the end-to-end tests use (docs/ticketing.md): a service desk project with one
    // request type, an agent who is a member of it, a portal-only requester, and one old ticket
    // whose SLA targets have passed, so the support overview and the SLA report have data.
    public const string E2EDeskKey = "DESK";
    public const string E2EDeskName = "E2E Help desk";
    public const string E2EDeskIntro = "Ask the E2E help desk about **IT problems**.";
    public const string E2ERequestType = "IT problem";
    public static readonly (string Email, string Name) E2EAgent = ("e2e-agent@example.com", "Arjun Agent");
    public static readonly (string Email, string Name) E2ERequester = ("e2e-requester@example.com", "Rita Requester");
    public const string E2EOldTicket = "Printer on the second floor is offline";

    private const string Usage = """
        usage: Planwise.Api cli {invite-admin,create-user,seed-e2e,seed-load,seed-demo} ...

          invite-admin EMAIL                 print a link to create an admin account
          create-user EMAIL NAME [--admin] [--requester]
                                             create an account (password from PLANWISE_NEW_PASSWORD)
          seed-e2e                           development only: people for the end-to-end tests
          seed-load [PEOPLE]                 development only: people for the load test
          seed-demo                          development or pilot: demo people, projects and items
        """;

    /// <summary>A refusal that ends the command with a message (Python's SystemExit).</summary>
    public sealed class CommandError(string message) : Exception(message);

    private static async Task InTransaction(Settings settings, Func<PlanwiseDb, Task> work)
    {
        await using var db = JobsDb.Create(settings);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await work(db);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public static Task EnsureFeedbackProjectAsync(Settings settings) => InTransaction(settings, async db =>
    {
        if (!await db.Projects.AnyAsync(p => p.Key == FeedbackKey))
        {
            await Projects.CreateProjectAsync(db, null, FeedbackKey, "Planwise feedback",
                "Team leads file their use cases here before rollout and close each one when it " +
                "works in Planwise. Use 'Something's missing' for anything Planwise can't do yet.");
        }
    });

    public static async Task<string> InviteAdminAsync(Settings settings, string email)
    {
        await EnsureFeedbackProjectAsync(settings);
        var link = "";
        await InTransaction(settings, async db =>
        {
            (_, link, _) = await Auth.CreateInviteAsync(db, settings, null, email, makeAdmin: true);
        });
        return link;
    }

    /// <summary>A new account with notification preferences (the user row is saved, the prefs are not yet).</summary>
    internal static async Task<User> AddUserAsync(PlanwiseDb db, string email, string name, string password, bool admin, string accountType = "staff")
    {
        var user = new User
        {
            Email = email.Trim(),
            DisplayName = name.Trim(),
            PasswordHash = Security.HashPassword(password),
            IsAdmin = admin,
            AccountType = accountType,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.NotificationPrefs.Add(new NotificationPref { UserId = user.Id });
        return user;
    }

    public static async Task CreateUserAsync(Settings settings, string email, string name, string password, bool admin, bool requester = false)
    {
        Security.CheckPasswordRules(password, email);
        if (admin && requester) throw new CommandError("A requester account can't be an admin.");
        await InTransaction(settings, async db =>
        {
            if (await Common.FindUserByEmailAsync(db, email) is not null)
                throw new CommandError($"{email} already has an account");
            if (!requester && await Licence.ActiveUsersAsync(db) >= Licence.MaxUsers)
                throw new CommandError($"Planwise is licensed for at most {Licence.MaxUsers} people");
            await AddUserAsync(db, email, name, password, admin, requester ? "requester" : "staff");
        });
    }

    private static async Task<User> E2EPersonAsync(PlanwiseDb db, string email, string name, bool admin = false, string accountType = "staff") =>
        await Common.FindUserByEmailAsync(db, email) ?? await AddUserAsync(db, email, name, E2EPassword, admin, accountType);

    private static async Task SeedE2EDeskAsync(PlanwiseDb db)
    {
        var desk = await db.Projects.FirstOrDefaultAsync(p => p.Key == E2EDeskKey);
        if (desk is null)
        {
            desk = await Projects.CreateProjectAsync(db, null, E2EDeskKey, E2EDeskName);
            desk.ServiceDeskEnabled = true;
            desk.PortalIntro = E2EDeskIntro;
        }
        var agent = await E2EPersonAsync(db, E2EAgent.Email, E2EAgent.Name);
        if (!await db.ProjectMembers.AnyAsync(m => m.ProjectId == desk.Id && m.UserId == agent.Id))
            db.ProjectMembers.Add(new ProjectMember { ProjectId = desk.Id, UserId = agent.Id, Role = "member" });
        var requester = await E2EPersonAsync(db, E2ERequester.Email, E2ERequester.Name, accountType: "requester");
        var type = await db.RequestTypes.FirstOrDefaultAsync(t => t.ProjectId == desk.Id && t.Name == E2ERequestType);
        if (type is null)
        {
            type = new RequestType
            {
                ProjectId = desk.Id,
                Name = E2ERequestType,
                Description = "Laptop, printer, Wi-Fi or email not working.",
                FormHint = "Tell us which device it is and what you see on the screen.",
                DefaultPriority = 3,
                FirstResponseHours = 4,
                ResolutionHours = 24,
                DefaultLevel = "L1",
                Position = 0,
            };
            db.RequestTypes.Add(type);
        }
        await db.SaveChangesAsync();
        if (!await db.Issues.AnyAsync(i => i.ProjectId == desk.Id && i.Title == E2EOldTicket))
        {
            var raised = DateTime.UtcNow.AddDays(-3);
            var project = await Workflow.LockProjectAsync(db, desk.Id);
            var issue = await Issues.InsertIssueAsync(db, project, requester.Id, new IssueInput
            {
                Title = E2EOldTicket,
                DescriptionMd = "Nothing prints since this morning. The screen says offline.",
                Type = "task",
                Priority = type.DefaultPriority,
                ReporterId = requester.Id,
            });
            issue.CreatedAt = raised;
            issue.UpdatedAt = raised;
            await Tickets.AddTicketAsync(db, project, issue, type, requester.Id, raised);
        }
    }

    /// <summary>
    /// Development and CI only: fixed people, an E2E project and a help desk for the Playwright tests.
    /// </summary>
    public static Task SeedE2EAsync(Settings settings) => InTransaction(settings, async db =>
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == "E2E")
            ?? await Projects.CreateProjectAsync(db, null, "E2E", "E2E Team");
        foreach (var (email, name, admin, role) in E2EPeople)
        {
            var user = await E2EPersonAsync(db, email, name, admin);
            if (role is not null && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == project.Id && m.UserId == user.Id))
                db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = role });
            await db.SaveChangesAsync();
        }
        await SeedE2EDeskAsync(db);
    });

    /// <summary>Development and CI only: one account per simulated person for scripts/load-test.sh.</summary>
    public static async Task SeedLoadAsync(Settings settings, int people = 30)
    {
        await SeedE2EAsync(settings);
        await InTransaction(settings, async db =>
        {
            var project = await db.Projects.FirstAsync(p => p.Key == "E2E");
            for (var number = 1; number <= people; number++)
            {
                var email = $"load-{number:00}@example.com";
                if (await Common.FindUserByEmailAsync(db, email) is not null) continue;
                var user = await AddUserAsync(db, email, $"Load Tester {number:00}", E2EPassword, false);
                db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = "member" });
                await db.SaveChangesAsync();
            }
        });
    }

    public static Task<int> RunAsync(string[] args) => RunAsync(args, Settings.FromEnvironment(), Console.Out, Console.Error);

    public static async Task<int> RunAsync(string[] args, Settings settings, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            (args.Length == 0 ? error : output).WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        Security.UseFastHashing(settings.FastPasswordHashing && settings.IsTest);
        var command = args[0];
        var rest = args[1..];
        try
        {
            switch (command)
            {
                case "invite-admin" when rest.Length == 1:
                    var link = await InviteAdminAsync(settings, rest[0]);
                    output.WriteLine($"Open this link within 72 hours to create the admin account:\n\n  {link}\n");
                    return 0;
                case "create-user":
                {
                    var positional = rest.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
                    var flags = rest.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToHashSet();
                    if (positional.Length != 2 || flags.Except(["--admin", "--requester"]).Any()) break;
                    var password = Environment.GetEnvironmentVariable("PLANWISE_NEW_PASSWORD") ?? "";
                    if (password.Length == 0)
                    {
                        error.WriteLine("Set PLANWISE_NEW_PASSWORD to the new account's password.");
                        return 2;
                    }
                    await CreateUserAsync(settings, positional[0], positional[1], password,
                        flags.Contains("--admin"), flags.Contains("--requester"));
                    output.WriteLine($"Created {positional[0]}");
                    return 0;
                }
                case "seed-e2e" when rest.Length == 0:
                    if (settings.Env == "production")
                    {
                        error.WriteLine("seed-e2e only runs with PLANWISE_ENV=development.");
                        return 2;
                    }
                    await SeedE2EAsync(settings);
                    output.WriteLine("End-to-end test people, the E2E project and the help desk are ready.");
                    return 0;
                case "seed-load" when rest.Length <= 1:
                {
                    var people = 30;
                    if (rest.Length == 1 && !int.TryParse(rest[0], out people)) break;
                    if (settings.Env == "production")
                    {
                        error.WriteLine("seed-load only runs with PLANWISE_ENV=development.");
                        return 2;
                    }
                    await SeedLoadAsync(settings, people);
                    output.WriteLine($"{people} load test people are ready.");
                    return 0;
                }
                case "seed-demo" when rest.Length == 0:
                    if (settings.Env == "production")
                    {
                        error.WriteLine("seed-demo only runs with PLANWISE_ENV=development.");
                        return 2;
                    }
                    var demoPassword = Environment.GetEnvironmentVariable("PLANWISE_NEW_PASSWORD") is { Length: > 0 } chosen
                        ? chosen
                        : Demo.DefaultPassword;
                    output.WriteLine(await Demo.SeedDemoAsync(settings, demoPassword));
                    return 0;
            }
        }
        catch (CommandError ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
        catch (AppError ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
        error.WriteLine(Usage);
        return 2;
    }
}
