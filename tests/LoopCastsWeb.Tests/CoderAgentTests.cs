using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// A fake GitHub that answers by path (issues, one issue, GraphQL board and mutation, create, comment, close).
public partial class FakeGitHub : HttpMessageHandler
{
    public List<JsonObject> Open { get; } = [];
    public Dictionary<int, JsonObject> Others { get; } = [];   // the roadmap, closed issues
    public List<(int Issue, bool Closed, string Status)> Cards { get; } = [];
    public List<(HttpMethod Method, string Path, string? Body, string? Auth)> Requests { get; } = [];
    public bool Down { get; set; }   // every call answers 403 (rate limit, bad token)

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add((request.Method, path, body, request.Headers.Authorization?.ToString()));
        if (Down) return new(HttpStatusCode.Forbidden);
        var one = IssuePath().Match(path) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
        JsonNode? answer = (request.Method.Method, path) switch
        {
            ("GET", "/repos/massirr/loopcasts-web/issues") => new JsonArray([.. Open.Select(i => i.DeepClone())]),
            ("GET", _) when one > 0 => Open.Concat(Others.Values).FirstOrDefault(i => (int)i["number"]! == one)?.DeepClone(),
            ("POST", "/repos/massirr/loopcasts-web/issues") => new JsonObject { ["number"] = 77, ["html_url"] = "https://github.com/massirr/loopcasts-web/issues/77" },
            ("POST", _) when path.EndsWith("/comments") => new JsonObject { ["id"] = 1 },
            ("PATCH", _) when one > 0 => new JsonObject { ["number"] = one, ["state"] = "closed" },
            ("POST", "/graphql") when body!.Contains("mutation") => JsonNode.Parse("""{"data":{"updateProjectV2ItemFieldValue":{"projectV2Item":{"id":"I"}}}}"""),
            ("POST", "/graphql") => Board(),
            _ => null,
        };
        return answer is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString()) };
    }

    private JsonNode Board() => new JsonObject
    {
        ["data"] = new JsonObject { ["user"] = new JsonObject { ["projectV2"] = new JsonObject
        {
            ["id"] = "P1",
            ["field"] = JsonNode.Parse("""{"id":"F1","options":[{"id":"o1","name":"Todo"},{"id":"o2","name":"In progress"},{"id":"o3","name":"Done"}]}"""),
            ["items"] = new JsonObject
            {
                ["pageInfo"] = new JsonObject { ["hasNextPage"] = false },
                ["nodes"] = new JsonArray([.. Cards.Select(c => (JsonNode)new JsonObject
                {
                    ["id"] = $"I{c.Issue}", ["fieldValueByName"] = new JsonObject { ["name"] = c.Status },
                    ["content"] = new JsonObject { ["number"] = c.Issue, ["state"] = c.Closed ? "CLOSED" : "OPEN",
                        ["repository"] = new JsonObject { ["nameWithOwner"] = "massirr/loopcasts-web" } },
                })]),
            },
        } } },
    };

    public static JsonObject Issue(int n, string title, int daysAgo = 1, string body = "", string state = "open", string? label = null) => new()
    {
        ["number"] = n, ["title"] = title, ["body"] = body, ["state"] = state,
        ["updated_at"] = DateTime.UtcNow.AddDays(-daysAgo).ToString("o"),
        ["html_url"] = $"https://github.com/massirr/loopcasts-web/issues/{n}",
        ["labels"] = label is null ? new JsonArray() : new JsonArray(new JsonObject { ["name"] = label }),
    };

    [GeneratedRegex(@"^/repos/massirr/loopcasts-web/issues/(\d+)$")]
    private static partial Regex IssuePath();
}

/// #106: the Coder agent turns the app's problems into issue proposals and tidies the board, always through Approvals.
public class CoderAgentTests
{
    private const string Token = "fake-github-token";
    private static readonly ClaimsPrincipal Tom = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "tom@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.IT)], "test"));

