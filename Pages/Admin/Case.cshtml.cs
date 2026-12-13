using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #160: one case and its whole timeline, written by the site (Cases): who did which step when, and its requests to
// Marieke. Admin only (not in StaffService.PageDepartments). #189: a request still waiting shows its Approvals card here,
// and deciding here runs the same Approvals checks, then comes back to this case.
public class CaseModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly Approvals _approvals;
    public CaseModel(AppDbContext db, Approvals approvals) => (_db, _approvals) = (db, approvals);

    public Case Case { get; private set; } = null!;
    public List<Proposal> Requests { get; private set; } = [];
    public string? Suggestion { get; private set; }   // what the site suggested, in words
    public string? AboutLink { get; private set; }    // the ticket or course page it is about
    public List<RequestCard> Waiting { get; private set; } = [];   // its requests still waiting for a decision

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await _approvals.ExpireAsync();   // like Approvals: a request past its days shows as expired, not as live buttons
        if (await Cases.TimelineAsync(_db, id) is not { } found) return NotFound();
        (Case, Requests) = found;
        if (Cases.Suggested(Case) is { } s && Approvals.Catalogue.TryGetValue(s.Type, out var action))
            Suggestion = $"{action.Title}: {await action.Describe(_db, s.Target)}";
        var (kind, target) = Cases.Subject(Case.About);
        AboutLink = kind == "ticket" ? Url.Page("/Admin/Ticket", new { id = target })
            : kind.StartsWith("course.") ? Url.Page("/Admin/Course", new { id = target }) : null;
        var pending = Requests.Where(p => p.Status == ProposalStatus.Pending).ToList();
        var names = await _approvals.NamesAsync(pending);
        Waiting = [.. pending.Select(p => new RequestCard(p, names[p.Id]))];
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync(int id, int request) =>
        Done(id, await OfThisCaseAsync(id, request) ?? await _approvals.ApproveAsync(request, User));

    public async Task<IActionResult> OnPostRejectAsync(int id, int request, string? note) =>
        Done(id, await OfThisCaseAsync(id, request) ?? await _approvals.RejectAsync(request, User, note));

    /// Decide here only this case's own requests (another case's request is decided on its own page or in Approvals).
    private async Task<Approvals.Outcome?> OfThisCaseAsync(int id, int request) =>
        await _db.Proposals.AnyAsync(p => p.Id == request && p.CaseId == id) ? null : new("That request is not part of this case.");

    private IActionResult Done(int id, Approvals.Outcome outcome)
    {
        (Error, Message) = (outcome.Error, outcome.Error is null ? outcome.Done : null);
        return RedirectToPage(new { id });   // Post-Redirect-Get, back to this case
    }
}
