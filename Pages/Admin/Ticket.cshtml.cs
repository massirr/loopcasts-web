using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Ticket?id=… (#96): one ticket: the conversation, a reply (mailed through n8n), and beside it the customer's
// plans and orders, so Lotte answers without looking them up. Admin + Support. The rules live in Services/Tickets.
public class TicketModel : PageModel
{
    private readonly Tickets _tickets;
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;
    public TicketModel(Tickets tickets, AppDbContext db, UserManager<IdentityUser> users) => (_tickets, _db, _users) = (tickets, db, users);

    public Ticket Ticket { get; set; } = null!;
    public List<CustomerData.Subscription> Plans { get; set; } = [];
    public List<Order> Orders { get; set; } = [];
    public string? CustomerId { get; set; }   // their customer login, for the link to Admin › Customer
    public bool HasLogin { get; set; }        // any login (a colleague can ask a question too)
    public Tickets.Draft? Draft { get; set; }   // #98: the agent's reply waiting in Approvals, in the reply box to edit
    public string? DraftReason { get; set; }
    public CustomerServiceAgent.Assessment Assessment { get; set; } = null!;   // #98: needs a person, refund
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (await _tickets.FindAsync(id) is not { } ticket) return NotFound();
        Ticket = ticket;
        var draft = await _db.Proposals.AsNoTracking().Where(p => p.Type == "ticket.reply" && p.Target == id.ToString()
            && p.Status == ProposalStatus.Pending).OrderByDescending(p => p.Id).FirstOrDefaultAsync();
        (Draft, DraftReason) = (draft is null ? null : Tickets.ParseDraft(draft.Payload), draft?.Reason);
        Assessment = CustomerServiceAgent.Assess(ticket);
        Plans = await CustomerData.SubscriptionsAsync(_db, ticket.Email);
        var e = ticket.Email.ToLower();
        Orders = await _db.Orders.AsNoTracking().Where(o => o.Email.ToLower() == e).OrderByDescending(o => o.Id).Take(10).ToListAsync();
        if (await _users.FindByEmailAsync(ticket.Email) is { } user)
            (HasLogin, CustomerId) = (true, await CustomerRemoval.IsStaffAsync(_db, user.Id) ? null : user.Id);
        return Page();
    }

    public async Task<IActionResult> OnPostReplyAsync(int id, string? message, TicketStatus next)
    {
        var (error, emailed) = await _tickets.ReplyAsync(id, message, next, User);
        (Error, Message) = (error, error is not null ? null
            : emailed ? "Reply sent by e-mail." : "Reply saved, but n8n didn't take the e-mail: the customer sees it on My courses only.");
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostStatusAsync(int id, TicketStatus status)
    {
        Error = await _tickets.SetStatusAsync(id, status, User);
        Message = Error is null ? $"Moved to {Tickets.Label(status)}." : null;
        return RedirectToPage(new { id });
    }
}
