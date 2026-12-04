using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// Admin › People (#90): staff logins and their departments. Admin only (not in StaffService.PageDepartments).
// The rules (can't lock yourself out, at least one Admin, only known roles) live in StaffService, not here.
// #95: Offboard and "Add an employee" (onboard) go through StaffChanges and end in a report (Admin › StaffChange).
public class PeopleModel : PageModel
{
    private readonly StaffService _staff;
    private readonly StaffChanges _changes;
    private readonly AppDbContext _db;

    private readonly AgentRunner? _agents;   // #136: null in a unit test
    public PeopleModel(StaffService staff, StaffChanges changes, AppDbContext db, AgentRunner? agents = null) =>
        (_staff, _changes, _db, _agents) = (staff, changes, db, agents);

    public List<StaffService.Person> People { get; set; } = [];
    public List<StaffChange> Recent { get; set; } = [];
    public string? MyId => User.FindFirstValue(ClaimTypes.NameIdentifier);

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }
    [TempData] public string? SetupUrl { get; set; }   // shown once, right after an invite or "New setup link"
    [TempData] public int? ReportId { get; set; }      // #95: after "Add an employee", a link to the onboarding report

    public async Task OnGetAsync()
    {
        People = await _staff.ListAsync();
        Recent = await StaffChanges.RecentAsync(_db);
    }

    public async Task<IActionResult> OnPostInviteAsync(string? name, string? email, string[]? roles)
    {
        var result = await _changes.OnboardAsync(name, email, roles, User);
        ReportId = result.ChangeId;
        return Done(new(result.Error, result.SetupCode), $"{name?.Trim()} is added.");
    }

    public async Task<IActionResult> OnPostOffboardAsync(string id)
    {
        var result = await _changes.OffboardAsync(id, User);
        if (result.Error is not null) return Done(new(result.Error), "");
        _ = _agents?.Raise(SecurityAgent.StaffChanged);
        return RedirectToPage("/Admin/StaffChange", new { id = result.ChangeId });
    }

    public async Task<IActionResult> OnPostRolesAsync(string id, string[]? roles) =>
        Done(await _staff.SetRolesAsync(id, roles, User), "Departments saved. An open session picks them up within a minute.");

    public async Task<IActionResult> OnPostAccessAsync(string id, bool on) =>
        Done(await _staff.SetAccessAsync(id, on, User), on ? "Access is on again." : "Access is off. An open session ends within a minute.");

    public async Task<IActionResult> OnPostSetupLinkAsync(string id) =>
        Done(await _staff.SetupCodeAsync(id, User), "New setup link made.", staffChanged: false);

    private IActionResult Done(StaffService.Result result, string ok, bool staffChanged = true)
    {
        if (result.Error is not null)
        {
            Error = result.Error;
        }
        else
        {
            Message = ok;
            if (staffChanged) _ = _agents?.Raise(SecurityAgent.StaffChanged);   // #136: the security agent checks at once
            if (result.SetupCode is { } code)
                SetupUrl = Url.Page("/Account/ResetPassword", null, new { area = "Identity", code }, Request.Scheme);
        }
        return RedirectToPage();   // Post-Redirect-Get
    }
}
