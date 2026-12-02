using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #105: the live 3D office. Open to every department (StaffService.PageDepartments); the page itself is a shell,
// wwwroot/js/office.js draws it and polls OnGetState every few seconds (only while the tab is visible).
public class OfficeModel(Office office) : PageModel
{
    public void OnGet() { }

    public async Task<IActionResult> OnGetStateAsync()
    {
        Response.Headers.CacheControl = "no-store";   // live staff data: never from a cache
        return new JsonResult(await office.LoadAsync(User, DateTime.UtcNow));
    }
}
