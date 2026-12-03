using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Newsletter (#87): Yasmine (Marketing) or an Admin writes a plain-text newsletter and sends it to the confirmed
// subscribers; below it, what went out before. The rules live in Services/Newsletter.
public class NewsletterModel : PageModel
{
    private readonly Newsletter _newsletter;
    private readonly AppDbContext _db;
    public NewsletterModel(Newsletter newsletter, AppDbContext db) => (_newsletter, _db) = (newsletter, db);

    [BindProperty] public string? Subject { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public int? DraftId { get; set; }   // #102: the Marketing agent's draft, opened from Approvals ("Change it first")
    public string? DraftMonth { get; set; }
    public Newsletter.Counts Counts { get; set; } = new(0, 0, 0);
    public List<SentNewsletter> History { get; set; } = [];
    [TempData] public string? Message { get; set; }
    public string? Error { get; set; }

    public async Task OnGetAsync(int? draft)
    {
        if (draft is { } id && await _db.Proposals.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id
                && p.Type == MarketingAgent.SendAction && p.Status == ProposalStatus.Pending) is { } p
            && Newsletter.ParseDraft(p.Payload) is { } d)
            (Subject, Text, DraftId, DraftMonth) = (d.Subject, d.Text, id, MarketingAgent.MonthName(p.Target));
        await LoadAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _newsletter.SendAsync(Subject, Text, Audit.Who(User), DateTime.UtcNow, DraftId);
        if (result.Error is not null)   // keep what they wrote
        {
            Error = result.Error;
            await LoadAsync();
            return Page();
        }
        Message = result.Done;
        return RedirectToPage();
    }

    private async Task LoadAsync() => (Counts, History) = (await _newsletter.CountsAsync(), await _newsletter.HistoryAsync());
}
