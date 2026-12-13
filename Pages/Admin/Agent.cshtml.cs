using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #160: one AI agent at work: now doing, its queue, its steps (each linked to the case), hand-offs, and the pause switch.
// Admin only (not in StaffService.PageDepartments). The data comes from Cases.PageAsync; the switch is the same rule the
// MCP server refuses a paused key with (Cases.PausedAsync), so "Paused" here means paused there. #197: New task = a case
// for this agent's department with the person as its source (Cases.NewTaskAsync checks who may).
public class AgentModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    public AgentModel(AppDbContext db, IConfiguration config) => (_db, _config) = (db, config);

    public Cases.Page View { get; private set; } = null!;
    public int Limit { get; private set; }
    public string[] Tools { get; private set; } = [];

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task<IActionResult> OnGetAsync(string scope)
    {
        if (Mine(scope) is not { } agent) return NotFound();
        View = await Cases.PageAsync(_db, agent, DateTime.UtcNow);
        Limit = Cases.DailyLimit(_config);
        Tools = McpScopes.Tools.GetValueOrDefault(agent.Scope, []);
        return Page();
    }

    public async Task<IActionResult> OnPostPauseAsync(string scope, bool paused)
    {
        if (Mine(scope) is not { } agent) return NotFound();
        await Cases.SetPausedAsync(_db, agent.Scope, paused, Audit.Who(User));
        Message = paused ? $"{agent.Name} is paused: its next call is refused and its cases wait."
            : $"{agent.Name} works again from its next check-in.";
        return RedirectToPage(new { scope });   // Post-Redirect-Get
    }

    public async Task<IActionResult> OnPostTaskAsync(string scope, string? task)
    {
        if (Mine(scope) is not { Department: not null } agent) return NotFound();
        var (c, problem) = await Cases.NewTaskAsync(_db, agent.Department, task, User);
        if (problem is not null)
        {
            Error = problem;
            return RedirectToPage(new { scope });
        }
        Message = $"Task given: {c!.Reference} is with {agent.Name}.";   // TempData: the case page shows it
        return RedirectToPage("/Admin/Case", new { id = c.Id });   // the case's own page: its timeline grows there
    }

    // #199: an Admin sees every agent; a department person only their own (the orchestrator: Admin only). Another
    // department's agent is "not found", as if it didn't exist.
    private Cases.AgentInfo? Mine(string scope) => Cases.Agent(scope) is { } a && Cases.MaySpeak(User, a.Department) ? a : null;
}
