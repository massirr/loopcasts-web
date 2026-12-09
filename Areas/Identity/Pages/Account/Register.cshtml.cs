using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Areas.Identity.Pages.Account;

/// #167: replaces Identity UI's own RegisterModel. That one carries [AllowAnonymous], which beat the AdminOnly
/// convention in Program.cs, so the "New staff account" form was open to anyone (and signed the new login in, with no
/// department). Staff are added in Admin › People (Invite), so this page only sends an Admin there; the AdminOnly policy
/// refuses everyone else before a handler runs.
public class RegisterModel : PageModel
{
    public IActionResult OnGet() => RedirectToPage("/Admin/People", new { area = "" });
    public IActionResult OnPost() => OnGet();
}
