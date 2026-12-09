using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace LoopCastsWeb.Tests;

/// #104: agents live in the app as code. Schedule, runs, no overlap, allowed actions, pause, AI fallback, MCP reads,
/// and the first agent (Content).
public class AgentRuntimeTests
{
    private static ClaimsPrincipal Staff(string email, params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, email), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    private static readonly ClaimsPrincipal Marieke = Staff("marieke@loopcasts.example", StaffService.Admin);
    private static readonly ClaimsPrincipal Pieter = Staff("pieter@loopcasts.example", StaffService.Content);
    private static readonly ClaimsPrincipal Lotte = Staff("lotte@loopcasts.example", StaffService.Support);

    private static AgentDef TestAgent(Func<AgentContext, Task> run, string[]? actions = null) =>
        new("test", "Test agent", StaffService.Content, "Pieter Claes", "Be short.", new(DailyAt: new TimeOnly(8, 0)),
            actions ?? ["course.publish"], run);

    private static (ServiceProvider Sp, AppDbContext Db, AgentRunner Runner) Setup(
        Dictionary<string, string?>? config = null, HttpMessageHandler? claude = null)
    {
        var sp = TestDb.Services(config: config, claude: claude);
        return (sp, sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<AgentRunner>());
    }

    private static List<string> AuditActions(AppDbContext db) =>
        db.AuditEntries.AsNoTracking().OrderBy(a => a.Id).Select(a => a.Action).ToList();

    // ---- criterion 1 + 9: schedule ----
    [Fact]
    public void Schedule_DailyAtBrusselsTime()
    {
        var at = new TimeOnly(8, 0);
        var winter = new DateTime(2026, 12, 2, 6, 30, 0, DateTimeKind.Utc);   // 07:30 in Brussels (UTC+1)

        Assert.Equal(new DateTime(2026, 12, 1, 7, 0, 0), Schedule.LastSlotUtc(at, winter));
        Assert.Equal(new DateTime(2026, 12, 2, 7, 0, 0), Schedule.NextSlotUtc(at, winter));
        Assert.False(Schedule.Due(at, new DateTime(2026, 12, 1, 7, 0, 30), winter));            // yesterday's run done, today not yet
        Assert.True(Schedule.Due(at, new DateTime(2026, 12, 1, 7, 0, 30), winter.AddHours(1)));  // 08:30: due
        Assert.True(Schedule.Due(at, null, winter));                                             // never ran
        Assert.Equal(new DateTime(2026, 7, 1, 6, 0, 0), Schedule.LastSlotUtc(at, new DateTime(2026, 7, 1, 6, 30, 0, DateTimeKind.Utc)));   // summer: UTC+2
    }

    [Fact]   // criterion 2: due once per day, also when checked every minute
    public async Task RunDue_RunsOncePerSlot()
    {
        var (_, _, runner) = Setup();
        var runs = 0;
        var agent = TestAgent(_ => { runs++; return Task.CompletedTask; });
        var morning = new DateTime(2026, 12, 2, 7, 30, 0, DateTimeKind.Utc);

        await runner.RunDueAsync([agent], morning);
        await runner.RunDueAsync([agent], morning.AddMinutes(1));

        Assert.Equal(1, runs);
    }

    [Fact]   // criterion 1: an app event runs the agents that listen to it, and only those
    public async Task Event_RunsOnlyTheAgentsThatListen()
    {
        var (_, db, runner) = Setup();
        var listener = TestAgent(_ => Task.CompletedTask) with { Key = "listener", Trigger = new(OnEvents: ["TicketCreated"]) };
        var other = TestAgent(_ => Task.CompletedTask) with { Key = "other", Trigger = new(OnEvents: ["PaymentReceived"]) };

        await runner.Raise("TicketCreated", [listener, other]);

        var run = await db.AgentRuns.AsNoTracking().SingleAsync();
        Assert.Equal(("listener", "event TicketCreated"), (run.Agent, run.Trigger));
        Assert.Equal("on TicketCreated", listener.Trigger.ToString());
    }

