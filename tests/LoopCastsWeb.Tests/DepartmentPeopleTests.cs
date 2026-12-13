using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #199 (ADR 0010 C + D): a department person watches their own agent and cases; the server checks "Admin or that
/// department" on every case and agent page and handler; the gate stays Marieke's. Departments are named alike in code
/// and on the VM.
public class DepartmentPeopleTests : IDisposable
{
    private readonly AppHost _app = new();
    public void Dispose() => _app.Dispose();

    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@example.com"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    private async Task<T> UseAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// A Support case that waits for Marieke with a promise request (the gate), and a Finance task.
    private async Task<(int Support, int Request, int Finance)> CasesAsync()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var support = (await Cases.NewTaskAsync(db, StaffService.Support, "Answer T-3 about her invoice.", Marieke)).Case!;
        Assert.Null((await Cases.TakeAsync(db, Cases.Agent("agent-support")!, support.Id)).Problem);
        Assert.Null((await scope.ServiceProvider.GetRequiredService<Approvals>()
            .ProposeAsync("case.promise", support.Id.ToString(), "We resend the invoice today.", "She asks twice.", "mcp: agent-support", support.Id)).Error);
        Cases.Waiting(db, support, "mcp: agent-support", "asked", "May I promise the invoice today?");
        await db.SaveChangesAsync();
        var finance = (await Cases.NewTaskAsync(db, StaffService.Finance, "Check last month's income.", Marieke)).Case!;
        return (support.Id, db.Proposals.Single(p => p.CaseId == support.Id).Id, finance.Id);
    }

    [Fact]   // criteria 1-3: Lotte (Support) works with her own agent and cases; another department's are "not found"
    public async Task SupportPerson_OwnAgentAndCases_NotFinance_NeverTheGate()
    {
        var (support, request, finance) = await CasesAsync();
        var lotte = _app.Browser();
        await AppHost.LogInAsync(lotte, "lotte@example.com", await _app.UserAsync("lotte@example.com", StaffService.Support));

        var page = await lotte.GetStringAsync($"/Admin/Case/{support}");
        Assert.Contains("Waiting for Marieke", page);
        Assert.Contains("Marieke decides this.", page);
        Assert.DoesNotContain("handler=Approve", page);   // no decision bar for her
        Assert.Contains("Your agent", page);              // her nav starts with her agent
        Assert.Contains("href=\"/Admin/Agent/agent-support\"", page);
        Assert.DoesNotContain("/Admin/Agent/agent-finance", page);
        var agent = await lotte.GetStringAsync("/Admin/Agent/agent-support");
        Assert.Contains($"C-{support}", agent);           // her department's cases, on her agent's page
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        FormUrlEncodedContent Form(params (string, string)[] fields) =>
            new(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)).Append(new("__RequestVerificationToken", token)));

        // another department's case and agent: not found, on every handler, with a valid token
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.GetAsync($"/Admin/Case/{finance}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.PostAsync($"/Admin/Case/{finance}?handler=Note", Form(("note", "Hi")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.GetAsync("/Admin/Agent/agent-finance")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.GetAsync($"/Admin/Agent/{Cases.Orchestrator}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.PostAsync("/Admin/Agent/agent-finance?handler=Pause&paused=true", Form())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lotte.PostAsync("/Admin/Agent/agent-finance?handler=Task", Form(("task", "Refund T-3")))).StatusCode);
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-finance")));
        Assert.DoesNotContain("Hi", await UseAsync(db => db.CaseEvents.Where(e => e.CaseId == finance).Select(e => e.Text).ToListAsync()));

        // the gate, even on her own case: refused by Approvals, the request still waits for Marieke
        Assert.Equal(HttpStatusCode.Redirect, (await lotte.PostAsync($"/Admin/Case/{support}?handler=Approve&request={request}", Form())).StatusCode);
        Assert.Contains("This proposal is not in your inbox.", await lotte.GetStringAsync($"/Admin/Case/{support}"));
        Assert.Equal(ProposalStatus.Pending, await UseAsync(db => db.Proposals.Where(p => p.Id == request).Select(p => p.Status).SingleAsync()));

        // her own agent and case: a note, a task, pause and resume
        Assert.Equal(HttpStatusCode.Redirect, (await lotte.PostAsync($"/Admin/Case/{support}?handler=Note", Form(("note", "She wrote again.")))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await lotte.PostAsync("/Admin/Agent/agent-support?handler=Task", Form(("task", "Check ticket T-4.")))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await lotte.PostAsync("/Admin/Agent/agent-support?handler=Pause&paused=true", Form())).StatusCode);
        Assert.True(await UseAsync(db => Cases.PausedAsync(db, "agent-support")));
        Assert.Equal(HttpStatusCode.Redirect, (await lotte.PostAsync("/Admin/Agent/agent-support?handler=Pause&paused=false", Form())).StatusCode);
        Assert.False(await UseAsync(db => Cases.PausedAsync(db, "agent-support")));
        var steps = await UseAsync(db => db.CaseEvents.Where(e => e.CaseId == support).Select(e => e.Text).ToListAsync());
        Assert.Contains("She wrote again.", steps);

        // review #199: a case her agent handed on to Finance shows on her agent page only as "Now with Finance"
        var moved = await UseAsync(async db =>
        {
            var c = (await Cases.NewTaskAsync(db, StaffService.Support, "A refund question.", Marieke)).Case!;
            Assert.Null((await Cases.TakeAsync(db, Cases.Agent("agent-support")!, c.Id)).Problem);
            await Cases.HandOffAsync(db, Cases.Agent("agent-support")!, c.Id, StaffService.Finance, "Finance: check the double payment of T-9.");
            return c.Id;
        });
        agent = await lotte.GetStringAsync("/Admin/Agent/agent-support");
        Assert.DoesNotContain("double payment of T-9", agent);
        Assert.DoesNotContain($"/Admin/Case/{moved}\"", agent);
        Assert.Contains("Now with Finance.", agent);
    }

    [Fact]   // criterion 2: pages a department never gets: Office, People, Connections; Marieke still sees everything
    public async Task SupportPerson_NoOfficePeopleOrConnections_MariekeSeesAll()
    {
        var (_, _, finance) = await CasesAsync();
        var lotte = _app.Browser();
        await AppHost.LogInAsync(lotte, "lotte@example.com", await _app.UserAsync("lotte@example.com", StaffService.Support));
        foreach (var url in new[] { "/Admin/Office", "/Admin/People", "/Admin/Connections" })
        {
            var r = await lotte.GetAsync(url);
            Assert.True(r.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect, url);
            if (r.StatusCode == HttpStatusCode.Redirect) Assert.Contains("AccessDenied", r.Headers.Location!.ToString());
        }

        var admin = _app.Browser();
        await AppHost.LogInAsync(admin, "marieke@example.com", await _app.UserAsync("marieke@example.com", StaffService.Admin));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/Admin/Case/{finance}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/Admin/Agent/{Cases.Orchestrator}")).StatusCode);
        Assert.DoesNotContain("Your agent", await admin.GetStringAsync("/Admin/Office"));   // she reaches every agent from the Office
    }

    [Fact]   // criterion 4 (ADR 0010 D): one department = one role, one agent with a scope and tools, one hermes/agents file
    public void Departments_AreNamedAlikeInRolesAgentsToolsAndHermes()
    {
        var roles = StaffService.Roles.Where(r => r != StaffService.Admin).Select(r => r.ToLowerInvariant()).Order().ToList();
        var agents = Cases.Departments.Select(d => d.ToLowerInvariant()).Order().ToList();
        var files = Directory.GetFiles(Path.Combine(PublicApiTests.RepoRoot(), "hermes", "agents"), "*.md")
            .Select(f => Path.GetFileNameWithoutExtension(f)!).Where(n => n != "orchestrator").Order().ToList();
        Assert.Equal(roles, agents);
        Assert.Equal(roles, files);
        Assert.True(File.Exists(Path.Combine(PublicApiTests.RepoRoot(), "hermes", "agents", "orchestrator.md")));   // review #199: setup.sh makes it from here
        foreach (var a in Cases.Agents)
            Assert.True(McpScopes.Tools.ContainsKey(a.Scope), $"{a.Scope} has no tools in McpScopes.Tools");
        Assert.All(Cases.Agents.Where(a => a.Department is not null), a => Assert.Equal($"agent-{a.Department!.ToLowerInvariant()}", a.Scope));
    }
}
