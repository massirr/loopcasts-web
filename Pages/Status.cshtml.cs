using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages;

// #212: the page behind an EMPTY error status (Program.cs: UseStatusCodePagesWithReExecute). A wrong link or a course
// that is gone used to end on a blank screen. The status code stays the real one (404 stays 404); only a body is added.
// Not for /api, /mcp or /webhooks (JSON clients), and never for a page that already wrote its own error body.
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]   // a re-executed POST (e.g. a 400) must reach this page too
public class StatusModel : PageModel
{
    public int Code { get; set; }
    public bool NotFound => Code == StatusCodes.Status404NotFound;

    public IActionResult OnGet(int code) => Show(code);
    public IActionResult OnPost(int code) => Show(code);

    private PageResult Show(int code)
    {
        // Opened directly (/Status/404) instead of re-executed: still a real status, never a "200 not found"
        Code = code is >= 400 and <= 599 ? code : StatusCodes.Status404NotFound;
        if (HttpContext.Features.Get<IStatusCodeReExecuteFeature>() is null) Response.StatusCode = Code;
        return Page();
    }
}