    // ---- criterion 2: runs are stored, never overlap, a failure stays inside its run ----
    [Fact]
    public async Task Run_IsStored_WithCountsAndLog()
    {
        var (_, db, runner) = Setup();
        var agent = TestAgent(ctx => { ctx.Handled = 2; ctx.Log("Looked at 2 things."); return Task.CompletedTask; });

        var run = await runner.RunOnceAsync(agent, "test");

        var saved = await db.AgentRuns.AsNoTracking().SingleAsync();
        Assert.Equal((AgentRunStatus.Ok, 2, 0, "test"), (saved.Status, saved.Handled, saved.Proposals, saved.Trigger));
        Assert.NotNull(saved.EndedAt);
        Assert.Contains("Looked at 2 things.", saved.Log);
        Assert.Equal(saved.Id, run!.Id);
    }

    [Fact]
    public async Task Run_Failing_IsStoredAsFailed_AndTheNextRunStillWorks()
    {
        var (_, db, runner) = Setup();
        var fail = true;
        var agent = TestAgent(_ => fail ? throw new InvalidOperationException("boom") : Task.CompletedTask);

        var failed = await runner.RunOnceAsync(agent, "test");
        fail = false;
        var next = await runner.RunOnceAsync(agent, "test");

        Assert.Equal(AgentRunStatus.Failed, failed!.Status);
        var log = (await db.AgentRuns.AsNoTracking().FirstAsync()).Log;
        Assert.Contains("InvalidOperationException", log);
        Assert.DoesNotContain("boom", log);   // the run log is shown to all staff: no exception text in it
        Assert.Equal(AgentRunStatus.NothingToDo, next!.Status);
    }

    [Fact]
    public async Task Run_SameAgent_NeverOverlaps()
    {
        var (_, _, runner) = Setup();
        var gate = new TaskCompletionSource();
        var agent = TestAgent(_ => gate.Task);

        var first = runner.RunOnceAsync(agent, "test");
        Assert.True(runner.IsRunning("test"));
        Assert.Null(await runner.RunOnceAsync(agent, "test"));   // a second start while it runs: nothing happens
        gate.SetResult();

        Assert.NotNull(await first);
        Assert.False(runner.IsRunning("test"));
    }

    [Fact]   // #134 criterion 5: while it runs, its latest log line is what it is doing now; after the run, nothing
    public async Task Run_TellsWhatItIsDoingNow()
    {
        var (_, _, runner) = Setup();
        TaskCompletionSource logged = new(), gate = new();
        var run = runner.RunOnceAsync(TestAgent(async ctx => { ctx.Log("Reading T-3"); logged.SetResult(); await gate.Task; }), "test");

        await logged.Task;
        Assert.Equal("Reading T-3", runner.Now("test"));
        gate.SetResult();
        await run;
        Assert.Null(runner.Now("test"));
    }

    // ---- criteria 1 + 3: only its own actions, only as proposals ----
    [Fact]
    public async Task Agent_ActionNotInItsList_IsRefused()
    {
        var (_, db, runner) = Setup();
        db.Courses.Add(new Course { Title = "Draft", Status = "draft" });
        await db.SaveChangesAsync();
        Approvals.Outcome? outcome = null;
        var agent = TestAgent(async ctx => outcome = await ctx.OpenCaseAsync("course.publish", "1", "", "because"), actions: []);

        await runner.RunOnceAsync(agent, "test");

        Assert.Contains("allowed actions", outcome!.Error);
        Assert.Empty(db.Proposals);
        Assert.Equal(["agent.refused"], AuditActions(db));
    }

    // ---- criterion 6: pause, run now, instructions; who may do what ----
    [Fact]
    public async Task Paused_DoesNotRun_RunNowRefused_UntilResumed()
    {
        var (_, db, runner) = Setup();

        Assert.Null((await runner.SetPausedAsync(db, "content", true, Pieter)).Error);
        Assert.Null(await runner.RunOnceAsync(ContentAgent.Definition, "schedule"));
        Assert.Contains("paused", (await runner.RunNowAsync(db, "content", Pieter)).Error);
        Assert.Equal("paused", (await runner.StatusAsync(db, DateTime.UtcNow)).Single(s => s.Key == "content").State);

        Assert.Null((await runner.SetPausedAsync(db, "content", false, Pieter)).Error);
        Assert.Null((await runner.RunNowAsync(db, "content", Pieter)).Error);
        var status = (await runner.StatusAsync(db, DateTime.UtcNow)).Single(s => s.Key == "content");
        Assert.Equal(("idle", "nothing to do", DateTimeKind.Utc), (status.State, status.LastResult, status.LastRunAt!.Value.Kind));
        Assert.Equal(["agent.pause", "agent.resume", "agent.run-now"], AuditActions(db));
    }

