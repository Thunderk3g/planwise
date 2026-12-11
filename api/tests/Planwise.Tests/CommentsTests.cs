// EF calls here are test arrangement; cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planwise.Data;
using Planwise.Tests.Support;

namespace Planwise.Tests;

/// <summary>Comments, mentions and internal notes (test_comments.py, docs/ticketing.md).</summary>
public class CommentsTests(TestEnv env) : ApiTest(env)
{
    private Task<Api> As(User user) => Env.SignInDirect(Client(), user);

    private sealed record World(User Lead, User Asha, User Bikash, User Outsider, Api AshaApi, JsonNode Issue)
    {
        public string Key => (string)Issue["key"]!;
    }

    private async Task<World> Setup()
    {
        var lead = await MakeUser("lead@example.com", "Lena");
        var asha = await MakeUser("asha@example.com", "Asha");
        var bikash = await MakeUser("bikash@example.com", "Bikash");
        var outsider = await MakeUser("out@example.com", "Out");
        await MakeProject("MKT", new Dictionary<User, string> { [lead] = "admin", [asha] = "member", [bikash] = "member" });
        var ashaApi = await As(asha);
        var issue = await ashaApi.Post("/projects/MKT/issues", new { title = "Flyer", assignee_id = bikash.Id }).Ok(HttpStatusCode.Created);
        return new World(lead, asha, bikash, outsider, ashaApi, issue);
    }

    private async Task ClearNotifications()
    {
        await using var db = Env.Db();
        await db.Notifications.ExecuteDeleteAsync();
    }

    private async Task<HashSet<(Guid, string)>> Notified()
    {
        await using var db = Env.Db();
        return (await db.Notifications.Select(n => new { n.UserId, n.Kind }).ToListAsync()).Select(n => (n.UserId, n.Kind)).ToHashSet();
    }

    [Fact]
    public async Task CommentsNotifyThePeopleInvolvedAndMentions()
    {
        var w = await Setup();
        await ClearNotifications();
        var comment = await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = $"Can you check, @[Lena](user:{w.Lead.Id})?" }).Ok(HttpStatusCode.Created);
        Assert.Contains("@Lena", (string)comment["body_html"]!);
        Assert.True((bool)comment["can_edit"]! && (bool)comment["can_delete"]!);
        Assert.False((bool)comment["is_internal"]!);
        Assert.Equal([(w.Lead.Id, "mentioned"), (w.Bikash.Id, "commented")], await Notified()); // never the author

        // A later comment by Bikash notifies Asha (reporter and earlier commenter).
        await ClearNotifications();
        await (await As(w.Bikash)).Post($"/issues/{w.Key}/comments", new { body_md = "Done" }).Expect(HttpStatusCode.Created);
        Assert.Equal([(w.Asha.Id, "commented")], await Notified());
        var history = (JsonArray)await w.AshaApi.Get($"/issues/{w.Key}/history").Ok();
        Assert.Equal(2, history.Count(e => (string?)e!["kind"] == "comment_added"));
    }

    [Fact]
    public async Task OnlyMembersCanBeMentioned()
    {
        var w = await Setup();
        await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = $"@[Out](user:{w.Outsider.Id})" }).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task AuthorsEditTheirOwnAndAdminsDeleteAny()
    {
        var w = await Setup();
        var comment = await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = "First" }).Ok(HttpStatusCode.Created);
        var id = (string)comment["id"]!;
        var bikash = await As(w.Bikash);
        await bikash.Patch($"/comments/{id}", new { body_md = "Hijack" }).Expect(HttpStatusCode.Forbidden);
        await bikash.Delete($"/comments/{id}").Expect(HttpStatusCode.Forbidden);
        var edited = await w.AshaApi.Patch($"/comments/{id}", new { body_md = "First, fixed" }).Ok();
        Assert.NotNull(edited["edited_at"]);
        Assert.Equal("First, fixed", (string?)edited["body_md"]);
        await (await As(w.Lead)).Delete($"/comments/{id}").Expect(HttpStatusCode.OK);
        var listed = (JsonArray)await w.AshaApi.Get($"/issues/{w.Key}/comments").Ok();
        Assert.NotNull(listed[0]!["deleted_at"]);
        Assert.Null(listed[0]!["body_md"]);
        Assert.Equal("Lena", (string?)listed[0]!["deleted_by"]!["display_name"]);
        await w.AshaApi.Patch($"/comments/{id}", new { body_md = "again" }).Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task EmptyCommentsAreRefused()
    {
        var w = await Setup();
        await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = "  \n " }).Expect(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task InternalNotesAreMarkedAndCannotBeMadePublicByEditing()
    {
        var w = await Setup();
        var note = await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = "Customer is VIP", is_internal = true }).Ok(HttpStatusCode.Created);
        Assert.True((bool)note["is_internal"]!);
        var edited = await w.AshaApi.Send(HttpMethod.Patch, $"/comments/{note["id"]}", new { body_md = "Still internal", is_internal = false }).Ok();
        Assert.True((bool)edited["is_internal"]!);
        var listed = (JsonArray)await (await As(w.Lead)).Get($"/issues/{w.Key}/comments").Ok();
        Assert.True((bool)listed.Single()!["is_internal"]!);
    }

    [Fact]
    public async Task ViewersCannotPostInternalNotes()
    {
        var w = await Setup();
        var viewer = await MakeUser("viewer@example.com");
        await using (var db = Env.Db())
        {
            var project = await db.Projects.SingleAsync(p => p.Key == "MKT");
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = viewer.Id, Role = "viewer" });
            await db.SaveChangesAsync();
        }
        await (await As(viewer)).Post($"/issues/{w.Key}/comments", new { body_md = "x", is_internal = true }).Expect(HttpStatusCode.Forbidden);
    }

    /// <summary>Makes the issue a ticket raised by a requester account (not a project member).</summary>
    private async Task<User> MakeTicket(World w)
    {
        var requester = await MakeUser("req@example.com", "Rita", accountType: "requester");
        await using var db = Env.Db();
        var issue = await db.Issues.SingleAsync(i => i.Id == Guid.Parse((string)w.Issue["id"]!));
        db.Tickets.Add(new Ticket { IssueId = issue.Id, ProjectId = issue.ProjectId, RequesterId = requester.Id });
        await db.SaveChangesAsync();
        return requester;
    }

    [Fact]
    public async Task InternalNotesNeverReachTheRequester()
    {
        var w = await Setup();
        var requester = await MakeTicket(w);
        await ClearNotifications();
        await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = "Internal only", is_internal = true }).Expect(HttpStatusCode.Created);
        Assert.DoesNotContain(await Notified(), n => n.Item1 == requester.Id);
        await using (var db = Env.Db())
        {
            var ticket = await db.Tickets.SingleAsync();
            Assert.Null(ticket.FirstRespondedAt);
            Assert.Equal("agent", ticket.WaitingOn);
        }

        // A public reply meets the first response, waits on the requester and tells them.
        await w.AshaApi.Post($"/issues/{w.Key}/comments", new { body_md = "We're on it" }).Expect(HttpStatusCode.Created);
        Assert.Contains((requester.Id, "ticket_reply"), await Notified());
        await using (var db = Env.Db())
        {
            var ticket = await db.Tickets.SingleAsync();
            Assert.NotNull(ticket.FirstRespondedAt);
            Assert.Equal("requester", ticket.WaitingOn);
        }
    }
}
