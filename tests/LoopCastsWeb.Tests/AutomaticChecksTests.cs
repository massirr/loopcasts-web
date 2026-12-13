using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #196 (findings 16 + 17): one agent system. The AI agents are the Hermes profiles; Admin › Agents is "Automatic
/// checks": what each checks, when, its last run and the cases it opened. No owner, instructions, "may propose" or
/// dry run, and a check never proposes outside the gate: it opens a case for its department's AI agent.
public class AutomaticChecksTests : IDisposable
{
    private readonly AppHost _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]   // criteria 1, 5
    public async Task Page_ShowsWhatWhenAndCases_NoOwnerInstructionsOrDryRun()
    {
        var admin = _app.Browser();
        await AppHost.LogInAsync(admin, "marieke@example.com", await _app.UserAsync("marieke@example.com", StaffService.Admin));

        var html = await admin.GetStringAsync("/Admin/Agents");

        Assert.Contains("<h1>Automatic checks</h1>", html);
        foreach (var check in AgentRunner.All)
        {
            Assert.Contains($">{check.Name}</h3>", html);
            Assert.Contains(HtmlEncoder.Default.Encode(check.Checks), html);
        }
        Assert.Contains("Cases opened", html);
        Assert.Contains(HtmlEncoder.Default.Encode("daily 08:00 + when a course changes + every minute while work waits"), html);   // when, in words
        Assert.DoesNotContain("on CourseChanged", html);
        foreach (var gone in new[] { "Owner", "nstructions", "May propose", "Dry run", "DryRun" })
            Assert.DoesNotContain(gone, html);

        // the old handlers are gone: a hand-made post changes nothing
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
        foreach (var handler in new[] { "Instructions", "DryRun" })
            await admin.PostAsync($"/Admin/Agents?handler={handler}&key=content", new FormUrlEncodedContent(new Dictionary<string, string>
                { ["__RequestVerificationToken"] = token, ["instructions"] = "Promise refunds." }));
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.AgentSettings.ToListAsync());
        Assert.Empty(await db.AgentRuns.Where(r => r.Trigger.StartsWith(AgentRunner.DryRunTrigger)).ToListAsync());
    }

    [Fact]   // criteria 2, 5: on the seeded site every check runs; what it finds is a case for its department, never a proposal
    public async Task EveryCheck_OpensCasesForItsDepartment_NeverAProposal()
    {
        var runner = _app.Services.GetRequiredService<AgentRunner>();

        foreach (var check in AgentRunner.All) await runner.RunOnceAsync(check, "run now: test");

        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Proposals.ToListAsync());
        var opened = await db.CaseEvents.Where(e => e.Kind == "created").Join(db.Cases, e => e.CaseId, c => c.Id,
            (e, c) => new { c.Department, e.Text }).ToListAsync();
        Assert.NotEmpty(opened);   // the seed has courses without lessons: the Content check opens their outline cases
        Assert.All(opened, o => Assert.Contains(AgentRunner.All, check => check.Department == o.Department && o.Text.StartsWith($"{check.Name}: ")));
    }
}
