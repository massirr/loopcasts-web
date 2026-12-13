using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Invoices — replaces "Facturen 2026.xlsx" + summing green rows by hand
public class InvoicesModel : PageModel
{
    private readonly AppDbContext _db;
    public InvoicesModel(AppDbContext db) => _db = db;

    public List<Invoice> Invoices { get; set; } = [];
    public Dictionary<int, DateTime> Refunds { get; set; } = [];   // #188: orderId → refunded
    public List<Account> Accounts { get; set; } = [];
    public const int Shown = 50;   // #165: the first 50 of each list; search or filter for the rest
    public int InvoiceTotal { get; set; }
    public int AccountTotal { get; set; }
    public DateOnly Today { get; set; }
    public decimal MonthRevenue { get; set; }
    public int MonthInvoices { get; set; }

    // #92: filters are GET parameters (?q=…&show=month&accounts=ending), checked here; unknown = all
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Show { get; set; }
    [BindProperty(SupportsGet = true, Name = "accounts")] public string? AccountFilter { get; set; }
    public static readonly string[] Shows = ["month", "reverse"];

    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        if (!Shows.Contains(Show)) Show = null;
        if (!CustomerData.AccountFilters.Contains(AccountFilter)) AccountFilter = null;
        Today = Dashboard.Today(DateTime.UtcNow);   // Brussels date, also on a UTC server
        var month = new DateOnly(Today.Year, Today.Month, 1);
        var next = month.AddMonths(1);
        var like = $"%{Q}%";

        var thisMonth = await Simulation.Real(_db.Invoices.AsNoTracking()).Where(i => i.IssuedOn >= month && i.IssuedOn < next).Select(i => i.AmountExclVat).ToListAsync();   // #147: real income
        (MonthRevenue, MonthInvoices) = (thisMonth.Sum(), thisMonth.Count);   // summed in C#: SQLite can't SUM decimals

        var invoices = _db.Invoices.AsNoTracking();
        if (Show == "month") invoices = invoices.Where(i => i.IssuedOn >= month && i.IssuedOn < next);
        if (Show == "reverse") invoices = invoices.Where(i => i.ReverseCharge);
        if (Q is not null)
            invoices = invoices.Where(i => EF.Functions.Like(i.Number, like) || EF.Functions.Like(i.BillingName, like)
                || EF.Functions.Like(i.BillingCompany ?? "", like) || EF.Functions.Like(i.BillingVatNumber ?? "", like));
        InvoiceTotal = await invoices.CountAsync();
        Invoices = await invoices.OrderByDescending(i => i.Number).Take(Shown).ToListAsync();
        Refunds = await CustomerData.RefundsAsync(_db, Invoices);

        var accounts = CustomerData.FilterAccounts(_db.Accounts.AsNoTracking(), AccountFilter, Q, Today);
        AccountTotal = await accounts.CountAsync();
        Accounts = await accounts.OrderByDescending(a => a.IsActive).ThenBy(a => a.EndsOn).Take(Shown).ToListAsync();   // active first
    }

    [TempData] public string? Message { get; set; }

    // Button "Run expiry check now" (the same check also runs automatically every 24h)
    public async Task<IActionResult> OnPostRunExpiryAsync()
    {
        var count = await AccountExpiry.RunAsync(_db);
        Message = $"Expiry check done: {count} account(s) deactivated.";
        return RedirectToPage();
    }
}
