using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Data;
using Planwise.Services;

namespace Planwise.Cli;

/// <summary>
/// Demo data for the planning features: project groups, teams, a flagship project with
/// phases, task lists, sub-tasks, dependencies, bugs, time logs, pages, custom fields, a
/// workflow rule, followers and documents, plus two more projects built from the gallery.
///
/// Called by <see cref="Demo.SeedDemoAsync"/> inside its transaction. Projects are built with
/// the same builder the template gallery uses, then moved forward in time: work that should be
/// over is done, work under way is in progress and has time logged against it.
/// Port of app/demo_plan.py.
/// </summary>
public static class DemoPlan
{
    public static readonly string[] Groups = ["Product", "Marketing", "Operations"];

    public static readonly (string Name, string Description, string[] Emails)[] Teams =
    [
        ("Product team", "Designers and developers.",
            ["asha@example.com", "bikash@example.com", "deepa@example.com", "esha@example.com"]),
        ("Operations team", "Office, purchasing and IT.", ["chandra@example.com", "firoz@example.com"]),
    ];

    private static TaskSpec T(string title, int start, int days, double? estimate = null) => new(title, start, days, estimate);

    public static readonly TemplateSpec Flagship = new("Mobile app launch", "Design, build and launch the customer mobile app.",
    [
        new PhaseSpec("Discovery and design", 14,
        [
            new ListSpec("Research",
            [
                T("Interview ten customers", 0, 5, 20) with { Priority = 2 },
                T("Review three competitor apps", 1, 3, 9),
                T("Agree the feature list", 5, 3, 8) with { After = ["Interview ten customers"] },
                T("Write the product brief", 7, 3, 10) with { After = ["Agree the feature list"] },
                T("Budget sign-off", 10, 2, 3) with { After = ["Write the product brief"] },
            ]),
            new ListSpec("Design",
            [
                T("Sketch the main screens", 7, 3, 18) with
                {
                    Subtasks = ["Home screen", "Policy summary screen", "Payment screen"],
                    After = ["Agree the feature list"],
                },
                T("Choose colours and fonts", 8, 2, 6),
                T("Build the clickable prototype", 9, 4, 16) with { After = ["Sketch the main screens"] },
                T("Test the prototype with five users", 12, 2, 8) with { After = ["Build the clickable prototype"] },
            ]),
        ]),
        new PhaseSpec("Build", 21,
        [
            new ListSpec("Backend",
            [
                T("Set up the servers", 0, 3, 12) with { Priority = 2 },
                T("Build sign-in and accounts", 2, 6, 28) with
                {
                    Subtasks = ["Sign-in with phone number", "Password reset", "Profile"],
                    After = ["Set up the servers"],
                },
                T("Build the policy API", 7, 7, 30) with { After = ["Build sign-in and accounts"] },
                T("Connect the payment gateway", 10, 6, 24) with { Priority = 2 },
                T("Send SMS and email alerts", 14, 4, 12),
            ]),
            new ListSpec("Mobile app",
            [
                T("Set up the app project", 1, 2, 6),
                T("Build the home and policy screens", 3, 8, 36) with
                {
                    Subtasks = ["Home screen layout", "Policy list", "Policy detail"],
                    After = ["Set up the app project"],
                },
                T("Build the payment screens", 11, 6, 24) with { After = ["Connect the payment gateway"] },
                T("Add Nepali and Hindi text", 12, 5, 14),
                T("Sign-in button does nothing on small phones", 8, 3, 4) with { Type = "bug", Priority = 1 },
                T("App closes when a large photo is uploaded", 9, 5, 6) with { Type = "bug", Priority = 2 },
                T("Amounts show the wrong currency symbol", 5, 2, 2) with { Type = "bug" },
                T("Policy list scrolls slowly", 13, 4, 5) with { Type = "bug", Priority = 4 },
            ]),
        ]),
        new PhaseSpec("Test and launch", 12,
        [
            new ListSpec("Testing",
            [
                T("Write the test plan", 0, 2, 6),
                T("Test on ten phone models", 2, 4, 20) with { After = ["Write the test plan"] },
                T("Security review", 2, 4, 16) with { Priority = 2 },
                T("Fix problems found in testing", 5, 4, 24) with
                {
                    Type = "bug",
                    Priority = 2,
                    After = ["Test on ten phone models"],
                },
            ]),
            new ListSpec("Launch",
            [
                T("Prepare the app store pages", 4, 3, 8),
                T("Train the call centre", 6, 3, 10),
                T("Submit the app for review", 8, 2, 3) with
                {
                    Priority = 1,
                    After = ["Fix problems found in testing", "Prepare the app store pages"],
                },
                T("Announce the launch", 10, 1, 4) with { After = ["Submit the app for review"] },
                T("Launch-week support rota", 10, 2, 6),
            ]),
        ]),
    ]);

