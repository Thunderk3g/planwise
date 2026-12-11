using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Planwise.Authz;
using Planwise.Data;
using Planwise.Http;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>
/// The policy layer: a walk over every mapped route, and the permission matrix generated from the
/// action registry (architecture.md 4.1, G3). Port of tests/test_authz.py, plus requester accounts.
/// </summary>
public partial class AuthzTests(TestEnv env) : ApiTest(env)
{
    private sealed record Route(string Method, string Pattern, ActionDef? Action);

    private List<Route> Routes() =>
        ((IEndpointRouteBuilder)App).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith("/api/v1/", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => m != "HEAD")
                .Select(m => new Route(m, "/" + e.RoutePattern.RawText!.TrimStart('/'), e.Metadata.GetMetadata<ActionMetadata>()?.Action)))
            .ToList();

    private List<Route> ProjectRoutes() => Routes().Where(r => r.Action is { } a && Registry.ProjectResources.Contains(a.Resource)).ToList();

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex Placeholder();

    private static string Fill(string pattern, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(pattern, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : Guid.NewGuid().ToString())["/api/v1".Length..];

    private static Task<HttpResponseMessage> Call(Api api, string method, string path) =>
        method is "GET" or "DELETE" ? api.Send(new HttpMethod(method), path) : api.Send(new HttpMethod(method), path, new { });

    [Fact]
    public void EveryRouteDeclaresAnActionOrIsPublic()
    {
        var routes = Routes();
        Assert.NotEmpty(routes);
        var publicPaths = routes.Where(r => r.Action is null).Select(r => r.Pattern).ToHashSet();
        Assert.Equal(SessionMiddleware.PublicPaths.OrderBy(p => p), publicPaths.OrderBy(p => p));
        foreach (var route in routes.Where(r => r.Action is not null))
            Assert.True(Registry.Actions.ContainsKey(route.Action!.Name), route.Action.Name);
    }

    [Fact]
    public void EveryWriteRouteUsesAWriteAction()
    {
        foreach (var route in Routes().Where(r => r.Action is not null))
            Assert.True(route.Action!.Write == (route.Method != "GET"), $"{route.Method} {route.Pattern} uses {route.Action.Name}");
    }

    private sealed record World(Api Outsider, Api Viewer, Api Member, Api Requester, Dictionary<string, string> Values);

    private async Task<World> MakeWorld()
    {
        var outsider = await MakeUser("out@example.com");
        var viewer = await MakeUser("viewer@example.com");
        var member = await MakeUser("member@example.com");
        var requester = await MakeUser("asker@example.com", accountType: "requester");
        var project = await MakeProject("PRJ", new Dictionary<User, string> { [viewer] = "viewer", [member] = "member" });
        var todo = (await Factories.Statuses(Env, project))["To Do"];
        await using var db = Env.Db();
        var issue = new Issue { ProjectId = project.Id, Number = 1, Title = "First", StatusId = todo.Id, ReporterId = member.Id, Rank = "a0" };
        var label = new Label { ProjectId = project.Id, Name = "Urgent" };
        var sprint = new Sprint { ProjectId = project.Id, Name = "Sprint 1" };
        db.AddRange(issue, label, sprint);
        await db.SaveChangesAsync();
        var comment = new Comment { IssueId = issue.Id, AuthorId = member.Id, BodyMd = "hello" };
        db.Add(comment);
        await db.SaveChangesAsync();
        var attachment = new Attachment
        {
            ProjectId = project.Id, IssueId = issue.Id, State = "attached", UploadedBy = member.Id, Filename = "a.txt",
            StorageKey = "missing/a", MimeType = "text/plain", SizeBytes = 1, Sha256 = "x",
        };
        var phase = new Phase { ProjectId = project.Id, Name = "Plan" };
        var taskList = new TaskList { ProjectId = project.Id, Name = "Research" };
        var timeLog = new TimeLog { ProjectId = project.Id, IssueId = issue.Id, UserId = member.Id, LogDate = new DateOnly(2026, 12, 1), Hours = 2 };
        var page = new Page { ProjectId = project.Id, Title = "Notes", BodyMd = "hello" };
        var field = new CustomField { ProjectId = project.Id, Name = "Region" };
        var rule = new WorkflowRule { ProjectId = project.Id, Name = "Tell the lead", Trigger = "created", Action = "set_priority", ActionPriority = 2 };
        var requestType = new RequestType { ProjectId = project.Id, Name = "Access" };
        var meeting = new Meeting
        {
            ProjectId = project.Id, CreatedBy = member.Id, Title = "Weekly sync", HeldOn = new DateOnly(2026, 12, 1),
            Source = "upload", ConsentAt = DateTime.UtcNow,
        };
        var calendarEvent = new CalendarEvent { ProjectId = project.Id, CreatedBy = member.Id, Title = "Launch", OnDate = new DateOnly(2026, 12, 1) };
        db.AddRange(attachment, phase, taskList, timeLog, page, field, rule, requestType, meeting, calendarEvent);
        await db.SaveChangesAsync();
        var values = new Dictionary<string, string>
        {
            ["key"] = "PRJ",
            ["issue_key"] = "PRJ-1",
            ["comment_id"] = comment.Id.ToString(),
            ["attachment_id"] = attachment.Id.ToString(),
            ["status_id"] = todo.Id.ToString(),
            ["label_id"] = label.Id.ToString(),
            ["sprint_id"] = sprint.Id.ToString(),
            ["user_id"] = member.Id.ToString(),
            ["phase_id"] = phase.Id.ToString(),
            ["task_list_id"] = taskList.Id.ToString(),
            ["time_log_id"] = timeLog.Id.ToString(),
            ["page_id"] = page.Id.ToString(),
            ["field_id"] = field.Id.ToString(),
            ["rule_id"] = rule.Id.ToString(),
            ["request_type_id"] = requestType.Id.ToString(),
            ["meeting_id"] = meeting.Id.ToString(),
            ["event_id"] = calendarEvent.Id.ToString(),
            ["seq"] = "0",
        };
        return new World(await SignedIn(outsider), await SignedIn(viewer), await SignedIn(member), await SignedIn(requester), values);
    }

    [Fact]
    public async Task NonMembersGet404OnEveryProjectRoute()
    {
        var world = await MakeWorld();
        var routes = ProjectRoutes();
        Assert.NotEmpty(routes);
        foreach (var (method, pattern, _) in routes)
        {
            var response = await Call(world.Outsider, method, Fill(pattern, world.Values));
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {pattern}: {(int)response.StatusCode}");
            Assert.Equal("not_found", await response.ErrorCode());
        }
    }

    [Fact]
    public async Task ViewersCannotWriteAndMembersCannotAdminister()
    {
        var world = await MakeWorld();
        foreach (var (method, pattern, action) in ProjectRoutes())
        {
            var url = Fill(pattern, world.Values);
            if (action!.Write)
            {
                var response = await Call(world.Viewer, method, url);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"viewer {method} {pattern}: {(int)response.StatusCode}");
            }
            if (action.MinRole == "admin")
            {
                var response = await Call(world.Member, method, url);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"member {method} {pattern}: {(int)response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task ViewersCanRead()
    {
        var world = await MakeWorld();
        foreach (var (method, pattern, action) in ProjectRoutes().Where(r => !r.Action!.Write && r.Action.MinRole == "viewer"))
        {
            var response = await Call(world.Viewer, method, Fill(pattern, world.Values));
            Assert.True(response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound),
                $"{method} {pattern}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task MeetingsAndAiNeedTheCapabilityAsWellAsTheRole()
    {
        // A member, and even a project admin, is refused until a global admin names them.
        var gatedActions = Registry.Actions.Values.Where(a => a.Capability == "ai").ToList();
        Assert.True(gatedActions.Count >= 12, $"{gatedActions.Count} actions need the capability");
        Assert.All(gatedActions, a => Assert.Equal("member", a.MinRole));
        Assert.All(gatedActions, a => Assert.False(a.AllowRequester));
        Assert.All(gatedActions, a => Assert.Contains(a.Resource, Registry.ProjectResources));

        var world = await MakeWorld();
        var lead = await MakeUser("lead@example.com");
        await using (var db = Env.Db())
        {
            var projectId = await db.Projects.Where(p => p.Key == "PRJ").Select(p => p.Id).SingleAsync();
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = lead.Id, Role = "admin" });
            await db.SaveChangesAsync();
        }
        var leadApi = await SignedIn(lead);
        var gated = ProjectRoutes().Where(r => r.Action!.Capability == "ai").ToList();
        Assert.True(gated.Count >= 12, $"{gated.Count} routes need the capability");
        foreach (var (method, pattern, _) in gated)
        {
            var url = Fill(pattern, world.Values);
            foreach (var api in new[] { world.Member, leadApi })
            {
                var response = await Call(api, method, url);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern}: {(int)response.StatusCode}");
            }
        }
        await using (var db = Env.Db())
            await db.Users.Where(u => u.Id == lead.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AiAccess, true));
        await (await SignedIn(lead)).Get("/projects/PRJ/meetings").Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GlobalAdminRoutesRefuseEveryoneElse()
    {
        var world = await MakeWorld();
        foreach (var (method, pattern, _) in Routes().Where(r => r.Action?.Resource == "global_admin"))
        {
            var response = await Call(world.Member, method, Fill(pattern, world.Values));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task RequestersOnlyReachRoutesMarkedForThem()
    {
        var world = await MakeWorld();
        var refused = Routes().Where(r => r.Action is { AllowRequester: false }).ToList();
        Assert.NotEmpty(refused);
        foreach (var (method, pattern, _) in refused)
        {
            var response = await Call(world.Requester, method, Fill(pattern, world.Values));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern}: {(int)response.StatusCode}");
            Assert.Equal("forbidden", await response.ErrorCode());
        }
        // Every portal route is open to requesters.
        Assert.All(Routes().Where(r => r.Action is { } a && Registry.PortalResources.Contains(a.Resource)),
            r => Assert.True(r.Action!.AllowRequester, r.Pattern));
    }

    [Fact]
    public async Task PortalTicketsAreHiddenFromEveryoneButTheirRequester()
    {
        var world = await MakeWorld();
        // PRJ-1 is an ordinary issue, not anyone's ticket: no portal route reveals it.
        foreach (var (method, pattern, _) in Routes().Where(r => r.Action?.Resource == "portal_ticket"))
        {
            foreach (var api in new[] { world.Member, world.Requester })
            {
                var response = await Call(api, method, Fill(pattern, world.Values));
                Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {pattern}: {(int)response.StatusCode}");
            }
        }
        // The desk is not enabled, so its portal routes are not found either.
        foreach (var (method, pattern, _) in Routes().Where(r => r.Action?.Resource == "portal_desk"))
        {
            var response = await Call(world.Requester, method, Fill(pattern, world.Values));
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {pattern}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task ArchivedProjectsRefuseWritesButCanBeUnarchived()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        await MakeProject("ARC");
        var api = await SignedIn(admin);
        await api.Post("/projects/ARC/archive").Ok();
        var response = await api.Patch("/projects/ARC", new { name = "Renamed" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("project_archived", await response.ErrorCode());
        await api.Get("/projects/ARC").Ok();
        await api.Post("/projects/ARC/unarchive").Ok();
        await api.Patch("/projects/ARC", new { name = "Renamed" }).Ok();
    }

    [Fact]
    public async Task GlobalAdminsSeeEveryProject()
    {
        var admin = await MakeUser("admin@example.com", isAdmin: true);
        var member = await MakeUser("m@example.com");
        await MakeProject("ONE", new Dictionary<User, string> { [member] = "member" });
        await MakeProject("TWO");
        var all = await (await SignedIn(admin)).Get("/projects").Ok();
        Assert.Equal(["ONE", "TWO"], all.AsArray().Select(p => p!["key"]!.GetValue<string>()).Order());
        var mine = await (await SignedIn(member)).Get("/projects").Ok();
        Assert.Equal(["ONE"], mine.AsArray().Select(p => p!["key"]!.GetValue<string>()));
    }

    [Fact]
    public async Task TheApiDescriptionIsServedInDevelopmentOnly()
    {
        var signedIn = await SignedIn(await MakeUser("dev@example.com"));
        Assert.Equal(HttpStatusCode.NotFound, (await signedIn.Get("/openapi.json")).StatusCode);
        var dev = AppWith(new Dictionary<string, string?> { ["PLANWISE_ENV"] = "development" });
        var document = await Client(dev).Get("/openapi.json").Ok();
        Assert.NotNull(document["paths"]!["/api/v1/portal/tickets"]);
    }
}