    /// Four app problems (a failed agent run that already has an issue, 3 locked customer logins, a bug-like ticket, a
    /// failed Stripe sync) and a repo with duplicates, stale issues and a closed issue whose card isn't in Done.
    private static async Task<(ServiceProvider Sp, AppDbContext Db, FakeGitHub GitHub, int Ticket)> SeedAsync(bool token = true)
    {
        var github = new FakeGitHub();
        github.Others[GitHub.Roadmap] = FakeGitHub.Issue(GitHub.Roadmap, "Roadmap", body: "- [ ] #10 newsletter\n- [x] #106 coder\n- [ ] #33");
        github.Open.AddRange([
            FakeGitHub.Issue(20, "Content agent problem", body: CoderAgent.Marker("agent-failed:content")),   // same source
            FakeGitHub.Issue(30, "Add a newsletter"), FakeGitHub.Issue(31, "Add a newsletter!"),               // 31: duplicate
            FakeGitHub.Issue(32, "Export invoices"), FakeGitHub.Issue(33, "Export  invoices"),                 // 33: on the roadmap
            FakeGitHub.Issue(40, "Dark mode", daysAgo: 100),                                                   // stale
            FakeGitHub.Issue(10, "Newsletter footer", daysAgo: 100),                                           // stale, on the roadmap
            FakeGitHub.Issue(50, "Payments", daysAgo: 100, label: "epic"),                                     // stale epic
        ]);
        github.Cards.AddRange([(7, true, "In progress"), (8, true, "Done"), (9, false, "Todo")]);
        var sp = TestDb.Services(github: github, config: new()
        {
            ["GitHub:Repo"] = "massirr/loopcasts-web", ["GitHub:Project"] = "3", ["GitHub:Token"] = token ? Token : null,
        });
        var db = sp.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        db.AgentRuns.Add(new AgentRun { Agent = ContentAgent.Definition.Key, Trigger = "schedule", StartedAt = now.AddHours(-2),
            Status = AgentRunStatus.Failed, Log = "Failed (InvalidOperationException). The details are in the site log." });
        var bug = new Ticket { Email = "ann.peeters@example.com", Name = "Ann Peeters", Subject = "Video player broken", Status = TicketStatus.New,
            CreatedAt = now.AddHours(-1), WaitingSince = now.AddHours(-1),
            Messages = [new() { Author = "Ann Peeters", Body = "Since Monday it shows a white page. Card ends 4242.", At = now }] };
        db.Tickets.AddRange(bug, new Ticket { Email = "bob@example.com", Name = "Bob", Subject = "Can I switch to the yearly plan?",
            Status = TicketStatus.New, CreatedAt = now, WaitingSince = now });
        Audit.Add(db, "system", Finance.SyncAction, "stripe", "failed");
        for (var i = 1; i <= 3; i++) Audit.Add(db, "system", LoopCastsSignInManager.LockoutAction, $"customer-{i}", "locked");
        await db.SaveChangesAsync();
        return (sp, db, github, bug.Id);
    }

    private static Task<AgentRun?> RunAsync(IServiceProvider sp, bool dryRun = false) =>
        sp.GetRequiredService<AgentRunner>().RunOnceAsync(CoderAgent.Definition, dryRun ? AgentRunner.DryRunTrigger : "schedule", dryRun);

    private static Task<List<string>> ProposedAsync(AppDbContext db) =>   // #159: cases for IT with the site's suggestion
        db.Cases.AsNoTracking().OrderBy(c => c.Id).Select(c => c.About).ToListAsync();

    /// #159: the IT agent accepts the suggestion on a case (what Tom approved before): the same checks and GitHub steps.
    private static async Task<Approvals.Outcome> AcceptAsync(IServiceProvider sp, AppDbContext db, string about)
    {
        var s = Cases.Suggested(await db.Cases.AsNoTracking().SingleAsync(c => c.About == about))!.Value;
        return await sp.GetRequiredService<Approvals>().RunNowAsync(s.Type, s.Target, s.Payload, "mcp: agent-it");
    }

