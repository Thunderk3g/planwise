using Planwise.Data;

namespace Planwise.Services;

/// <summary>One task in a template: <c>Start</c> is the day offset inside its phase, <c>Days</c> its length.</summary>
public sealed record TaskSpec(string Title, int Start, int Days, double? Estimate = null)
{
    public int Priority { get; init; } = 3;
    public string Type { get; init; } = "task";
    public string Description { get; init; } = "";
    public Guid? AssigneeId { get; init; }
    public List<Guid> LabelIds { get; init; } = [];
    public RecurrenceIn? Recurrence { get; init; }
    /// <summary>Titles of tasks that must finish first.</summary>
    public List<string> After { get; init; } = [];
    public List<string> Subtasks { get; init; } = [];
}

public sealed record ListSpec(string Name, List<TaskSpec> Tasks);

public sealed record PhaseSpec(string Name, int Days, List<ListSpec> Lists)
{
    public Guid? OwnerId { get; init; }
}

public sealed record TemplateSpec(string Name, string Summary, List<PhaseSpec> Phases);

/// <summary>
/// Project templates, kept in code (like the issue templates in Templates.cs), and the builder
/// that turns one into phases, task lists, tasks, sub-tasks and dependencies.
///
/// The demo seed uses the same builder, so a project made from the gallery and a seeded
/// project are built by the same code and go through the same checks.
/// Port of app/project_templates.py.
/// </summary>
public static class ProjectTemplates
{
    private static TaskSpec T(string title, int start, int days, double? estimate = null) => new(title, start, days, estimate);

