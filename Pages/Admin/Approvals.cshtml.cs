using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// Admin › Approvals (#91): what agents propose for your department. Approve = the site checks it again and runs it;
// Reject needs a note. Who may decide is checked in Approvals (server-side), not by which buttons are shown.
/// #189: one request card (_RequestCard: the request + its decision bar), shown on Approvals and on its case page.
public record RequestCard(Proposal P, string Name);

public class ApprovalsModel : PageModel
{
    private readonly Approvals _approvals;

    public ApprovalsModel(Approvals approvals) => _approvals = approvals;

    public List<Proposal> Pending { get; set; } = [];
    public List<Proposal> Decided { get; set; } = [];
    public Dictionary<int, string> Names { get; set; } = [];

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync()
    {
        (Pending, Decided) = await _approvals.ListAsync(User);
        Names = await _approvals.NamesAsync([.. Pending, .. Decided]);
    }

    public async Task<IActionResult> OnPostApproveAsync(int request) => Done(await _approvals.ApproveAsync(request, User));

    public async Task<IActionResult> OnPostRejectAsync(int request, string? note) => Done(await _approvals.RejectAsync(request, User, note));

    private IActionResult Done(Approvals.Outcome outcome)
    {
        (Error, Message) = (outcome.Error, outcome.Error is null ? outcome.Done : null);
        return RedirectToPage();   // Post-Redirect-Get
    }
}