    /// <summary>Work that is late on purpose, so the dashboards have something to point at.</summary>
    public static readonly string[] Late = ["Test the prototype with five users", "Amounts show the wrong currency symbol"];

    public static readonly (string Title, string Body)[] Pages =
    [
        ("Launch plan",
            "## Goal\n\nLaunch the customer mobile app before the new year.\n\n" +
            "## What is in the first release\n\n" +
            "- Sign in with a phone number\n- See policies and due dates\n- Pay a premium\n\n" +
            "## What waits for later\n\n- Claims\n- Chat with an advisor\n\n" +
            "## Who decides\n\nAsha owns the plan. Changes to the feature list go through her."),
        ("Kick-off meeting notes",
            "**Present:** Sita, Asha, Bikash, Chandra, Deepa, Esha\n\n" +
            "1. Three phases: design, build, test and launch.\n" +
            "2. Everyone logs time against tasks each day.\n" +
            "3. Bugs are filed as bugs so they show on the Bugs tab.\n\n" +
            "**Next meeting:** Monday, 10:00."),
        ("Release checklist",
            "- [ ] All high-priority bugs closed\n- [ ] Security review signed\n" +
            "- [ ] App store pages approved\n- [ ] Call centre trained\n- [ ] Rollback plan agreed"),
    ];

    public static readonly (string Task, string Filename, string Body)[] Documents =
    [
        ("Write the product brief", "product-brief.txt", "Product brief\n\nGoal, audience and scope."),
        ("Agree the feature list", "feature-list.csv", "feature,release\nSign in,1\nPay premium,1\n"),
        ("Write the test plan", "test-plan.txt", "Test plan\n\nPhones, cases and who signs off."),
    ];

    private static readonly decimal[] Sittings = [2m, 2.5m, 3m, 4m, 1.5m];
    private static readonly int[] Fourteen = [.. Enumerable.Range(0, 14)];
    private static readonly string[] Notes = ["", "", "Worked with the team", "Review and fixes", "First pass"];
    private static readonly decimal[] Estimates = [2m, 4m, 6m, 8m];