    /// <summary>The gallery, in display order.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, TemplateSpec>> Ordered = new Dictionary<string, TemplateSpec>
    {
        ["product-launch"] = new TemplateSpec("Product launch", "Plan, build and announce a new product in three phases.",
        [
            new PhaseSpec("Plan", 10,
            [
                new ListSpec("Research",
                [
                    T("Interview five customers", 0, 4, 12) with { Priority = 2 },
                    T("Review competitor pricing", 1, 3, 6),
                    T("Write the launch brief", 4, 3, 8) with { After = ["Interview five customers"] },
                ]),
                new ListSpec("Budget and approvals",
                [
                    T("Draft the launch budget", 6, 3, 6) with { After = ["Write the launch brief"] },
                    T("Get sign-off from finance", 8, 2, 2) with { After = ["Draft the launch budget"] },
                ]),
            ]),
            new PhaseSpec("Build", 15,
            [
                new ListSpec("Content",
                [
                    T("Write the product page", 0, 5, 16) with { Subtasks = ["Headline and summary", "Feature list", "Pricing table"] },
                    T("Record the demo video", 3, 5, 12),
                    T("Prepare the press kit", 6, 4, 8) with { After = ["Write the product page"] },
                ]),
                new ListSpec("Readiness",
                [
                    T("Train the support team", 8, 3, 6),
                    T("Test the sign-up flow", 10, 3, 8) with { Priority = 2, Type = "bug" },
                    T("Final review with the leads", 13, 2, 3) with { After = ["Prepare the press kit"] },
                ]),
            ]),
            new PhaseSpec("Launch", 7,
            [
                new ListSpec("Launch week",
                [
                    T("Send the announcement email", 0, 1, 2) with { Priority = 1 },
                    T("Publish social posts", 0, 3, 4),
                    T("Watch sign-ups and fix problems", 1, 5, 10),
                    T("Write the launch report", 5, 2, 4) with { After = ["Watch sign-ups and fix problems"] },
                ]),
            ]),
        ]),
        ["software-release"] = new TemplateSpec("Software release", "Design, build, test and ship one release.",
        [
            new PhaseSpec("Design", 8,
            [
                new ListSpec("Requirements",
                [
                    T("Collect requirements from the teams", 0, 3, 8),
                    T("Write the specification", 2, 4, 12) with { After = ["Collect requirements from the teams"] },
                    T("Review the specification", 6, 2, 4) with { After = ["Write the specification"] },
                ]),
            ]),
            new PhaseSpec("Build", 14,
            [
                new ListSpec("Backend",
                [
                    T("Build the data model", 0, 4, 16) with { Subtasks = ["Tables and migrations", "Access rules"] },
                    T("Build the API", 3, 7, 28) with { After = ["Build the data model"] },
                ]),
                new ListSpec("Frontend",
                [
                    T("Build the screens", 4, 8, 32),
                    T("Connect the screens to the API", 10, 4, 12) with { After = ["Build the API"] },
                ]),
            ]),
            new PhaseSpec("Test and ship", 8,
            [
                new ListSpec("Testing",
                [
                    T("Run the regression tests", 0, 3, 10),
                    T("Fix the bugs found in testing", 2, 4, 14) with { Priority = 2, Type = "bug" },
                ]),
                new ListSpec("Release",
                [
                    T("Write the release notes", 4, 2, 3),
                    T("Deploy to production", 6, 1, 2) with { Priority = 1, After = ["Fix the bugs found in testing"] },
                    T("Check the release with users", 7, 1, 2) with { After = ["Deploy to production"] },
                ]),
            ]),
        ]),
        ["event"] = new TemplateSpec("Event", "Organise an event: venue, guests, the day itself and the wrap-up.",
        [
            new PhaseSpec("Prepare", 12,
            [
                new ListSpec("Venue and vendors",
                [
                    T("Shortlist three venues", 0, 3, 4),
                    T("Book the venue", 3, 2, 2) with { Priority = 2, After = ["Shortlist three venues"] },
                    T("Book catering and sound", 5, 4, 5) with { After = ["Book the venue"] },
                ]),
                new ListSpec("Guests",
                [
                    T("Prepare the guest list", 1, 3, 3),
                    T("Send the invitations", 5, 2, 3) with { After = ["Prepare the guest list"] },
                    T("Track replies", 7, 5, 2),
                ]),
            ]),
            new PhaseSpec("Event day", 2,
            [
                new ListSpec("On the day",
                [
                    T("Set up the hall", 0, 1, 6) with { Priority = 1 },
                    T("Run the programme", 1, 1, 8) with { Priority = 1, After = ["Set up the hall"] },
                ]),
            ]),
            new PhaseSpec("Wrap up", 5,
            [
                new ListSpec("After the event",
                [
                    T("Pay the vendors", 0, 3, 2),
                    T("Send thank-you notes", 0, 2, 2),
                    T("Share photos and a short report", 2, 3, 4),
                ]),
            ]),
        ]),
        ["onboarding"] = new TemplateSpec("New employee onboarding", "Everything a new colleague needs in the first month.",
        [
            new PhaseSpec("Before day one", 5,
            [
                new ListSpec("Paperwork and equipment",
                [
                    T("Send the offer letter and contract", 0, 1, 1) with { Priority = 2 },
                    T("Order the laptop", 0, 3, 1),
                    T("Create email and Planwise accounts", 3, 1, 1) with { After = ["Order the laptop"] },
                ]),
            ]),
            new PhaseSpec("First week", 5,
            [
                new ListSpec("Welcome",
                [
                    T("Office tour and introductions", 0, 1, 2),
                    T("Set up the laptop", 0, 1, 3),
                    T("Walk through the team's projects", 1, 2, 4),
                    T("Assign a first small task", 3, 2, 2),
                ]),
            ]),
            new PhaseSpec("First month", 20,
            [
                new ListSpec("Settling in",
                [
                    T("Weekly check-in with the lead", 0, 20, 4),
                    T("Finish the required training", 2, 10, 8),
                    T("One-month review", 18, 2, 2) with { After = ["Finish the required training"] },
                ]),
            ]),
        ]),
    }.ToList();

    public static readonly IReadOnlyDictionary<string, TemplateSpec> Templates = Ordered.ToDictionary(kv => kv.Key, kv => kv.Value);

    public static int TemplateLength(TemplateSpec spec) => spec.Phases.Sum(p => p.Days);

    public static List<object> Gallery() =>
        Ordered.Select(kv => (object)new
        {
            key = kv.Key,
            name = kv.Value.Name,
            summary = kv.Value.Summary,
            days = TemplateLength(kv.Value),
            phases = kv.Value.Phases.Select(phase => new
            {
                name = phase.Name,
                days = phase.Days,
                task_lists = phase.Lists.Select(l => l.Name).ToList(),
                task_count = phase.Lists.Sum(l => l.Tasks.Sum(t => 1 + t.Subtasks.Count)),
            }).ToList(),
        }).ToList();

