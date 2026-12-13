using System.Net;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #160: a page per AI agent and a page per case, for Marieke (Admin) only, through the real app.
public class AgentPagesTests : IDisposable
{
    private readonly AppHost _app = new();
    private const string SupportKey = "agent-support-key-not-real";
    public AgentPagesTests() => _app.Settings[Api.McpScopes.KeySetting("agent-support")] = SupportKey;
    public void Dispose() => _app.Dispose();

    private static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    private T Use<T>(Func<AppDbContext, T> read)
    {
        using var scope = _app.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task<T> UseAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task<HttpClient> AsAsync(string email, string role)
    {
        var password = await _app.UserAsync(email, role);
        var client = _app.Browser();
        await AppHost.LogInAsync(client, email, password);
        return client;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string page, string handler, Dictionary<string, string> form)
    {
        var html = await client.GetStringAsync(page);
        form["__RequestVerificationToken"] = Token(html);
        return await client.PostAsync($"{page}?handler={handler}", new FormUrlEncodedContent(form));
    }

    private async Task<int> UseTicketAsync(string subject, string message)
    {
        using var scope = _app.Services.CreateScope();
        var ticket = await scope.ServiceProvider.GetRequiredService<Tickets>().OpenAsync("Bo", "bo@example.com", subject, message, Ticket.Form);
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().Cases.Single(x => x.About == $"ticket {ticket.Id}").Id;
    }

    /// A ticket case the orchestrator triaged to Support and Support took: a step in, a step out, one case now doing.
    private async Task<int> TriagedAndTakenAsync()
    {
        using var scope = _app.Services.CreateScope();
        var ticket = await scope.ServiceProvider.GetRequiredService<Tickets>().OpenAsync("Ann", "ann@example.com", "Login", "I can't log in.", Ticket.Form);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = db.Cases.Single(x => x.About == $"ticket {ticket.Id}").Id;
        await Cases.HandOffAsync(db, Cases.Agent(Cases.Orchestrator)!, c, "Support", "A login question.");
        Assert.Null((await Cases.TakeAsync(db, Cases.Agent("agent-support")!, c)).Problem);
        return c;
    }

    [Fact]   // criterion 1: now doing, queue, recent actions, hand-offs in and out
    public async Task PageAsync_ShowsNowQueueStepsAndHandOffs()
    {
        var c = await TriagedAndTakenAsync();
        var support = await UseAsync(db => Cases.PageAsync(db, Cases.Agent("agent-support")!, DateTime.UtcNow));
        Assert.Equal([c], support.Now.Select(x => x.Id));
        Assert.Empty(support.Queue);
        Assert.Equal(["taken"], support.Recent.Select(s => s.Event.Kind));
        Assert.Equal(("triaged", c), (support.In.Single().Event.Kind, support.In.Single().Case.Id));
        Assert.Empty(support.Out);

        var orchestrator = await UseAsync(db => Cases.PageAsync(db, Cases.Agent(Cases.Orchestrator)!, DateTime.UtcNow));
        Assert.Equal(("triaged", c), (orchestrator.Out.Single().Event.Kind, orchestrator.Out.Single().Case.Id));
        Assert.Empty(orchestrator.In);

        // held for Marieke: no longer "now doing", but on the page under "Waiting for Marieke"
        await UseAsync(async db =>
        {
            Cases.Waiting(db, db.Cases.Find(c)!, "agent-support", "held", "Held for Marieke.");
            return await db.SaveChangesAsync();
        });
        support = await UseAsync(db => Cases.PageAsync(db, Cases.Agent("agent-support")!, DateTime.UtcNow));
        Assert.Equal((0, 1, c), (support.Now.Count, support.Status.WithMarieke, support.WithMarieke.Single().Id));

        var finance = await UseAsync(db => Cases.PageAsync(db, Cases.Agent("agent-finance")!, DateTime.UtcNow));
        Assert.Empty(finance.In);   // "New → Support" is not a hand-off to Finance
        Assert.Equal((0, 0), (finance.Status.Working, finance.Status.Queue));

        // only the START of a hand-off's text says where it went: a note that quotes "→ Support:" is no hand-off to Support
        await UseAsync(async db =>
        {
            var other = await UseTicketAsync("Another", "Hello.");
            return await Cases.HandOffAsync(db, Cases.Agent(Cases.Orchestrator)!, other, "IT", "not Support → Support: fake");
        });
        support = await UseAsync(db => Cases.PageAsync(db, Cases.Agent("agent-support")!, DateTime.UtcNow));
        Assert.Single(support.In);
        Assert.Equal(2, (await UseAsync(db => Cases.PageAsync(db, Cases.Agent(Cases.Orchestrator)!, DateTime.UtcNow))).Out.Count);
    }

    [Fact]   // criteria 1-3, 5: an Admin sees the agent and the case's timeline and pauses the agent; the MCP rule follows
    public async Task Admin_SeesAgentAndCase_PausesAndResumes()
    {
        var c = await TriagedAndTakenAsync();
        var admin = await AsAsync("boss@example.com", StaffService.Admin);

        var page = await admin.GetStringAsync("/Admin/Agent/agent-support");
        Assert.Contains("Last check-in", page);
        Assert.Contains($"/Admin/Case/{c}", page);
        Assert.Contains("Actions today", page);
        Use(db =>
        {
            db.Proposals.Add(new Proposal { Type = "case.promise", Target = c.ToString(), Payload = "A free week", Reason = "r", Department = StaffService.Admin,
                ProposedBy = "mcp: agent-support", CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending, CaseId = c });
            return db.SaveChanges();
        });
        var timeline = await admin.GetStringAsync($"/Admin/Case/{c}");
        Assert.Contains("A login question.", timeline);
        Assert.Contains("waiting for you", timeline);   // its request to Marieke, linked to Approvals
        Assert.Contains("/Admin/Agent/agent-orchestrator", timeline);   // who did the step links to its agent
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/Admin/Agent/agent-nobody")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/Admin/Case/999")).StatusCode);

        var post = await PostAsync(admin, "/Admin/Agent/agent-support", "Pause", new() { ["paused"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.True(await UseAsync(db => Cases.PausedAsync(db, "agent-support")));
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-finance")));
        Assert.Contains(Use(db => db.AuditEntries.ToList()), a => a.Action == "agent.paused" && a.Target == "agent-support" && a.Actor == "boss@example.com");
        // the switch IS the MCP rule: the agent's own key sees the pause at its next check-in (#159 refuses its calls)
        using (var inbox = new HttpRequestMessage(HttpMethod.Get, "/api/agents/inbox"))
        {
            inbox.Headers.Add(Api.McpTools.KeyHeader, SupportKey);
            Assert.Contains("\"paused\":true", await (await _app.CreateClient().SendAsync(inbox)).Content.ReadAsStringAsync());
        }
        await PostAsync(admin, "/Admin/Agent/agent-support", "Pause", new() { ["paused"] = "false" });
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-support")));
    }

    [Fact]   // criteria 3, 4: People lists the agents, shows "last check-in" for a person who works as one, pauses all
    public async Task People_ShowsAgentsCheckIns_PausesAll()
    {
        var admin = await AsAsync("boss@example.com", StaffService.Admin);   // the start made the team's logins (#157)
        Cases.CheckedIn("agent-support", DateTime.UtcNow);

        var people = await admin.GetStringAsync("/Admin/People");
        foreach (var agent in Cases.Agents) Assert.Contains($"/Admin/Agent/{agent.Scope}", people);   // Finance + orchestrator too
        Assert.Contains("Last check-in", people);
        Assert.Contains("Support agent (AI)</a> (active)", people);   // #190: Lotte watches the Support agent, she isn't it
        Assert.DoesNotContain("Lotte Janssens</a>", people);

        await PostAsync(admin, "/Admin/People", "PauseAll", new() { ["paused"] = "true" });
        Assert.True(await UseAsync(db => Cases.PausedAsync(db, "agent-it")));
        Assert.Contains("Resume all agents", await admin.GetStringAsync("/Admin/People"));
        await PostAsync(admin, "/Admin/People", "PauseAll", new() { ["paused"] = "false" });
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-it")));
    }

    [Fact]   // criterion 5: only an Admin: a department login can't open the pages or pause
    public async Task Staff_NotAdmin_Refused()
    {
        var staff = await AsAsync("help@example.com", StaffService.Support);
        foreach (var url in new[] { "/Admin/Agent/agent-support", "/Admin/Case/1" })
        {
            var response = await staff.GetAsync(url);
            Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect, url);
            Assert.DoesNotContain("Last check-in", await response.Content.ReadAsStringAsync());
        }
        // a valid antiforgery token (from a Support page), so only the role check can refuse it
        var token = Token(await staff.GetStringAsync("/Admin/Tickets"));
        Assert.NotEmpty(token);
        var post = await staff.PostAsync("/Admin/Agent/agent-support?handler=Pause",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["paused"] = "true", ["__RequestVerificationToken"] = token }));
        Assert.True(post.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect, post.StatusCode.ToString());
        if (post.StatusCode == HttpStatusCode.Redirect) Assert.Contains("AccessDenied", post.Headers.Location!.ToString());
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-support")));
    }

    [Fact]   // criterion 4: in the Office, a person who works as an agent shows check-ins, not "online / last seen"
    public void CheckingIn_WithinTwoMinutes()
    {
        var now = DateTime.UtcNow;
        Assert.True(Cases.CheckingIn(now.AddSeconds(-70), now));
        Assert.False(Cases.CheckingIn(now.AddMinutes(-3), now));
        Assert.False(Cases.CheckingIn(null, now));
    }
}