    [Fact]
    public async Task Manage_OwnDepartmentOrAdmin_InstructionsAdminOnly()
    {
        var (_, db, runner) = Setup();

        Assert.NotNull((await runner.SetPausedAsync(db, "content", true, Lotte)).Error);   // Support: not her agent
        Assert.NotNull((await runner.RunNowAsync(db, "content", Lotte)).Error);
        Assert.NotNull((await runner.SetInstructionsAsync(db, "content", "Be brief.", Pieter)).Error);   // Admin only
        Assert.NotNull((await runner.SetInstructionsAsync(db, "content", " ", Marieke)).Error);
        Assert.Null((await runner.SetInstructionsAsync(db, "content", "Be brief.", Marieke)).Error);

        Assert.Equal("Be brief.", (await runner.StatusAsync(db, DateTime.UtcNow)).Single(s => s.Key == "content").Instructions);
        Assert.Empty(db.AgentRuns);
        Assert.Equal(["agent.instructions"], AuditActions(db));
    }

    // ---- criterion 4: template, optional AI polish, never fails because of AI ----
    private const string Template = "\"MCP basics\" is still a draft but has 2 lessons (12 min). Ready to go live?";

    private static TextPolish Polish(HttpMessageHandler claude, bool key = true) =>
        Setup(key ? new() { ["Anthropic:ApiKey"] = "test-key-not-real" } : null, claude).Sp.GetRequiredService<TextPolish>();

