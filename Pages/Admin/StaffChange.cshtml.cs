using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #95: the report of one offboarding or onboarding: what each system did, and what a person still does by hand.
// Admin only (not in StaffService.PageDepartments), like People. n8n fills in its line later (AutomationApi).
public class StaffChangeModel : PageModel
{
    private readonly AppDbContext _db;
    public StaffChangeModel(AppDbContext db) => _db = db;

    public StaffChange Change { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await StaffChanges.SettleLateAsync(_db, DateTime.UtcNow);   // #143: a report n8n never sent shows as failed
        if (await StaffChanges.FindAsync(_db, id) is not { } change) return NotFound();
        Change = change;
        return Page();
    }

    public static (string Icon, string Text, string Css) Look(StepStatus status) => status switch
    {
        StepStatus.Done => ("✅", "Done", "status-ok"),
        StepStatus.Manual => ("⚠️", "Manual", "status-warn"),
        _ => ("❌", "Failed", "status-error"),
    };
}
