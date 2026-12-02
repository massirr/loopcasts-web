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
    public List<Account> Accounts { get; set; } = [];
    public DateOnly Today { get; set; }
    public decimal MonthRevenue { get; set; }
    public int MonthInvoices { get; set; }

    // #92: filters are GET parameters (?q=…&show=month&accounts=ending), checked here; unknown = all
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Show { get; set; }
    [BindProperty(SupportsGet = true, Name = "accounts")] public string? AccountFilter { get; set; }
    public static readonly string[] Shows = ["month", "reverse"], AccountFilters = ["active", "ending", "ended"];
    public const int EndingDays = 30;

    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        if (!Shows.Contains(Show)) Show = null;
        if (!AccountFilters.Contains(AccountFilter)) AccountFilter = null;
        Today = Dashboard.Today(DateTime.UtcNow);   // Brussels date, also on a UTC server
        var month = new DateOnly(Today.Year, Today.Month, 1);
        var next = month.AddMonths(1);
        var like = $"%{Q}%";

        var thisMonth = await _db.Invoices.AsNoTracking().Where(i => i.IssuedOn >= month && i.IssuedOn < next).Select(i => i.AmountExclVat).ToListAsync();
        (MonthRevenue, MonthInvoices) = (thisMonth.Sum(), thisMonth.Count);   // summed in C#: SQLite can't SUM decimals

        var invoices = _db.Invoices.AsNoTracking();
        if (Show == "month") invoices = invoices.Where(i => i.IssuedOn >= month && i.IssuedOn < next);
        if (Show == "reverse") invoices = invoices.Where(i => i.ReverseCharge);
        if (Q is not null)
            invoices = invoices.Where(i => EF.Functions.Like(i.Number, like) || EF.Functions.Like(i.BillingName, like)
                || EF.Functions.Like(i.BillingCompany ?? "", like) || EF.Functions.Like(i.BillingVatNumber ?? "", like));
        Invoices = await invoices.OrderByDescending(i => i.Number).ToListAsync();

        var accounts = _db.Accounts.AsNoTracking();
        var soon = Today.AddDays(EndingDays);
        accounts = AccountFilter switch
        {
            "active" => accounts.Where(a => a.IsActive && (a.EndsOn == null || a.EndsOn >= Today)),
            "ending" => accounts.Where(a => a.IsActive && a.EndsOn >= Today && a.EndsOn <= soon),
            "ended" => accounts.Where(a => !a.IsActive || a.EndsOn < Today),
            _ => accounts,
        };
        if (Q is not null) accounts = accounts.Where(a => EF.Functions.Like(a.Email, like));
        Accounts = await accounts.OrderBy(a => a.EndsOn).ToListAsync();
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
