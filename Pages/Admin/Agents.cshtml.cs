using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// Admin › Agents (#104): what each in-app agent does, when it runs and what it did. All staff see it
// (StaffService.PageDepartments). Pause / Resume / Run now: Admin or the agent's department; instructions: Admin only.
// The rules live in AgentRunner (server-side, audit-logged); this page only calls them.
// GET ?handler=Status = the same status as JSON for the office view (#105), staff only like the page.
public class AgentsModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AgentRunner _runner;

    public AgentsModel(AppDbContext db, AgentRunner runner) => (_db, _runner) = (db, runner);

    public List<AgentRunner.Status> Agents { get; set; } = [];
    public List<AgentRun> Runs { get; set; } = [];

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync()
    {
        Agents = await _runner.StatusAsync(_db, DateTime.UtcNow);
        // #138: a lesson a minute would push every other run out of the 30; those runs are in the audit log (lesson.written)
        Runs = await _db.AgentRuns.AsNoTracking().Where(r => r.Trigger != AgentRunner.WorkTrigger || r.Status == AgentRunStatus.Failed)
            .OrderByDescending(r => r.Id).Take(30).ToListAsync();
    }

    public async Task<IActionResult> OnGetStatusAsync() =>
        new JsonResult((await _runner.StatusAsync(_db, DateTime.UtcNow))
            .Select(a => new { a.Key, a.Name, a.Department, a.Owner, a.Trigger, a.State, a.LastRunAt, a.LastResult, a.NextRunAt }));

    public async Task<IActionResult> OnPostPauseAsync(string key) => Done(await _runner.SetPausedAsync(_db, key, true, User));

    public async Task<IActionResult> OnPostResumeAsync(string key) => Done(await _runner.SetPausedAsync(_db, key, false, User));

    public async Task<IActionResult> OnPostRunAsync(string key) => Done(await _runner.RunNowAsync(_db, key, User));

    public async Task<IActionResult> OnPostDryRunAsync(string key) => Done(await _runner.RunNowAsync(_db, key, User, dryRun: true));

    public async Task<IActionResult> OnPostInstructionsAsync(string key, string? instructions) =>
        Done(await _runner.SetInstructionsAsync(_db, key, instructions, User));

    private IActionResult Done(AgentRunner.Result result)
    {
        (Error, Message) = (result.Error, result.Error is null ? result.Done : null);
        return RedirectToPage();   // Post-Redirect-Get
    }
}
