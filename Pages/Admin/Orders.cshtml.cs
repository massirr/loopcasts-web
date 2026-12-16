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
    private readonly StripeService _stripe;

    public OrdersModel(AppDbContext db, PaymentService payments, StripeService stripe)
    {
        _db = db;
        _payments = payments;
        _stripe = stripe;
    }

    public List<Order> Orders { get; set; } = [];
    public int Total { get; set; }
    public int Waiting { get; set; }
    public int RefundsFailed { get; set; }   // #214
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    /// #214: money actions (retry a refund, close it by hand) are for Finance and Admin; Support only sees the status.
    public bool MayRefund => User.IsInRole(StaffService.Finance) || User.IsInRole(StaffService.Admin);

    // #92: filters are GET parameters (?q=…&status=waiting), so a filtered list is a link you can share.
    // [BindProperty(SupportsGet = true)] = fill this property from the query string, like a binding in WPF.
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    public static readonly string[] Statuses = ["waiting", "paid", "refunded", "refund-failed"];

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
            "refunded" => q.Where(o => o.RefundedAt != null && o.RefundFailedAt == null),
            "refund-failed" => q.Where(o => o.RefundedAt != null && o.RefundFailedAt != null),   // #214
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
        RefundsFailed = await _db.Orders.CountAsync(o => o.RefundedAt != null && o.RefundFailedAt != null);
    }

    // #214: try the approved refund at Stripe again. Same idempotency key per order, so Stripe never refunds twice.
    public async Task<IActionResult> OnPostRetryRefundAsync(int id)
    {
        if (!MayRefund) return Forbid();
        if (await FailedRefundAsync(id) is not { } order) return NotFound();
        var ok = false;
        try { ok = await _stripe.RefundAsync(order); }
        catch (HttpRequestException) { }   // Stripe unreachable: same as a refusal, the order stays "Refund failed"
        // Someone closed it by hand while Stripe was busy: theirs wins, nothing more to record here (review)
        if (await _db.Orders.AsNoTracking().AnyAsync(o => o.Id == id && o.RefundFailedAt == null))
            return RedirectToPage(new { status = "refund-failed" });
        order.RefundFailedAt = ok ? null : DateTime.UtcNow;   // still failed: the time of the latest try
        await _db.SaveChangesAsync();
        await Audit.WriteAsync(_db, Audit.Who(User), ok ? "stripe.refund" : "order.refund-failed", $"order {order.Id}",
            ok ? "Refunded at Stripe (retry)." : "Retry: Stripe didn't refund it.");
        if (ok) Message = $"Order {order.Id} is refunded at Stripe.";
        else Error = _stripe.Enabled
            // Stripe repeats its first answer to the same refund for about a day (idempotency key), so a fix made in the
            // dashboard may not show here yet: refund it there, then "Refunded in Stripe dashboard"
            ? $"Stripe didn't refund order {order.Id} again. Refund it in the Stripe dashboard, then mark it refunded here."
            : $"Stripe isn't connected here, so order {order.Id} can't be retried. Refund it in the Stripe dashboard.";
        return RedirectToPage(new { status = "refund-failed" });
    }

    // #214: Finance refunded it in the Stripe dashboard: close it here, with who said so in the audit log
    public async Task<IActionResult> OnPostRefundDoneAsync(int id)
    {
        if (!MayRefund) return Forbid();
        if (await FailedRefundAsync(id) is not { } order) return NotFound();
        order.RefundFailedAt = null;
        await _db.SaveChangesAsync();
        await Audit.WriteAsync(_db, Audit.Who(User), "order.refund-manual", $"order {order.Id}", "Refunded in the Stripe dashboard.");
        Message = $"Order {order.Id} is marked refunded.";
        return RedirectToPage(new { status = "refund-failed" });
    }

    private Task<Order?> FailedRefundAsync(int id) =>
        _db.Orders.FirstOrDefaultAsync(o => o.Id == id && o.RefundedAt != null && o.RefundFailedAt != null);

    // POST /Admin/Orders?handler=MarkPaid&id=3 → fallback for customers who pay by bank transfer
    public async Task<IActionResult> OnPostMarkPaidAsync(int id)
    {
        // Your 4 lines now live in Services/PaymentService.cs, shared with /Pay (and the Stripe webhook)
        if (!await _payments.MarkPaidAsync(id)) return NotFound();
        return RedirectToPage();   // back to the list (Post-Redirect-Get)
    }
}