    [Fact]   // criteria 1, 6: each signal becomes a user story; no names, e-mails, ticket text or exception messages
    public async Task Problems_AreUserStoriesWithoutPersonalData()
    {
        var (_, db, _, ticket) = await SeedAsync();

        var problems = await CoderAgent.ProblemsAsync(db, DateTime.UtcNow);

        Assert.Equal(["agent-failed:content", "security:high", $"ticket-bug:{ticket}", "stripe-sync:failed"], problems.Select(p => p.Source));
        var text = JsonSerializer.Serialize(problems);
        foreach (var personal in new[] { "Ann", "Peeters", "@", "white page", "4242", "Bob", "customer-1", "site log." })
            Assert.DoesNotContain(personal, text);
        var story = problems[2].Draft;
        Assert.Equal($"Check a problem a customer reported (T-{ticket})", story.Title);
        Assert.Contains("**As** Lotte (support)", story.Body);
        Assert.Contains("### Acceptance criteria", story.Body);
        Assert.Contains($"/Admin/Ticket?id={ticket}", story.Body);
        Assert.EndsWith(CoderAgent.Marker($"ticket-bug:{ticket}"), story.Body);
        Assert.Equal(["user-story", "bug"], story.Labels);
        Assert.Contains("InvalidOperationException", problems[0].Draft.Body);   // the error's type only
    }

    [Theory]
    [InlineData("Video player broken", true)]
    [InlineData("De betaling werkt niet", true)]
    [InlineData("La page ne marche pas", true)]
    [InlineData("I get a 404 on my invoice", true)]
    [InlineData("Can I switch to the yearly plan?", false)]
    [InlineData("How do I debug a workflow?", false)]   // whole words: "debug" isn't "bug"
    public void LooksLikeBug_WholeWordsInThreeLanguages(string text, bool bug) => Assert.Equal(bug, CoderAgent.LooksLikeBug(text));

    [Fact]   // criteria 2, 5: new problems, a card to Done, a duplicate and a stale issue; never roadmap items; 5 a run
    public async Task Run_ProposesProblemsAndBoardFixes_NeverRoadmapItems()
    {
        var (sp, db, github, ticket) = await SeedAsync();

        var run = (await RunAsync(sp))!;

        Assert.Equal(AgentRunStatus.Ok, run.Status);
        Assert.Equal(["github.issue security:high", $"github.issue ticket-bug:{ticket}", "github.issue stripe-sync:failed",
            "github.done 7", "github.close 31"], await ProposedAsync(db));
        Assert.Contains("agent-failed:content: already open as #20.", run.Log);   // the duplicate guard (hidden marker)
        Assert.Contains("More to propose", run.Log);
        Assert.Equal(new CoderAgent.Closing("duplicate", 30),
            JsonSerializer.Deserialize<CoderAgent.Closing>(db.Cases.Single(c => c.About == "github.close 31").Suggestion!));
        Assert.DoesNotContain(github.Requests, r => r.Method == HttpMethod.Patch || r.Path.EndsWith("/issues") && r.Method == HttpMethod.Post
            || r.Body?.Contains("mutation") == true);   // a run only reads GitHub

        await RunAsync(sp);   // the next run: what was asked waits; the one left over comes now; roadmap and epic never
        Assert.Equal("github.close 40", (await ProposedAsync(db)).Last());
        Assert.Equal(6, db.Cases.Count());
        await RunAsync(sp);
        Assert.Equal(6, db.Cases.Count());
    }

    [Fact]   // criteria 3, 7: no token = the public repo is still read, but proposals only go to the run's log
    public async Task Run_WithoutToken_OnlyLogs()
    {
        var (sp, db, github, _) = await SeedAsync(token: false);

        var run = (await RunAsync(sp))!;

        Assert.Empty(db.Proposals);
        Assert.Contains("No GitHub token", run.Log);
        Assert.Contains("Would propose github.issue stripe-sync:failed", run.Log);
        Assert.Contains(github.Requests, r => r.Path == "/repos/massirr/loopcasts-web/issues");
        Assert.All(github.Requests, r => Assert.Null(r.Auth));
        Assert.DoesNotContain(github.Requests, r => r.Path == "/graphql");   // the board needs a token
    }

