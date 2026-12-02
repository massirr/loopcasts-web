using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Areas.Identity.Pages.Account.Manage;

// Account settings › Name and e-mail. Replaces the Identity package's Index page (username + phone, not used here):
// #88 adds the account's own name. The e-mail form still posts to the package's Email page.
[Authorize]
public class IndexModel : PageModel
{
    private readonly UserManager<IdentityUser> _users;
    private readonly MemberService _members;
    private readonly AppDbContext _db;

    public IndexModel(UserManager<IdentityUser> users, MemberService members, AppDbContext db)
    {
        _users = users;
        _members = members;
        _db = db;
    }

    public string Username { get; set; } = "";
    [BindProperty] public string? Name { get; set; }
    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await _users.GetUserAsync(User);
        if (user is null) return Challenge();
        Username = user.Email ?? "";
        Name = await CustomerData.StoredNameAsync(_db, Username);   // what the header shows today
        return Page();
    }

    // Only the signed-in user's own login (from the cookie, never from the form)
    public async Task<IActionResult> OnPostNameAsync()
    {
        var user = await _users.GetUserAsync(User);
        if (user is null) return Challenge();

        if (await _members.SetNameAsync(user, Name) is { } problem)
        {
            ModelState.AddModelError(nameof(Name), problem);
            Username = user.Email ?? "";
            return Page();
        }
        StatusMessage = "Your name is saved.";
        return RedirectToPage();   // Post-Redirect-Get: the header reads the new name on the next request
    }
}
