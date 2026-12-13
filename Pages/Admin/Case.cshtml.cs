using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// #160: one case and its whole timeline, written by the site (Cases): who did which step when, and its requests to
// Marieke. #199: Admin, or a person of the case's department (Cases.MaySpeak, checked on every handler; another
// department's case is "not found"). Deciding a request stays with Approvals (MayDecide: the gate is Marieke's). #189: a request still waiting shows its Approvals card here,
// and deciding here runs the same Approvals checks, then comes back to this case. #197: a question an agent asked
// (ask_question) shows here with an answer box; a note on an open case wakes its agent. Cases checks who may.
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
    public CaseEvent? Question { get; private set; }                // #197: the question it waits on, if any

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        await _approvals.ExpireAsync();   // like Approvals: a request past its days shows as expired, not as live buttons
        if (await Cases.TimelineAsync(_db, id) is not { } found || !Cases.MaySpeak(User, found.Case.Department)) return NotFound();
        (Case, Requests) = found;
        if (Cases.Suggested(Case) is { } s && Approvals.Catalogue.TryGetValue(s.Type, out var action))
            Suggestion = $"{action.Title}: {await action.Describe(_db, s.Target)}";
        var (kind, target) = Cases.Subject(Case.About);
        AboutLink = kind == "ticket" && StaffService.MayOpen(User, "/Admin/Ticket") ? Url.Page("/Admin/Ticket", new { id = target })
            : kind.StartsWith("course.") && StaffService.MayOpen(User, "/Admin/Course") ? Url.Page("/Admin/Course", new { id = target }) : null;
        var pending = Requests.Where(p => p.Status == ProposalStatus.Pending).ToList();
        var names = await _approvals.NamesAsync(pending);
        Waiting = [.. pending.Select(p => new RequestCard(p, names[p.Id]))];
        Question = await Cases.QuestionAsync(_db, Case);
        return Page();
    }

    public async Task<IActionResult> OnPostApproveAsync(int id, int request) => !await MineAsync(id) ? NotFound()
        : Done(id, await OfThisCaseAsync(id, request) ?? await _approvals.ApproveAsync(request, User));

    public async Task<IActionResult> OnPostRejectAsync(int id, int request, string? note) => !await MineAsync(id) ? NotFound()
        : Done(id, await OfThisCaseAsync(id, request) ?? await _approvals.RejectAsync(request, User, note));

    public async Task<IActionResult> OnPostAnswerAsync(int id, int question, string? answer) => !await MineAsync(id) ? NotFound()
        : Done(id, new(await Cases.AnswerAsync(_db, id, question, answer, User), "Answered: the case is back with its agent."));

    public async Task<IActionResult> OnPostNoteAsync(int id, string? note)
    {
        if (!await MineAsync(id)) return NotFound();
        var waits = await _db.Cases.AnyAsync(c => c.Id == id && c.Stage == CaseStage.WaitingForMarieke);   // review #197: say it right
        return Done(id, new(await Cases.NoteAsync(_db, id, note, User),
            waits ? "Noted: the agent sees it when the case comes back to it." : "Noted: the agent sees it on its next look."));
    }

    /// #199: the case exists and is this person's to see (Admin, or its department)
    private async Task<bool> MineAsync(int id) =>
        await _db.Cases.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Department }).FirstOrDefaultAsync() is { } c
        && Cases.MaySpeak(User, c.Department);

    /// Decide here only this case's own requests (another case's request is decided on its own page or in Approvals).
    private async Task<Approvals.Outcome?> OfThisCaseAsync(int id, int request) =>
        await _db.Proposals.AnyAsync(p => p.Id == request && p.CaseId == id) ? null : new("That request is not part of this case.");

    private IActionResult Done(int id, Approvals.Outcome outcome)
    {
        (Error, Message) = (outcome.Error, outcome.Error is null ? outcome.Done : null);
        return RedirectToPage(new { id });   // Post-Redirect-Get, back to this case
    }
}