    [Fact]   // criterion 4: approved = created on GitHub with the token in the header only; the link is in the audit log
    public async Task Approve_CreatesTheIssue_TokenOnlyInTheHeader()
    {
        var (sp, db, github, _) = await SeedAsync();
        await RunAsync(sp);
        var outcome = await AcceptAsync(sp, db, "github.issue stripe-sync:failed");

        Assert.Null(outcome.Error);
        var create = Assert.Single(github.Requests, r => r.Method == HttpMethod.Post && r.Path == "/repos/massirr/loopcasts-web/issues");
        Assert.Equal($"Bearer {Token}", create.Auth);
        Assert.Contains("Fix: the daily Stripe sync fails", create.Body);
        var created = db.AuditEntries.AsNoTracking().Single(a => a.Action == "github.created");
        Assert.Equal(("mcp: agent-it", "https://github.com/massirr/loopcasts-web/issues/77"), (created.Actor, created.Result));
        Assert.DoesNotContain(db.AuditEntries.AsNoTracking().AsEnumerable(), a => $"{a.Target} {a.Result}".Contains(Token));
        Assert.DoesNotContain(db.AgentRuns.AsNoTracking().AsEnumerable(), r => r.Log.Contains(Token));
    }

    [Fact]   // criterion 4: checked again at approval (on GitHub too); Done via the board; the roadmap and e-mails refused
    public async Task Approve_ChecksAgain()
    {
        var (sp, db, github, _) = await SeedAsync();
        await RunAsync(sp);
        var approvals = sp.GetRequiredService<Approvals>();
        github.Open.RemoveAll(i => (int)i["number"]! == 31);
        github.Others[31] = FakeGitHub.Issue(31, "Add a newsletter!", state: "closed");   // someone closed it meanwhile

        await AcceptAsync(sp, db, "github.close 31");
        await AcceptAsync(sp, db, (await ProposedAsync(db)).Single(a => a.StartsWith(CoderAgent.DoneAction)));

        Assert.Equal("Issue #31 is already closed.", db.AuditEntries.AsNoTracking().Single(a => a.Action == "proposal.failed").Result);
        Assert.DoesNotContain(github.Requests, r => r.Method == HttpMethod.Patch);
        Assert.Contains(github.Requests, r => r.Body?.Contains("mutation") == true && r.Body.Contains("I7") && r.Body.Contains("o3"));
        Assert.Equal("issue 7 → Done", db.AuditEntries.AsNoTracking().Single(a => a.Action == "github.moved").Result);

        Assert.Equal("The roadmap is never closed by an agent.", (await approvals.ProposeAsync(CoderAgent.CloseAction, "103",
            """{"Kind":"stale"}""", "old", "agent: Coder agent")).Error);
        var leaky = JsonSerializer.Serialize(new GitHub.Draft("Mail ann@example.com", "body", ["bug"]));
        Assert.Contains("e-mail", (await approvals.ProposeAsync(CoderAgent.IssueAction, "x", leaky, "test", "agent: Coder agent")).Error);
    }

    [Fact]   // criteria 2, 4: a close waits for its reason to hold at approval: stale = untouched since, duplicate = same title
    public async Task Approve_Close_ChecksTheReasonAgain()
    {
        var (sp, db, github, _) = await SeedAsync();
        await RunAsync(sp);
        await RunAsync(sp);   // the second run proposes the stale #40
        var approvals = sp.GetRequiredService<Approvals>();
        github.Open.Single(i => (int)i["number"]! == 40)["updated_at"] = DateTime.UtcNow.ToString("o");   // someone commented

        await AcceptAsync(sp, db, "github.close 40");
        Assert.Equal("Issue #40 changed since the proposal: not closed.", db.AuditEntries.AsNoTracking().Single(a => a.Action == "proposal.failed").Result);

        await AcceptAsync(sp, db, "github.close 31");   // #30 still open, same title
        var close = Assert.Single(github.Requests, r => r.Method == HttpMethod.Patch);
        Assert.Equal("/repos/massirr/loopcasts-web/issues/31", close.Path);
        Assert.Contains("not_planned", close.Body);
        Assert.Contains(github.Requests, r => r.Path.EndsWith("/31/comments") && r.Body!.Contains("duplicate of #30"));
        Assert.Equal("https://github.com/massirr/loopcasts-web/issues/31", db.AuditEntries.AsNoTracking().Single(a => a.Action == "github.closed").Result);
    }

    [Fact]   // criterion 4: the older issue got another title: not a duplicate any more
    public async Task Approve_Close_RefusesWhenTheOlderIssueChanged()
    {
        var (sp, db, github, _) = await SeedAsync();
        await RunAsync(sp);
        github.Open.Single(i => (int)i["number"]! == 30)["title"] = "Newsletter: monthly digest";

        await AcceptAsync(sp, db, "github.close 31");

        Assert.StartsWith("#30 is closed, gone or has another title now", db.AuditEntries.AsNoTracking().Single(a => a.Action == "proposal.failed").Result);
        Assert.DoesNotContain(github.Requests, r => r.Method == HttpMethod.Patch);
    }

