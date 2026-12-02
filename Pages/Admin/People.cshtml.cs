using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// Admin › People (#90): staff logins and their departments. Admin only (not in StaffService.PageDepartments).
// The rules (can't lock yourself out, at least one Admin, only known roles) live in StaffService, not here.
public class PeopleModel : PageModel
{
    private readonly StaffService _staff;

    public PeopleModel(StaffService staff) => _staff = staff;

    public List<StaffService.Person> People { get; set; } = [];

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }
    [TempData] public string? SetupUrl { get; set; }   // shown once, right after an invite or "New setup link"

    public async Task OnGetAsync() => People = await _staff.ListAsync();

    public async Task<IActionResult> OnPostInviteAsync(string? name, string? email, string[]? roles) =>
        Done(await _staff.InviteAsync(name, email, roles, User.Identity?.Name ?? ""), $"{name?.Trim()} is added.");

    public async Task<IActionResult> OnPostRolesAsync(string id, string[]? roles) =>
        Done(await _staff.SetRolesAsync(id, roles, User), "Departments saved. An open session picks them up within a minute.");

    public async Task<IActionResult> OnPostAccessAsync(string id, bool on) =>
        Done(await _staff.SetAccessAsync(id, on, User), on ? "Access is on again." : "Access is off. An open session ends within a minute.");

    public async Task<IActionResult> OnPostSetupLinkAsync(string id) =>
        Done(await _staff.SetupCodeAsync(id, User), "New setup link made.");

    private IActionResult Done(StaffService.Result result, string ok)
    {
        if (result.Error is not null)
        {
            Error = result.Error;
        }
        else
        {
            Message = ok;
            if (result.SetupCode is { } code)
                SetupUrl = Url.Page("/Account/ResetPassword", null, new { area = "Identity", code }, Request.Scheme);
        }
        return RedirectToPage();   // Post-Redirect-Get
    }
}
