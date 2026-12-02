using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Customer?id=… (#94): one customer: orders, accounts, team seats; Disable / Enable / Erase.
// The rules live in CustomerRemoval (server-side, audit-logged); this page only calls them.
public class CustomerModel : PageModel
{
    private readonly CustomerRemoval _customers;
    public CustomerModel(CustomerRemoval customers) => _customers = customers;

    public CustomerRemoval.Customer Customer { get; set; } = null!;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public static string State(Models.Account a, DateOnly today) => a.IsActive ? "Active" : a.EndsOn < today ? "Ended" : "Off";

    public async Task<IActionResult> OnGetAsync(string? id)
    {
        if (await _customers.FindAsync(id) is not { } customer) return NotFound();   // unknown, or a staff login
        Customer = customer;
        return Page();
    }

    public async Task<IActionResult> OnPostDisableAsync(string id) => Done(await _customers.DisableAsync(id, User), id);

    public async Task<IActionResult> OnPostEnableAsync(string id) => Done(await _customers.EnableAsync(id, User), id);

    public async Task<IActionResult> OnPostEraseAsync(string id, string? confirmEmail)
    {
        var result = await _customers.EraseAsync(id, confirmEmail, User);
        if (result.Error is not null) return Done(result, id);
        Message = result.Done;
        return RedirectToPage("/Admin/Customers");   // the customer no longer exists
    }

    private IActionResult Done(CustomerRemoval.Result result, string id)
    {
        (Error, Message) = (result.Error, result.Error is null ? result.Done : null);
        return RedirectToPage(new { id });   // Post-Redirect-Get
    }
}
