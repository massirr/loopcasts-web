using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// URL: /Admin/Orders  (the folder name becomes part of the URL)
public class OrdersModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly PaymentService _payments;

    public OrdersModel(AppDbContext db, PaymentService payments)
    {
        _db = db;
        _payments = payments;
    }

    public List<Order> Orders { get; set; } = [];
    public int Total { get; set; }
    public int Waiting { get; set; }

    // #92: filters are GET parameters (?q=…&status=waiting), so a filtered list is a link you can share.
    // [BindProperty(SupportsGet = true)] = fill this property from the query string, like a binding in WPF.
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    public static readonly string[] Statuses = ["waiting", "paid", "refunded"];

    // GET /Admin/Orders → the orders, newest first, filtered on the server (an unknown status = all)
    public async Task OnGetAsync()
    {
        Q = Input.Search(Q);
        if (!Statuses.Contains(Status)) Status = null;

        var q = _db.Orders.AsNoTracking();
        q = Status switch   // #188: a refunded order is no longer "paid"
        {
            "waiting" => q.Where(o => !o.IsPaid),
            "paid" => q.Where(o => o.IsPaid && o.RefundedAt == null),
            "refunded" => q.Where(o => o.RefundedAt != null),
            _ => q,
        };
        if (Q is not null)
        {
            var like = $"%{Q}%";
            var id = int.TryParse(Q.TrimStart('#'), out var n) ? n : -1;
            q = q.Where(o => o.Id == id || EF.Functions.Like(o.Name, like) || EF.Functions.Like(o.Email, like)
                || EF.Functions.Like(o.Company ?? "", like) || EF.Functions.Like(o.VatNumber ?? "", like));
        }
        Orders = await q.OrderByDescending(o => o.Id).ToListAsync();
        Total = await _db.Orders.CountAsync();
        Waiting = await _db.Orders.CountAsync(o => !o.IsPaid);
    }

    // POST /Admin/Orders?handler=MarkPaid&id=3 → fallback for customers who pay by bank transfer
    public async Task<IActionResult> OnPostMarkPaidAsync(int id)
    {
        // Your 4 lines now live in Services/PaymentService.cs, shared with /Pay (and the Stripe webhook)
        if (!await _payments.MarkPaidAsync(id)) return NotFound();
        return RedirectToPage();   // back to the list (Post-Redirect-Get)
    }
}
