using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// Everything that must happen when an order is paid, in ONE place:
///   1. mark the order paid
///   2. create the invoice (unique number, VAT, billing details copied = snapshot)
///   3. create the account (with an end date)
/// All three are saved with ONE SaveChangesAsync → one database transaction:
/// either everything is saved, or nothing (no "paid but no invoice" half-states).
/// Called by: the mock checkout (/Pay), the admin fallback button, and the Stripe webhook.
/// </summary>
public class PaymentService
{
    private readonly AppDbContext _db;
    private readonly MemberService _members;
    private readonly N8nNotifier _n8n;
    private readonly ILogger<PaymentService> _logger;

    public PaymentService(AppDbContext db, MemberService members, N8nNotifier n8n, ILogger<PaymentService> logger)
    {
        _db = db;
        _members = members;
        _n8n = n8n;
        _logger = logger;
    }

    /// Returns false when the order doesn't exist, or its customer was erased (#94).
    public async Task<bool> MarkPaidAsync(int orderId)
    {
        var order = await _db.Orders.Include(o => o.Course).FirstOrDefaultAsync(o => o.Id == orderId);
        if (order is null) return false;
        if (CustomerRemoval.IsErased(order.Email))   // #94: paid after an erase: no login, account or mail for a dead address
        {
            _logger.LogWarning("Order {OrderId} was paid after its customer was erased: refund it in Stripe", order.Id);
            return false;
        }

        // paid twice (double click, webhook sent twice)? no 2nd invoice, no 2nd e-mail
        var invoice = order.IsPaid ? null : await RecordPaymentAsync(order);

        // 4. Login for the customer — AFTER the payment is safely saved: if this fails, the payment is not lost,
        //    and the next call (webhook retry) tries again because EnsureMemberAsync is idempotent.
        string? setupCode = null;
        IdentityUser? user = null;
        try
        {
            user = await _members.EnsureMemberAsync(order.Email);
            setupCode = await _members.SetupCodeIfNoPasswordAsync(user);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Order {OrderId} is paid, but creating the customer login failed", order.Id);
        }

        // #88: a login without a name gets one, once. A login from before #88 keeps the name it showed until now (its
        // previous paid order); a new login takes this order's name. Its own try: never costs the setup link above.
        if (user is not null)
        {
            try
            {
                var e = order.Email.ToLower();
                var shown = await _db.Orders.Where(o => o.Email.ToLower() == e && o.IsPaid && o.Id != order.Id)
                    .OrderByDescending(o => o.Id).Select(o => o.Name).FirstOrDefaultAsync();
                await _members.NameIfMissingAsync(user, string.IsNullOrWhiteSpace(shown) ? order.Name : shown);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Order {OrderId} is paid, but storing the account name failed", order.Id);
            }
        }

        // 5. Invoice e-mail via n8n (never throws). The set-password link goes to the order's own e-mail address.
        if (invoice is not null)
            await _n8n.InvoiceCreatedAsync(invoice, order.Email, setupCode);
        return true;
    }

    private async Task<Invoice> RecordPaymentAsync(Order order)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);

        // 1. Paid
        order.IsPaid = true;
        order.PaidAt = now;

        // 2. Invoice — every billing field is COPIED from the order (snapshot, see the ERD page)
        var plan = Plans.Find(order.PlanCode);
        var vat = VatCalculator.Calculate(order.Price, order.Country, order.IsCompany, order.VatCheckResult);
        var invoice = new Invoice
        {
            OrderId = order.Id,
            // #147: a simulated customer never takes a number from the real sequence (ADR 0007)
            Number = await NextInvoiceNumberAsync((Simulation.IsSimulated(order.Email) ? Simulation.InvoicePrefix : "") + $"{today.Year}-"),
            IssuedOn = today,
            Description = order.ProductName,   // "Single course: <title>" or the plan name
            BillingName = order.Name,
            BillingCompany = order.Company,
            BillingVatNumber = order.VatNumber,
            BillingAddress = order.Address,
            BillingCountry = order.Country,
            AmountExclVat = order.Price,
            VatRate = vat.Rate,
            VatAmount = vat.VatAmount,
            Total = vat.Total,
            ReverseCharge = vat.ReverseCharge,
            VatCheckResult = order.VatCheckResult,
            VatCheckedAt = order.VatCheckedAt,
            VatCheckName = order.VatCheckName,
        };
        _db.Invoices.Add(invoice);

        // 3. Account with an end date (team licence: the buyer's seat; the 4 other seats come later)
        _db.Accounts.Add(new Account
        {
            OrderId = order.Id,
            Email = order.Email,
            StartsOn = today,
            EndsOn = plan?.AccessMonths is int months ? today.AddMonths(months) : null,
            IsActive = true,
        });

        await _db.SaveChangesAsync();           // one transaction for all three
        _logger.LogInformation("Order {OrderId} paid → invoice {Number}", order.Id, invoice.Number);
        return invoice;
    }

    /// "2026-0001", "2026-0002", ... (simulated: "SIM-2026-0001"). The database has a UNIQUE index on Number,
    /// so two invoices can never get the same number (no more 2026-0029 twice).
    private async Task<string> NextInvoiceNumberAsync(string prefix)
    {
        var last = await _db.Invoices
            .Where(i => i.Number.StartsWith(prefix))
            .OrderByDescending(i => i.Number)
            .Select(i => i.Number)
            .FirstOrDefaultAsync();

        var next = last is null ? 1 : int.Parse(last[prefix.Length..]) + 1;
        return $"{prefix}{next:0000}";
    }
}
