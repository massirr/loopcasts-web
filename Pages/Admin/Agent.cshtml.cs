using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #160: one AI agent at work: now doing, its queue, its steps (each linked to the case), hand-offs, and the pause switch.
// Admin only (not in StaffService.PageDepartments). The data comes from Cases.PageAsync; the switch is the same rule the
// MCP server refuses a paused key with (Cases.PausedAsync), so "Paused" here means paused there.
public class AgentModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _config;
    public AgentModel(AppDbContext db, IConfiguration config) => (_db, _config) = (db, config);

    public Cases.Page View { get; private set; } = null!;
    public int Limit { get; private set; }
    public string[] Tools { get; private set; } = [];

    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(string scope)
    {
        if (Cases.Agent(scope) is not { } agent) return NotFound();
        View = await Cases.PageAsync(_db, agent, DateTime.UtcNow);
        Limit = Cases.DailyLimit(_config);
        Tools = McpScopes.Tools.GetValueOrDefault(agent.Scope, []);
        return Page();
    }

    public async Task<IActionResult> OnPostPauseAsync(string scope, bool paused)
    {
        if (Cases.Agent(scope) is not { } agent) return NotFound();
        await Cases.SetPausedAsync(_db, agent.Scope, paused, Audit.Who(User));
        Message = paused ? $"{agent.Name} is paused: its next call is refused and its cases wait."
            : $"{agent.Name} works again from its next check-in.";
        return RedirectToPage(new { scope });   // Post-Redirect-Get
    }
}