    [Fact]   // criteria 2, 3: GitHub down or rate-limited = nothing proposed (no duplicate check without the open issues)
    public async Task Run_GitHubDown_ProposesNothing()
    {
        var (sp, db, github, _) = await SeedAsync();
        github.Down = true;

        var run = (await RunAsync(sp))!;

        Assert.Empty(db.Proposals);
        Assert.Contains("didn't answer: nothing proposed", run.Log);
    }

    [Fact]   // criterion 1: an event that made no problem (a plain question) doesn't spend GitHub's 60 reads an hour
    public async Task EventRun_WithoutProblems_DoesntReadGitHub()
    {
        var github = new FakeGitHub();
        var sp = TestDb.Services(github: github, config: new() { ["GitHub:Repo"] = "massirr/loopcasts-web" });

        var run = (await sp.GetRequiredService<AgentRunner>().RunOnceAsync(CoderAgent.Definition, $"event {CustomerServiceAgent.Event}"))!;

        Assert.Contains("No new problems", run.Log);
        Assert.Empty(github.Requests);
    }

    [Theory]   // criterion 3: GitHub's MCP server answers in its own shape; anything unreadable falls back to the REST API (null)
    [InlineData("""{"issues":[{"number":5,"title":"A","state":"OPEN","updatedAt":"2026-10-01T00:00:00Z","labels":["epic"]},{"number":6,"title":"B","state":"CLOSED","updatedAt":"2026-10-01T00:00:00Z"}]}""", true)]
    [InlineData("""[{"number":"5","title":"A","updated_at":"2026-10-01T00:00:00Z"}]""", false)]   // number as text
    [InlineData("""[{"number":5,"title":"A"}]""", false)]                                         // no date: stale can't be told
    [InlineData("""[{"number":5,"title":"A","updated_at":"2026-10-01T00:00:00Z"},"x"]""", false)]
    [InlineData("""{"total":1}""", false)]
    [InlineData("Found 1 issue.", false)]
    public void ParseIssues_ReadsMcpShapes_RefusesUnknownOnes(string text, bool readable)
    {
        var issues = GitHub.ParseIssues(text);

        if (!readable) { Assert.Null(issues); return; }
        var issue = Assert.Single(issues!);   // the closed one is dropped
        Assert.Equal((5, "A", false, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)), (issue.Number, issue.Title, issue.Closed, issue.UpdatedAt));
        Assert.Equal(["epic"], issue.Labels);
    }

    [Fact]   // criteria 1, 8: it listens to four app events; the security check signals a High finding; it has the Coder room
    public async Task Events_TheCoderListens_AndTheSecurityCheckSignals()
    {
        foreach (var e in new[] { CoderAgent.AgentFailed, CoderAgent.SecurityHigh, CoderAgent.StripeSyncFailed, CustomerServiceAgent.Event })
            Assert.True(CoderAgent.Definition.Trigger.Listens(e), e);
        Assert.Contains(CoderAgent.Definition, AgentRunner.All);
        Assert.Equal((StaffService.IT, "Tom Verhaeghe"), (CoderAgent.Definition.Department, CoderAgent.Definition.Owner));

        var (sp, db, _, _) = await SeedAsync();   // 3 locked customer logins = a High finding
        var signals = new List<string>();
        AgentContext Context(bool dryRun) => new(SecurityAgent.Definition, SecurityAgent.Definition.Instructions, db,
            sp.GetRequiredService<Approvals>(), sp.GetRequiredService<TextPolish>(), sp.GetRequiredService<McpReader>(),
            sp.GetRequiredService<N8nNotifier>(), DateTime.UtcNow) { DryRun = dryRun, OnSignal = signals.Add };

        await SecurityAgent.Definition.Run(Context(dryRun: true));
        Assert.Empty(signals);   // a dry run tells nobody
        await SecurityAgent.Definition.Run(Context(dryRun: false));
        Assert.Equal([CoderAgent.SecurityHigh], signals);
    }
}
