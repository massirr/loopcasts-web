using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Newsletter (#87): Yasmine (Marketing) or an Admin writes a plain-text newsletter and sends it to the confirmed
// subscribers; below it, what went out before. The rules live in Services/Newsletter.
public class NewsletterModel : PageModel
{
    private readonly Newsletter _newsletter;
    public NewsletterModel(Newsletter newsletter) => _newsletter = newsletter;

    [BindProperty] public string? Subject { get; set; }
    [BindProperty] public string? Text { get; set; }
    public Newsletter.Counts Counts { get; set; } = new(0, 0, 0);
    public List<SentNewsletter> History { get; set; } = [];
    [TempData] public string? Message { get; set; }
    public string? Error { get; set; }

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        var result = await _newsletter.SendAsync(Subject, Text, User, DateTime.UtcNow);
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
