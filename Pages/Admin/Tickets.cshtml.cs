using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Tickets (#96): the support board. Admin + Support (StaffService.PageDepartments).
// Columns per status; in each column the oldest unanswered first. Filters are GET parameters (#92).
public class TicketsModel : PageModel
{
    private readonly Tickets _tickets;
    public TicketsModel(Tickets tickets) => _tickets = tickets;

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Source { get; set; }
    public List<Ticket> All { get; set; } = [];
    public const int ClosedShown = 20;

    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        All = await _tickets.BoardAsync(Source, Q);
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
