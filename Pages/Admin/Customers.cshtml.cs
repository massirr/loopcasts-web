using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Customers (#94): find a customer to disable, enable or erase. Admin + Support (StaffService.PageDepartments).
public class CustomersModel : PageModel
{
    private readonly CustomerRemoval _customers;
    public CustomersModel(CustomerRemoval customers) => _customers = customers;

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public List<CustomerRemoval.Row> Rows { get; set; } = [];
    public int Total { get; set; }
    [TempData] public string? Message { get; set; }   // after an erase, the customer page sends you here

    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        (Rows, Total) = await _customers.SearchAsync(Q);
    }
}
