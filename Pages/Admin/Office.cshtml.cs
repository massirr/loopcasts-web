using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #105/#162: Marieke's home (StaffService.Home), Admin only. The page is a shell: wwwroot/js/office.js draws it and polls
// OnGetState every few seconds (only while the tab is visible). #197: New task (Cases.NewTaskAsync checks who may).
public class OfficeModel(Office office, AppDbContext db) : PageModel
{
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostTaskAsync(string? department, string? task)
    {
        var (c, problem) = await Cases.NewTaskAsync(db, department, task, User);
        if (problem is not null)
        {
            Error = problem;
            return RedirectToPage();
        }
        Message = $"Task given: {c!.Reference} is with {c.Department}.";   // TempData: the case page shows it
        return RedirectToPage("/Admin/Case", new { id = c.Id });
    }

    public async Task<IActionResult> OnGetStateAsync()
    {
        Response.Headers.CacheControl = "no-store";   // live case data: never from a cache
        return new JsonResult(await office.LoadAsync(DateTime.UtcNow));
    }
}