    /// <summary>
    /// Create the spec's phases, lists, tasks, sub-tasks and links in <paramref name="project"/>.
    /// Phases follow one another from <paramref name="start"/>. <paramref name="people"/> (project
    /// members) are given the tasks in turn; without it tasks start unassigned. Returns the tasks by title.
    /// </summary>
    public static async Task<Dictionary<string, Issue>> BuildProjectAsync(
        PlanwiseDb db, Project project, Guid actorId, TemplateSpec spec, DateOnly start, IReadOnlyList<Guid>? people = null)
    {
        var locked = await Workflow.LockProjectAsync(db, project.Id);
        var length = TemplateLength(spec);
        locked.StartDate ??= start;
        var lastDay = start.AddDays(length - 1);
        if (locked.EndDate is null || locked.EndDate < lastDay) locked.EndDate = lastDay;
        var byTitle = new Dictionary<string, Issue>();
        var links = new List<(string Before, string After)>();
        var turn = 0;
        var cursor = start;
        var hasPeople = people is { Count: > 0 };
        for (var number = 0; number < spec.Phases.Count; number++)
        {
            var phaseSpec = spec.Phases[number];
            var phaseEnd = cursor.AddDays(phaseSpec.Days - 1);
            var phase = await Planning.InsertPhaseAsync(
                db, project.Id, phaseSpec.Name,
                ownerId: phaseSpec.OwnerId ?? (hasPeople ? people![number % people.Count] : null),
                startDate: cursor, endDate: phaseEnd);
            foreach (var listSpec in phaseSpec.Lists)
            {
                var taskList = await Planning.InsertTaskListAsync(db, project.Id, listSpec.Name, phase.Id);
                foreach (var task in listSpec.Tasks)
                {
                    var taskStart = cursor.AddDays(task.Start);
                    var taskDue = Min(taskStart.AddDays(task.Days - 1), lastDay);
                    var assignee = task.AssigneeId;
                    if (assignee is null && hasPeople)
                    {
                        assignee = people![turn % people.Count];
                        turn++;
                    }
                    var subtasks = task.Subtasks;
                    var issue = await Issues.InsertIssueAsync(db, locked, actorId, new IssueInput
                    {
                        Title = task.Title,
                        Type = task.Type,
                        Priority = task.Priority,
                        DescriptionMd = task.Description,
                        AssigneeId = assignee,
                        TaskListId = taskList.Id,
                        StartDate = taskStart,
                        DueDate = taskDue,
                        // With sub-tasks, the estimate is split between them.
                        EstimateHours = subtasks.Count > 0 ? null : task.Estimate,
                        LabelIds = [.. task.LabelIds],
                        Recurrence = task.Recurrence,
                    });
                    byTitle[task.Title] = issue;
                    // Whole half hours each; the last sub-task takes what is left, so they add up.
                    double? share = subtasks.Count > 0 && task.Estimate is > 0
                        ? Math.Round(task.Estimate.Value / subtasks.Count * 2, MidpointRounding.ToEven) / 2
                        : null;
                    for (var position = 1; position <= subtasks.Count; position++)
                    {
                        var last = share is not null && position == subtasks.Count;
                        var hours = last ? task.Estimate!.Value - share!.Value * (subtasks.Count - 1) : share;
                        byTitle[subtasks[position - 1]] = await Issues.InsertIssueAsync(db, locked, actorId, new IssueInput
                        {
                            Title = subtasks[position - 1],
                            Priority = task.Priority,
                            AssigneeId = assignee,
                            ParentTaskId = issue.Id,
                            StartDate = taskStart,
                            DueDate = taskDue,
                            EstimateHours = hours,
                        });
                    }
                    links.AddRange(task.After.Select(before => (before, task.Title)));
                }
            }
            cursor = phaseEnd.AddDays(1);
        }
        foreach (var (before, after) in links)
            db.IssueDependencies.Add(new IssueDependency
            {
                ProjectId = project.Id,
                PredecessorId = byTitle[before].Id,
                SuccessorId = byTitle[after].Id,
            });
        await db.SaveChangesAsync();
        return byTitle;
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
