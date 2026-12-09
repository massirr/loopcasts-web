using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #160: one case and its whole timeline, written by the site (Cases): who did which step when, and its requests to
// Marieke. Admin only (not in StaffService.PageDepartments). Read only: agents move cases, Marieke decides in Approvals.
public class CaseModel : PageModel
{
    private readonly AppDbContext _db;
    public CaseModel(AppDbContext db) => _db = db;

    public Case Case { get; private set; } = null!;
    public List<Proposal> Requests { get; private set; } = [];
    public string? Suggestion { get; private set; }   // what the site suggested, in words
    public string? AboutLink { get; private set; }    // the ticket or course page it is about

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await Cases.TimelineAsync(_db, id) is not { } found) return NotFound();
        (Case, Requests) = found;
        if (Cases.Suggested(Case) is { } s && Approvals.Catalogue.TryGetValue(s.Type, out var action))
            Suggestion = $"{action.Title}: {await action.Describe(_db, s.Target)}";
        var (kind, target) = Cases.Subject(Case.About);
        AboutLink = kind == "ticket" ? Url.Page("/Admin/Ticket", new { id = target })
            : kind.StartsWith("course.") ? Url.Page("/Admin/Course", new { id = target }) : null;
        return Page();
    }
}