    /// <summary>A stable choice: the same seed always picks the same option (Python's _pick).</summary>
    internal static T Pick<T>(string seed, IReadOnlyList<T> options)
    {
        var digest = new BigInteger(SHA256.HashData(Encoding.UTF8.GetBytes(seed)), isUnsigned: true, isBigEndian: true);
        return options[(int)(digest % options.Count)];
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    /// <summary>A local wall-clock time on <paramref name="day"/>, as UTC.</summary>
    internal static DateTime LocalUtc(Settings settings, DateOnly day, int hour, int minute) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, minute)), settings.TimeZone);

    /// <summary>The project's statuses by category (the last one of a category wins, as in Python).</summary>
    private static async Task<Dictionary<string, Status>> StatusesAsync(PlanwiseDb db, Guid projectId)
    {
        var result = new Dictionary<string, Status>();
        foreach (var status in await db.Statuses.Where(s => s.ProjectId == projectId).ToListAsync())
            result[status.Category] = status;
        return result;
    }

    private static void SetStatus(PlanwiseDb db, Issue issue, IReadOnlyDictionary<Guid, Status> byId, Status status, Guid? who)
    {
        if (!byId.TryGetValue(issue.StatusId, out var old) || old.Id == status.Id) return;
        Issues.Event(db, issue, who, "field_changed", "status",
            new JsonObject { ["id"] = old.Id.ToString(), ["name"] = old.Name },
            new JsonObject { ["id"] = status.Id.ToString(), ["name"] = status.Name });
        issue.StatusId = status.Id;
    }

    /// <summary>Move a freshly built project to where it would be today, and log the time spent.</summary>
    public static async Task AdvanceAsync(PlanwiseDb db, Settings settings, Project project, DateOnly today, Guid approver, IEnumerable<string>? late = null)
    {
        var lateTitles = (late ?? []).ToHashSet();
        var byCategory = await StatusesAsync(db, project.Id);
        var byId = await db.Statuses.Where(s => s.ProjectId == project.Id).ToDictionaryAsync(s => s.Id);
        var issues = await db.Issues.Where(i => i.ProjectId == project.Id).OrderBy(i => i.Number).ToListAsync();
        var byIssueId = issues.ToDictionary(i => i.Id);
        var children = new Dictionary<Guid, List<Issue>>();
        foreach (var issue in issues)
        {
            if (issue.ParentTaskId is not { } parentId) continue;
            if (!children.TryGetValue(parentId, out var list)) children[parentId] = list = [];
            list.Add(issue);
        }
        var busy = new Dictionary<(Guid, DateOnly), decimal>();
        foreach (var issue in issues)
        {
            if (issue.StartDate is not { } start || issue.DueDate is not { } due) continue;
            var parent = issue.ParentTaskId is { } pid ? byIssueId.GetValueOrDefault(pid) : null;
            var title = parent?.Title ?? issue.Title;
            string target;
            if (due < today && !lateTitles.Contains(title))
                target = "done";
            else if (start <= today)
            {
                target = "in_progress";
                // A task under way has its first sub-task finished.
                if (parent is not null && children[parent.Id][0].Id == issue.Id) target = "done";
            }
            else
                continue;
            SetStatus(db, issue, byId, byCategory[target], issue.AssigneeId);
            issue.CreatedAt = LocalUtc(settings, Min(start.AddDays(-4), today), 9, 30);
            if (target == "done") issue.ResolvedAt = LocalUtc(settings, Min(due, today), 17, 0);
            if (children.ContainsKey(issue.Id) || issue.AssigneeId is not { } assignee) continue; // time is logged on the sub-tasks
            var budget = (issue.EstimateHours is { } estimate && estimate != 0 ? estimate : 6m) * (target == "done" ? 1.0m : 0.6m);
            for (var day = start; day <= Min(due, today) && budget > 0; day = day.AddDays(1))
            {
                if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                var key = (assignee, day);
                var free = 8m - busy.GetValueOrDefault(key);
                var stamp = $"{issue.Number}{Iso(day)}";
                var hours = Math.Min(Math.Min(Pick(stamp, Sittings), free), budget);
                if (hours < 0.5m) continue;
                busy[key] = busy.GetValueOrDefault(key) + hours;
                budget -= hours;
                var age = today.DayNumber - day.DayNumber;
                var approval = age > 6 ? "approved" : "pending";
                if (age > 6 && Pick("r" + stamp, Fourteen) == 0) approval = "rejected";
                var decided = approval != "pending";
                db.TimeLogs.Add(new TimeLog
                {
                    ProjectId = project.Id,
                    IssueId = issue.Id,
                    UserId = assignee,
                    LogDate = day,
                    Hours = hours,
                    IsBillable = issue.Type != "bug",
                    Note = Pick("n" + stamp, Notes),
                    Approval = approval,
                    DecidedBy = decided ? approver : null,
                    DecidedAt = decided ? DateTime.UtcNow : null,
                });
            }
        }
        await db.SaveChangesAsync();
    }

    private static async Task<ProjectGroup> GroupAsync(PlanwiseDb db, string name)
    {
        var group = await db.ProjectGroups.FirstOrDefaultAsync(g => g.Name == name);
        if (group is null)
        {
            group = new ProjectGroup { Name = name };
            db.ProjectGroups.Add(group);
            await db.SaveChangesAsync();
        }
        return group;
    }

    private static Task<bool> ExistsAsync(PlanwiseDb db, string key) => db.Projects.AnyAsync(p => p.Key == key);

    /// <summary>Small text files attached to tasks, so the Documents tab has something to list.</summary>
    private static async Task DocumentsAsync(PlanwiseDb db, Settings settings, Project project, Dictionary<string, Issue> tasks)
    {
        foreach (var (title, filename, body) in Documents)
        {
            var issue = tasks[title];
            var data = Encoding.UTF8.GetBytes(body);
            var attachmentId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            var storageKey = $"{now:yyyy}/{now:MM}/{attachmentId}";
            try
            {
                var path = Path.Combine(Attachments.StorageRoot(settings), storageKey);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // no writable attachment store here: skip the documents
            }
            db.Attachments.Add(new Attachment
            {
                Id = attachmentId,
                ProjectId = project.Id,
                IssueId = issue.Id,
                State = "attached",
                UploadedBy = issue.AssigneeId ?? issue.ReporterId,
                Filename = filename,
                StorageKey = storageKey,
                MimeType = filename.EndsWith(".csv", StringComparison.Ordinal) ? "text/csv" : "text/plain",
                SizeBytes = data.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(data)),
                CreatedAt = now,
            });
        }
    }

    private static async Task<int> FlagshipAsync(PlanwiseDb db, Settings settings, Dictionary<string, User> users, DateOnly today, ProjectGroup group)
    {
        var admin = users["demo-admin@example.com"];
        var asha = users["asha@example.com"];
        var start = today.AddDays(-24);
        var project = await Projects.CreateProjectAsync(db, admin.Id, "APP", "Mobile app launch",
            "Design, build and launch the customer mobile app. Three phases, six task lists.",
            ownerId: asha.Id, groupId: group.Id, startDate: start, templateKey: null);
        var people = new[]
        {
            "demo-admin@example.com", "asha@example.com", "bikash@example.com",
            "chandra@example.com", "deepa@example.com", "esha@example.com",
        }.Select(email => users[email].Id).ToList();
        await Projects.AddMembersAsync(db, project.Id, people, "member");
        await Projects.AddMembersAsync(db, project.Id, [users["firoz@example.com"].Id], "viewer");
        var tasks = await ProjectTemplates.BuildProjectAsync(db, project, admin.Id, Flagship, start, people);

        // Custom fields, with values on a few tasks.
        var platform = await Extras.InsertFieldAsync(db, project.Id, "Platform", "select", ["Android", "iPhone", "Both"]);
        var cost = await Extras.InsertFieldAsync(db, project.Id, "Cost (NPR)", "number");
        foreach (var (title, where, amount) in new (string, string?, long?)[]
        {
            ("Build the home and policy screens", "Both", null),
            ("Sign-in button does nothing on small phones", "Android", null),
            ("App closes when a large photo is uploaded", "iPhone", null),
            ("Connect the payment gateway", "Both", 250000),
            ("Set up the servers", null, 180000),
        })
        {
            var values = new JsonObject();
            if (where is not null) values[platform.Id.ToString()] = where;
            if (amount is not null) values[cost.Id.ToString()] = amount.Value;
            tasks[title].CustomFields = values;
        }

        foreach (var (name, color) in new[] { ("Customer", "blue"), ("Urgent", "red"), ("Design", "purple") })
            db.Labels.Add(new Label { ProjectId = project.Id, Name = name, Color = color });
        await db.SaveChangesAsync();

        await AdvanceAsync(db, settings, project, today, asha.Id, Late);

        var done = (await StatusesAsync(db, project.Id))["done"];
        await Extras.InsertRuleAsync(db, project.Id, admin.Id, new RuleIn
        {
            Name = "Tell the project owner when a task is done",
            Trigger = "status_changed",
            ToStatusId = done.Id,
            Action = "notify_user",
            ActionUserId = asha.Id,
        });
        await Extras.InsertRuleAsync(db, project.Id, admin.Id, new RuleIn
        {
            Name = "New work is high priority until planned",
            Trigger = "created",
            Action = "set_priority",
            ActionPriority = 2,
            IsActive = false,
        });
        foreach (var (title, body) in Pages)
            await Extras.InsertPageAsync(db, project.Id, asha.Id, title, body);

        var locked = await Workflow.LockProjectAsync(db, project.Id);
        var build = await db.TaskLists.FirstOrDefaultAsync(l => l.ProjectId == project.Id && l.Name == "Backend");
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        await Issues.InsertIssueAsync(db, locked, admin.Id, new IssueInput
        {
            Title = "Weekly status report",
            AssigneeId = admin.Id,
            TaskListId = build?.Id,
            StartDate = monday,
            DueDate = monday.AddDays(4),
            EstimateHours = 2,
            Recurrence = new RecurrenceIn { Unit = "week", Interval = 1, Remaining = null },
            DescriptionMd = "Repeats every week: finishing it creates next week's report.",
        });

        foreach (var title in new[] { "Connect the payment gateway", "Build the policy API", "App closes when a large photo is uploaded" })
            db.IssueFollowers.Add(new IssueFollower { ProjectId = project.Id, IssueId = tasks[title].Id, UserId = admin.Id });
        var gateway = tasks["Connect the payment gateway"];
        var crash = tasks["App closes when a large photo is uploaded"];
        db.Comments.AddRange(
            new Comment
            {
                IssueId = gateway.Id,
                AuthorId = users["bikash@example.com"].Id,
                BodyMd = "The bank sent the test keys. Sandbox payments work from today.",
            },
            new Comment
            {
                IssueId = gateway.Id,
                AuthorId = asha.Id,
                BodyMd = $"@[Sita](user:{admin.Id}) can you confirm the settlement account?",
            },
            new Comment
            {
                IssueId = crash.Id,
                AuthorId = users["deepa@example.com"].Id,
                BodyMd = "Happens with photos above 8 MB. Smaller ones upload fine.",
            });
        foreach (var (issue, actor, kind, status) in new (Issue, User, string, string?)[]
        {
            (gateway, asha, "mentioned", null),
            (tasks["Build the policy API"], users["bikash@example.com"], "status_changed", "In Progress"),
            (tasks["Set up the servers"], users["chandra@example.com"], "status_changed", "Done"),
            (crash, asha, "commented", null),
        })
        {
            var payload = new Dictionary<string, object?>
            {
                ["issue_key"] = Issues.IssueKey(locked, issue),
                ["issue_title"] = issue.Title,
                ["actor_name"] = actor.DisplayName,
            };
            if (status is not null) payload["status"] = status;
            await Notify.SendAsync(db, settings, kind, [admin.Id], actor.Id, project.Id, issue.Id, payload);
        }
        await DocumentsAsync(db, settings, project, tasks);
        await MeetingAsync(db, project, users, today);
        await db.SaveChangesAsync();
        return tasks.Count + 1;
    }

    // ---- the demo meeting (optional Meetings and AI feature) ----------------------------------

    public const string MeetingMinutes =
        "## Discussed\n" +
        "\n" +
        "- **Testing.** Five of the eight test users have finished. Two could not find where to pay a premium; the button sits below the fold on small phones.\n" +
        "- **Payments.** The payment gateway's test account works. The live account needs a signed form from Finance.\n" +
        "- **Launch date.** The store review takes up to a week, so the build has to be sent a week before the launch.\n" +
        "\n" +
        "## Agreed\n" +
        "\n" +
        "- The payment button moves to the top of the policy screen before more testing.\n" +
        "- The launch stays on the planned date as long as the store build goes in on time.\n" +
        "\n" +
        "## Open questions\n" +
        "\n" +
        "- Who signs the payment gateway form if the Finance head is still away?\n";

    public static readonly string[] MeetingHeard =
    [
        "[00:00] नमस्ते सबैलाई, आज launch readiness review गरौं। सुरुमा testing को status।",
        "[00:29] Testing मा आठ जना मध्ये पाँच जनाले सकिसके। दुई जनाले premium तिर्ने button भेट्टाएनन्।",
        "[00:58] त्यो button सानो phone मा तल पर्छ। Policy screen को माथि सार्नुपर्छ, Deepa ले शुक्रबार सम्म गर्छिन्।",
        "[01:27] Payment gateway को test account चल्यो। Live account को लागि Finance बाट form चाहिन्छ, Chandra ले follow up गर्ने।",
        "[01:56] Store review एक हप्ता लाग्न सक्छ। त्यसैले build launch भन्दा एक हप्ता अगाडि पठाउनुपर्छ। Bikash ले release checklist बनाउने।",
        "[02:25] Launch announcement को draft Asha ले अर्को बुधबार सम्म तयार गर्ने। अरू केही छ? छैन भने धन्यवाद।",
    ];

    public sealed record MeetingTask(
        string Title, string Text, string? Owner, string Spoken, int? DueIn, string DueSpoken, string TaskList, short Priority, string Quote);

    public static readonly MeetingTask[] MeetingTasks =
    [
        new("Move the payment button to the top of the policy screen",
            "Two of five test users could not find where to pay. On small phones the button is below the fold.",
            "deepa@example.com", "Deepa", 3, "by Friday", "Mobile app", 2,
            "[00:58] त्यो button सानो phone मा तल पर्छ। Policy screen को माथि सार्नुपर्छ, Deepa ले शुक्रबार सम्म गर्छिन्।"),
        new("Get the payment gateway form signed by Finance",
            "The live payment account needs a signed form. Find out who signs if the Finance head is away.",
            "chandra@example.com", "Chandra", null, "", "Backend", 2,
            "[01:27] Live account को लागि Finance बाट form चाहिन्छ, Chandra ले follow up गर्ने।"),
        new("Write the release checklist for the store build",
            "The store review can take a week, so the build goes in one week before the launch.",
            "bikash@example.com", "Bikash", null, "", "Launch", 3,
            "[01:56] Bikash ले release checklist बनाउने।"),
        new("Draft the launch announcement",
            "",
            "asha@example.com", "Asha", 8, "by next Wednesday", "Launch", 3,
            "[02:25] Launch announcement को draft Asha ले अर्को बुधबार सम्म तयार गर्ने।"),
        new("Finish testing with the last three users",
            "Three of the eight test users have not finished yet.",
            null, "the testing team", null, "", "Testing", 3,
            "[00:29] Testing मा आठ जना मध्ये पाँच जनाले सकिसके।"),
    ];


    /// <summary>
    /// A finished meeting, as the optional Meetings and AI feature leaves it: minutes, the
    /// text of what was said, and proposed tasks waiting for a person. No recording is kept,
    /// and nothing here was sent anywhere: it is demo data.
    /// </summary>
    private static async Task MeetingAsync(PlanwiseDb db, Project project, Dictionary<string, User> users, DateOnly today)
    {
        var asha = users["asha@example.com"];
        asha.AiAccess = true;
        var now = DateTime.UtcNow;
        var heard = string.Join("\n", MeetingHeard);
        var meeting = new Meeting
        {
            ProjectId = project.Id,
            CreatedBy = asha.Id,
            Title = "Launch readiness review",
            HeldOn = today.AddDays(-1),
            Language = "ne-IN",
            MinutesLanguage = "en",
            Source = "recording",
            Status = "ready",
            Stage = "writing",
            ConsentAt = now.AddDays(-1),
            DurationSeconds = 2340,
            SizeBytes = 9_400_000,
            PiecesTotal = 81,
            PiecesDone = 81,
            Summary = "Testing is going well but two users could not find the payment button. The launch " +
                      "date stays, provided the store build goes in a week early.",
            MinutesMd = MeetingMinutes,
            Decisions =
            [
                "Move the payment button to the top of the policy screen.",
                "Keep the launch date; send the store build one week before it.",
            ],
            Transcript = heard,
            TranscriptClean = heard,
            AudioState = "deleted",
            Usage = new JsonObject
            {
                ["speech_calls"] = 81,
                ["speech_seconds"] = 2340,
                ["ai_calls"] = 6,
                ["ai_input_tokens"] = 21400,
                ["ai_output_tokens"] = 5200,
            },
            ProcessedAt = now.AddHours(-20),
        };
        db.Meetings.Add(meeting);
        await db.SaveChangesAsync();
        var lists = await db.TaskLists.Where(l => l.ProjectId == project.Id).ToDictionaryAsync(l => l.Name, l => l.Id);
        for (var position = 0; position < MeetingTasks.Length; position++)
        {
            var task = MeetingTasks[position];
            db.MeetingProposals.Add(new MeetingProposal
            {
                MeetingId = meeting.Id,
                Position = position,
                Title = task.Title,
                Description = task.Text,
                AssigneeId = task.Owner is null ? null : users[task.Owner].Id,
                AssigneeSpoken = task.Spoken,
                DueDate = task.DueIn is { } days ? today.AddDays(days) : null,
                DueSpoken = task.DueSpoken,
                TaskListId = lists.TryGetValue(task.TaskList, out var listId) ? listId : null,
                Priority = task.Priority,
                Quote = task.Quote,
            });
        }
    }

    private static async Task<int> FromGalleryAsync(
        PlanwiseDb db, Settings settings, Dictionary<string, User> users, DateOnly today,
        string key, string name, string description, string template, DateOnly start, string owner,
        ProjectGroup group, string[] members)
    {
        var admin = users["demo-admin@example.com"];
        var project = await Projects.CreateProjectAsync(db, admin.Id, key, name, description,
            ownerId: users[owner].Id, groupId: group.Id, startDate: start, templateKey: template);
        var people = members.Select(email => users[email].Id).ToList();
        await Projects.AddMembersAsync(db, project.Id, people, "member");
        var tasks = await ProjectTemplates.BuildProjectAsync(db, project, admin.Id, ProjectTemplates.Templates[template], start, people);
        await AdvanceAsync(db, settings, project, today, users[owner].Id);
        return tasks.Count;
    }

    /// <summary>Give the two small team projects an owner, a group, dates and one phase.</summary>
    private static async Task PlanExistingAsync(PlanwiseDb db, Dictionary<string, User> users, DateOnly today, Dictionary<string, ProjectGroup> groups)
    {
        foreach (var (key, owner, group, phaseName, listName) in new[]
        {
            ("MKT", "asha@example.com", "Marketing", "Dashain campaign", "Campaign work"),
            ("OPS", "chandra@example.com", "Operations", "This month", "Office requests"),
        })
        {
            var project = await db.Projects.FirstOrDefaultAsync(p => p.Key == key);
            if (project is null || project.GroupId is not null) continue;
            project.OwnerId = users[owner].Id;
            project.GroupId = groups[group].Id;
            project.StartDate = today.AddDays(-12);
            project.EndDate = today.AddDays(18);
            var phase = await Planning.InsertPhaseAsync(db, project.Id, phaseName, users[owner].Id, project.StartDate, project.EndDate);
            var taskList = await Planning.InsertTaskListAsync(db, project.Id, listName, phase.Id);
            foreach (var issue in await db.Issues.Where(i => i.ProjectId == project.Id && i.Type != "epic").ToListAsync())
            {
                issue.TaskListId = taskList.Id;
                if (issue.DueDate is { } due)
                {
                    issue.StartDate = due.AddDays(-3);
                    issue.EstimateHours = Pick(issue.Title, Estimates);
                }
            }
            await db.SaveChangesAsync();
        }
    }

    /// <summary>Groups, teams, the planning upgrade of MKT and OPS, then APP, WEB and EVT if missing. Returns the new items.</summary>
    public static async Task<int> SeedPlanAsync(PlanwiseDb db, Settings settings, Dictionary<string, User> users, DateOnly today)
    {
        var groups = new Dictionary<string, ProjectGroup>();
        foreach (var name in Groups) groups[name] = await GroupAsync(db, name);
        foreach (var (name, description, emails) in Teams)
        {
            if (!await db.Teams.AnyAsync(t => t.Name == name))
                await Extras.InsertTeamAsync(db, name, description, emails.Select(e => users[e].Id));
        }
        await PlanExistingAsync(db, users, today, groups);
        var created = 0;
        if (!await ExistsAsync(db, "APP"))
            created += await FlagshipAsync(db, settings, users, today, groups["Product"]);
        if (!await ExistsAsync(db, "WEB"))
            created += await FromGalleryAsync(db, settings, users, today,
                key: "WEB",
                name: "Website redesign",
                description: "New public website: design, build, test and ship.",
                template: "software-release",
                start: today.AddDays(-13),
                owner: "bikash@example.com",
                group: groups["Product"],
                members: ["bikash@example.com", "deepa@example.com", "esha@example.com"]);
        if (!await ExistsAsync(db, "EVT"))
            created += await FromGalleryAsync(db, settings, users, today,
                key: "EVT",
                name: "Annual partner meet",
                description: "Venue, guests and the day itself.",
                template: "event",
                start: today.AddDays(5),
                owner: "chandra@example.com",
                group: groups["Operations"],
                members: ["chandra@example.com", "firoz@example.com", "asha@example.com"]);
        return created;
    }
}
