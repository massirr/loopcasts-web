using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

// /My — the customer's own subscriptions and invoices. [Authorize] = not logged in → login page first.
[Authorize]
public class MyModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;
    private readonly TeamSeats _seats;
    private readonly MemberService _members;
    private readonly Tickets _tickets;

    public MyModel(AppDbContext db, UserManager<IdentityUser> users, TeamSeats seats, MemberService members, Tickets tickets)
    {
        _db = db;
        _users = users;
        _seats = seats;
        _members = members;
        _tickets = tickets;
    }

    public string Email { get; set; } = "";
    public List<CustomerData.Subscription> Subscriptions { get; set; } = [];
    public List<Invoice> Invoices { get; set; } = [];
    public Dictionary<int, DateTime> Refunds { get; set; } = [];   // #188: orderId → refunded
    public List<TeamSeats.Licence> Licences { get; set; } = [];
    public List<Ticket> MyTickets { get; set; } = [];     // #96: their questions and our replies
    public List<Course> Watchable { get; set; } = [];     // #62: courses with lessons this member may open now

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }
    [TempData] public string? SetupUrl { get; set; }      // shown once, right after adding a NEW colleague

    public async Task OnGetAsync()
    {
        // The e-mail comes from the login cookie, never from the URL: you can only ever see your own data
        var user = await _users.GetUserAsync(User);
        Email = user?.Email ?? "";
        if (Email == "") return;

        Subscriptions = await CustomerData.SubscriptionsAsync(_db, Email);
        Invoices = await CustomerData.InvoicesAsync(_db, Email);
        Refunds = await CustomerData.RefundsAsync(_db, Invoices);
        Licences = await _seats.LicencesAsync(Email);
        MyTickets = await _tickets.ForCustomerAsync(Email);

        // Same rule as the lesson page itself (Subscription.Opens), so a link here never leads to "no access"
        Watchable = await CustomerData.WatchableAsync(_db, Subscriptions, DateOnly.FromDateTime(DateTime.UtcNow));
    }

    // The buyer's e-mail always comes from the login; TeamSeats checks it bought this order
    private async Task<string> MyEmailAsync() => (await _users.GetUserAsync(User))?.Email ?? "";

    public async Task<IActionResult> OnPostAddSeatAsync(int orderId, string? email)
    {
        if (!Input.IsEmail(email))
        {
            Error = "Enter a valid e-mail address.";
            return RedirectToPage();
        }

        var result = await _seats.AddAsync(orderId, await MyEmailAsync(), email);
        if (result.Error is not null)
        {
            Error = result.Error;
        }
        else
        {
            Message = $"{email.Trim()} now has access.";
            if (result.NewLogin is { } user)
            {
                var code = await _members.PasswordSetupCodeAsync(user);
                SetupUrl = Url.Page("/Account/ResetPassword", null, new { area = "Identity", code }, Request.Scheme);
            }
        }
        return RedirectToPage();   // Post-Redirect-Get
    }

    // #96: answer on an open ticket (there is no inbound e-mail); Tickets checks it is theirs
    public async Task<IActionResult> OnPostAnswerAsync(int id, string? message, [FromServices] AgentRunner agents)
    {
        var email = await MyEmailAsync();
        Error = await _tickets.AnswerAsync(id, email, await CustomerData.NameAsync(_db, email), message);
        if (Error is null)
        {
            Message = "Thanks, we have your answer. We reply within one working day.";
            _ = agents.Raise(CustomerServiceAgent.Event);   // #98: the ticket is New again: a fresh draft for Lotte
        }
        return RedirectToPage();   // no #tickets: the thanks (or the error) shows at the top
    }

    public async Task<IActionResult> OnPostRemoveSeatAsync(int orderId, int accountId)
    {
        Error = await _seats.RemoveAsync(orderId, await MyEmailAsync(), accountId);
        if (Error is null) Message = "Seat removed.";
        return RedirectToPage();
    }
}