    [Fact]
    public async Task Polish_NoKey_TemplateWithoutCallingClaude()
    {
        var claude = new FakeApi(HttpStatusCode.OK, "{}");

        Assert.Equal(Template, await Polish(claude, key: false).PolishAsync(Template, "Be short."));
        Assert.Empty(claude.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, """{"stop_reason":"refusal","content":[]}""")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[{"type":"text","text":""}]}""")]
    public async Task Polish_ClaudeFailsOrRefuses_Template(HttpStatusCode status, string json) =>
        Assert.Equal(Template, await Polish(new FakeApi(status, json)).PolishAsync(Template, "Be short."));

    [Fact]
    public async Task Polish_ClaudeUnreachable_Template() =>
        Assert.Equal(Template, await Polish(new Unreachable()).PolishAsync(Template, "Be short."));

    [Fact]
    public async Task Polish_ClaudeAnswers_RewrittenText()
    {
        var claude = new FakeApi(HttpStatusCode.OK,
            """{"stop_reason":"end_turn","content":[{"type":"thinking","thinking":""},{"type":"text","text":"MCP basics is ready: 2 lessons, 12 min."}]}""");

        var text = await Polish(claude).PolishAsync(Template, "Be short.");

        Assert.Equal("MCP basics is ready: 2 lessons, 12 min.", text);
        var (_, path, body) = Assert.Single(claude.Requests);
        Assert.Equal("/v1/messages", path);
        Assert.Contains("claude-opus-5-5", body);
        Assert.Contains("Be short.", body);   // the agent's instructions are the style
    }

    private class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("no network");
    }

    // ---- criterion 5: MCP reads (allowlisted, audited, off when not configured) ----
    [Fact]
    public async Task Mcp_NotConfigured_Off_AndLogged()
    {
        var (sp, db, _) = Setup();

        Assert.Null(await sp.GetRequiredService<McpReader>().ReadAsync("agent: Test agent", "github", "list_issues"));
        var entry = await db.AuditEntries.SingleAsync();
        Assert.Equal(("mcp.read", "github/list_issues"), (entry.Action, entry.Target));
        Assert.Contains("not configured", entry.Result);
    }

    [Fact]
    public async Task Mcp_RealServer_AllowedReadToolWorks_OtherToolsRefused()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools([typeof(FakeMcpTools)]);
        await using var server = builder.Build();
        server.MapMcp("/mcp").AddEndpointFilter(async (c, next) =>
            c.HttpContext.Request.Headers["X-Test-Key"] == "k" ? await next(c) : Results.Unauthorized());
        await server.StartAsync();

        var (sp, db, _) = Setup(new()
        {
            ["Agents:Mcp:fake:Url"] = server.Urls.First() + "/mcp",
            ["Agents:Mcp:fake:Key"] = "k",
            ["Agents:Mcp:fake:KeyHeader"] = "X-Test-Key",
            ["Agents:Mcp:fake:Tools:0"] = "list_things",
        });
        var mcp = sp.GetRequiredService<McpReader>();

        Assert.Equal("a, b", await mcp.ReadAsync("agent: Test agent", "fake", "list_things"));
        Assert.Null(await mcp.ReadAsync("agent: Test agent", "fake", "wipe_things"));   // not on the read list

        Assert.Equal(0, FakeMcpTools.Wipes);
        Assert.Equal(["ok", "Not an allowed read tool for this server."],
            db.AuditEntries.AsNoTracking().OrderBy(a => a.Id).Select(a => a.Result).ToList());
        await server.StopAsync();
    }

    // ---- criterion 7: the first agent ----
    [Fact]
    public async Task ContentAgent_ProposesDraftsWithAllLessonsLive_Once()
    {
        var (_, db, runner) = Setup();
        Course Course(string title, string status, params (int Seconds, VideoStatus Status)[] lessons) => new()
        {
            Title = title, Status = status,
            Videos = lessons.Select((l, i) => new Video { Title = $"Lesson {i + 1}", Position = i + 1, DurationSeconds = l.Seconds, Status = l.Status }).ToList(),
        };
        var ready = Course("MCP basics", "draft", (300, VideoStatus.Live), (400, VideoStatus.Live));
        db.Courses.AddRange(ready, Course("Empty draft", "draft"), Course("Half made", "draft", (60, VideoStatus.BeingGenerated)),
            Course("Already live", "live", (60, VideoStatus.Live)));
        await db.SaveChangesAsync();

        var first = await runner.RunOnceAsync(ContentAgent.Definition, "test");
        var second = await runner.RunOnceAsync(ContentAgent.Definition, "test");

        var c = await db.Cases.AsNoTracking().Include(c => c.Events).SingleAsync(c => c.About.StartsWith("course.publish "));   // #159
        Assert.Equal(($"course.publish {ready.Id}", StaffService.Content), (c.About, c.Department));
        Assert.Contains("2 lessons (12 min)", c.Events.Single().Text);   // template text: no AI key in tests
        Assert.Equal((AgentRunStatus.Ok, 2), (first!.Status, first.Proposals));   // + lessons for "Empty draft" (#100)
        Assert.Equal((AgentRunStatus.NothingToDo, 0), (second!.Status, second.Proposals));   // already waiting: not twice
        Assert.Equal("draft", (await db.Courses.AsNoTracking().SingleAsync(c => c.Id == ready.Id)).Status);   // never publishes itself

        // the Content agent says "not yet" and closes it: not opened again the next morning
        await Cases.CloseAsync(db, Cases.Agent("agent-content")!, c.Id, "Lesson 3 is missing");
        Assert.Equal(0, (await runner.RunOnceAsync(ContentAgent.Definition, "test"))!.Proposals);
        Assert.Equal(2, db.Cases.Count());
    }

    private static Task<Approvals.Outcome> RejectByPieter(AppDbContext db, int id) =>
        new Approvals(db, new ServiceCollection().BuildServiceProvider()).RejectAsync(id, Pieter, "Lesson 3 is missing");   // a reject runs no After step
}

/// A tiny MCP server for the test above: one read tool and one that must never be called by an agent.
[McpServerToolType]
public static class FakeMcpTools
{
    public static int Wipes;

    [McpServerTool(Name = "list_things", ReadOnly = true)]
    public static string ListThings() => "a, b";

    [McpServerTool(Name = "wipe_things")]
    public static string WipeThings()
    {
        Interlocked.Increment(ref Wipes);
        return "gone";
    }
}
