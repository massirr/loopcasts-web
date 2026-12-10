using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Tickets (#96): the support board. Admin + Support (StaffService.PageDepartments).
// Columns per status; in each column the oldest unanswered first. Filters are GET parameters (#92).
public class TicketsModel : PageModel
{
    private readonly Tickets _tickets;
    private readonly AppDbContext _db;
    public TicketsModel(Tickets tickets, AppDbContext db) => (_tickets, _db) = (tickets, db);

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Source { get; set; }
    public List<Ticket> All { get; set; } = [];
    public List<FaqEntry> Faq { get; set; } = [];   // #164: what Marieke approved for the chat's FAQ
    [TempData] public string? Message { get; set; }
    public const int ClosedShown = 20;

    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        All = await _tickets.BoardAsync(Source, Q);
        Faq = await _db.FaqEntries.AsNoTracking().OrderBy(f => f.Id).ToListAsync();
    }

    /// #164: only an Admin takes an entry out of the public FAQ again (Support sees the list).
    public async Task<IActionResult> OnPostRemoveFaqAsync(int id)
    {
        if (!User.IsInRole(StaffService.Admin)) return Forbid();
        Message = await Services.Faq.RemoveAsync(_db, id, Audit.Who(User)) ?? "Removed from the chat's FAQ.";
        return RedirectToPage(null, null, new { Q, Source }, "faq-title");
    }

    /// The column's cards: oldest waiting first; Closed = the most recent ones only.
    public List<Ticket> Column(TicketStatus status)
    {
        var cards = All.Where(t => t.Status == status);
        return status == TicketStatus.Closed ? cards.OrderByDescending(t => t.WaitingSince).Take(ClosedShown).ToList() : cards.ToList();
    }

    /// "3 h", "2 days": how long the customer has been waiting.
    public static string Age(DateTime sinceUtc, DateTime nowUtc) => (nowUtc - sinceUtc) switch
    {
        var d when d.TotalHours < 1 => "under an hour",
        var d when d.TotalHours < 48 => $"{(int)d.TotalHours} h",
        var d => $"{(int)d.TotalDays} days",
    };
}
