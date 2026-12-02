using System.ComponentModel.DataAnnotations;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace LoopCastsWeb.Pages;

// #96: the contact form. Every question becomes a ticket for Support (Admin › Tickets). The chat's "Ask a person"
// opens it as /Contact?from=chat&q=<the question>. Works when n8n is down: nothing is sent, the ticket is stored.
[EnableRateLimiting(Tickets.RateLimit)]
public class ContactModel : PageModel
{
    private readonly Tickets _tickets;
    private readonly AppDbContext _db;
    public ContactModel(Tickets tickets, AppDbContext db) => (_tickets, _db) = (tickets, db);

    [BindProperty] public ContactInput Input { get; set; } = new();
    [BindProperty(SupportsGet = true)] public string? From { get; set; }   // "chat" = the assistant handed over
    [TempData] public string? Reference { get; set; }

    public class ContactInput
    {
        [Required(ErrorMessage = "Enter your name.")]
        [StringLength(Tickets.NameMax, ErrorMessage = "Keep your name under 100 characters.")]
        public string Name { get; set; } = "";

        [Required(ErrorMessage = "Enter your e-mail address.")]
        [EmailAddress(ErrorMessage = "Enter an e-mail address like name@company.com.")]
        [StringLength(254, ErrorMessage = "This e-mail address is too long.")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Enter a subject.")]
        [StringLength(Tickets.SubjectMax, ErrorMessage = "Keep the subject under 120 characters.")]
        public string Subject { get; set; } = "";

        [Required(ErrorMessage = "Write your question.")]
        [StringLength(Tickets.MessageMax, ErrorMessage = "Keep your question under 4000 characters.")]
        public string Message { get; set; } = "";
    }

    public async Task OnGetAsync(string? q)
    {
        if (User.Identity?.IsAuthenticated == true && User.Identity.Name is { } email)
            (Input.Email, Input.Name) = (email, await CustomerData.StoredNameAsync(_db, email) ?? "");
        if (From == Ticket.Chat && !string.IsNullOrWhiteSpace(q))
            (Input.Subject, Input.Message) = ("Question from the chat", Tickets.Mask(q.Length > Tickets.MessageMax ? q[..Tickets.MessageMax] : q));
    }

    public async Task<IActionResult> OnPostAsync([FromServices] AgentRunner? agents = null)
    {
        // logged in: the ticket is theirs, whatever the form says (it shows on their /My). Logged out: unverified,
        // like any contact form; the reply only goes to that address.
        if (User.Identity?.IsAuthenticated == true && User.Identity.Name is { } login)
        {
            Input.Email = login;
            ModelState.Remove("Input.Email");
        }
        if (ModelState.GetFieldValidationState("Input.Email") == ModelValidationState.Valid && !Services.Input.IsEmail(Input.Email))
            ModelState.AddModelError("Input.Email", "Enter an e-mail address like name@company.com.");   // "a@b" passes [EmailAddress]
        if (!ModelState.IsValid) return Page();
        var ticket = await _tickets.OpenAsync(Input.Name, Input.Email, Input.Subject, Input.Message, From ?? Ticket.Form);
        Reference = ticket.Reference;
        _ = agents?.Raise(CustomerServiceAgent.Event);   // #98: Lotte's agent drafts a reply in the background (null: unit test)
        return RedirectToPage();
    }
}
