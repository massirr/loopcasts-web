using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace LoopCastsWeb.Pages;

// #87: the footer's subscribe form posts here; the links in the mails come here too:
//   /Newsletter/Confirm?token=…  (a Confirm button: double opt-in)   /Newsletter/Unsubscribe?token=…  (one click, no login)
// The same answer for every address, so the page never tells who is on the list. POSTs share /Contact's limit per IP.
[EnableRateLimiting(Tickets.RateLimit)]
public class NewsletterModel : PageModel
{
    private readonly Newsletter _newsletter;
    public NewsletterModel(Newsletter newsletter) => _newsletter = newsletter;

    [BindProperty] public string? Email { get; set; }
    [TempData] public string? Outcome { get; set; }
    public string? Error { get; set; }
    public string? ConfirmToken { get; set; }   // GET /Newsletter/Confirm: the button that confirms

    public const string Sent = "sent", Confirmed = "confirmed", Unsubscribed = "unsubscribed", BadLink = "bad-link";

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        Email = Email?.Trim();
        if (!Input.IsEmail(Email) || Email.Length > 254)
        {
            Error = "Enter an e-mail address like name@company.com.";
            return Page();
        }
        await _newsletter.SubscribeAsync(Email, DateTime.UtcNow);
        Outcome = Sent;
        return RedirectToPage();
    }

    /// The link in the mail only shows a Confirm button: a mail scanner that opens links confirms nothing (double opt-in).
    public void OnGetConfirm(string? token) => ConfirmToken = token ?? "";

    public async Task<IActionResult> OnPostConfirmAsync(string? token)
    {
        Outcome = await _newsletter.ConfirmAsync(token, DateTime.UtcNow) ? Confirmed : BadLink;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetUnsubscribeAsync(string? token)
    {
        Outcome = await _newsletter.UnsubscribeAsync(token, DateTime.UtcNow) ? Unsubscribed : BadLink;
        return RedirectToPage();   // the token leaves the address bar (and the browser history)
    }
}
