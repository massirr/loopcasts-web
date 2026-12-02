using System.Globalization;
using System.Text;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #97: Admin › Finance. Stripe payments and refunds come in daily (FinanceSyncService, or "Sync now"); each payment
/// is checked against its invoice; income per month and the comparisons are computed here, never typed.
/// Amounts come only from Stripe (cents) and the invoices (euro). The pure functions below have unit tests.
/// </summary>
public class Finance
{
    private readonly AppDbContext _db;
    private readonly StripeService _stripe;
    private readonly string _site;   // whose Checkout sessions are ours: host:port of App:BaseUrl, like the e-mail links
    public Finance(AppDbContext db, StripeService stripe, IConfiguration config) => (_db, _stripe, _site) =
        (db, stripe, new Uri(config["App:BaseUrl"] is { Length: > 0 } url ? url : "http://localhost:5180").Authority);

    public const string SyncAction = "finance.sync";
    public bool StripeOn => _stripe.Enabled;

    public static long Cents(decimal euro) => (long)Math.Round(euro * 100m, MidpointRounding.AwayFromZero);
    public static decimal Euro(long cents) => cents / 100m;
    public static string Money(decimal euro) => "€" + euro.ToString("0.00", CultureInfo.InvariantCulture);

    /// Pulls in what Stripe has since the newest stored one (a day back: a session paid late). Twice = nothing twice.
    public async Task<string> SyncAsync(string actor)
    {
        if (!_stripe.Enabled) return "Stripe isn't connected (no Stripe:SecretKey), so there is nothing to sync.";
        var latest = await _db.StripeTransactions.MaxAsync(t => (DateTime?)t.CreatedAt);
        var fetched = await _stripe.TransactionsAsync(latest?.AddDays(-1), _site);
        if (fetched is null)
        {
            Audit.Add(_db, actor, SyncAction, "stripe", "failed");
            await _db.SaveChangesAsync();
            return "Stripe didn't answer: nothing changed. The next sync tries again.";
        }
        // a refund is ours only when it gives back one of our payments (stored before, or in this answer)
        var ours = (await _db.StripeTransactions.Where(t => t.Kind == StripeTransaction.Payment && t.PaymentIntent != null)
            .Select(t => t.PaymentIntent!).ToListAsync()).ToHashSet();
        ours.UnionWith(fetched.Where(t => t.Kind == StripeTransaction.Payment).Select(t => t.PaymentIntent).OfType<string>());
        fetched = fetched.Where(t => t.Kind == StripeTransaction.Payment || t.PaymentIntent is { } pi && ours.Contains(pi)).ToList();
        var ids = fetched.Select(t => t.StripeId).ToList();
        var known = (await _db.StripeTransactions.Where(t => ids.Contains(t.StripeId)).Select(t => t.StripeId).ToListAsync()).ToHashSet();
        var added = fetched.Where(t => known.Add(t.StripeId)).ToList();   // Add = false: stored before (or twice in this answer)
        _db.StripeTransactions.AddRange(added);
        Audit.Add(_db, actor, SyncAction, "stripe", $"ok: {added.Count} new");
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) { return "Another sync ran at the same moment: nothing is lost, the list below is up to date."; }   // unique StripeId
        return $"Synced with Stripe: {added.Count} new payment(s) or refund(s).";
    }

    public static Task<DateTime?> LastSyncAsync(AppDbContext db) => db.AuditEntries.AsNoTracking()
        .Where(a => a.Action == SyncAction && a.Result.StartsWith("ok")).MaxAsync(a => (DateTime?)a.At);

    // ---- reconciliation -------------------------------------------------------------------------------------------

    public enum Problem { PaymentWithoutInvoice, InvoiceWithoutPayment, AmountDiffers, RefundWithoutCreditNote }
    public record Mismatch(Problem Problem, string Text);
    public static string Label(Problem p) => p switch
    {
        Problem.PaymentWithoutInvoice => "Payment without invoice",
        Problem.InvoiceWithoutPayment => "Invoice without payment",
        Problem.AmountDiffers => "Amount differs",
        _ => "Refund without credit note",
    };
    /// An invoice paid through Stripe Checkout: its order's PaymentId is the session id.
    public record PaidInvoice(string Number, string SessionId, decimal Total, DateTime PaidAt);

    /// Each Stripe payment ↔ exactly one invoice with the same amount in euro. Invoices paid after the last sync wait
    /// for the next one (no false alarm); never synced = nothing to compare. Credit notes don't exist yet, so every
    /// refund needs one by hand.
    public static List<Mismatch> Reconcile(IReadOnlyList<StripeTransaction> stripe, IReadOnlyList<PaidInvoice> invoices, DateTime? syncedAt)
    {
        var result = new List<Mismatch>();
        if (syncedAt is null) return result;
        var payments = stripe.Where(t => t.Kind == StripeTransaction.Payment).ToList();
        var paid = payments.Select(p => p.StripeId).ToHashSet();
        var bySession = invoices.ToLookup(i => i.SessionId);

        foreach (var p in payments.OrderBy(p => p.CreatedAt))
        {
            var matches = bySession[p.StripeId].ToList();
            if (matches.Count == 0)
                result.Add(new(Problem.PaymentWithoutInvoice, $"Stripe payment of {StripeMoney(p)} on {Day(p.CreatedAt)} has no invoice."));
            else if (p.Currency != "eur" || p.AmountCents != Cents(matches[0].Total))
                result.Add(new(Problem.AmountDiffers, $"Invoice {matches[0].Number} is {Money(matches[0].Total)}, Stripe received {StripeMoney(p)}."));
        }
        foreach (var i in invoices.Where(i => i.PaidAt <= syncedAt && !paid.Contains(i.SessionId)).OrderBy(i => i.PaidAt))
            result.Add(new(Problem.InvoiceWithoutPayment, $"Invoice {i.Number} ({Money(i.Total)}) has no Stripe payment."));

        var byIntent = payments.Where(p => p.PaymentIntent is not null).ToLookup(p => p.PaymentIntent!);
        foreach (var r in stripe.Where(t => t.Kind == StripeTransaction.Refund).OrderBy(r => r.CreatedAt))
        {
            var number = r.PaymentIntent is null ? null
                : byIntent[r.PaymentIntent].SelectMany(p => bySession[p.StripeId]).Select(i => i.Number).FirstOrDefault();
            result.Add(new(Problem.RefundWithoutCreditNote,
                $"Refund of {StripeMoney(r)} on {Day(r.CreatedAt)}{(number is null ? "" : $" for invoice {number}")}: make a credit note by hand."));
        }
        return result;
    }

    public static async Task<List<Mismatch>> MismatchesAsync(AppDbContext db)
    {
        var stripe = await db.StripeTransactions.AsNoTracking().ToListAsync();
        var invoices = await (from i in db.Invoices
                              join o in db.Orders on i.OrderId equals o.Id
                              where o.PaymentId != null && o.PaymentId.StartsWith("cs_") && o.PaidAt != null
                              select new PaidInvoice(i.Number, o.PaymentId!, i.Total, o.PaidAt!.Value)).ToListAsync();
        return Reconcile(stripe, invoices, await LastSyncAsync(db));
    }

    private static string StripeMoney(StripeTransaction t) =>
        t.Currency == "eur" ? Money(Euro(t.AmountCents)) : $"{Euro(t.AmountCents).ToString("0.00", CultureInfo.InvariantCulture)} {t.Currency.ToUpperInvariant()}";
    private static string Day(DateTime utc) => Dashboard.Today(utc).ToString("dd/MM/yyyy");

    // ---- income per month and comparisons ---------------------------------------------------------------------------

    public record InvoiceLine(DateOnly IssuedOn, decimal Total, decimal ExclVat, decimal Vat);
    public record MonthTotals(DateOnly Month, decimal Total, decimal ExclVat, decimal Vat, decimal Refunds);

    /// `count` months from `first` (a first day of a month). Invoices by issue date, refunds by their Brussels date.
    /// ponytail: summed in C# (SQLite can't SUM decimals), like Dashboard.IncomeAsync; fine for thousands of invoices
    public static List<MonthTotals> PerMonth(IEnumerable<InvoiceLine> invoices, IEnumerable<StripeTransaction> refunds, DateOnly first, int count)
    {
        var months = Enumerable.Range(0, count).Select(first.AddMonths).ToList();
        var byMonth = invoices.ToLookup(i => new DateOnly(i.IssuedOn.Year, i.IssuedOn.Month, 1));
        var refundsByMonth = refunds.Where(r => r.Kind == StripeTransaction.Refund)
            .ToLookup(r => Dashboard.Today(r.CreatedAt) is var d ? new DateOnly(d.Year, d.Month, 1) : default);
        return months.Select(m => new MonthTotals(m, byMonth[m].Sum(i => i.Total), byMonth[m].Sum(i => i.ExclVat),
            byMonth[m].Sum(i => i.Vat), refundsByMonth[m].Sum(r => Euro(r.AmountCents)))).ToList();
    }

    /// E-mails whose first paid order falls in that month.
    public static int NewCustomers(IEnumerable<(string Email, DateOnly PaidOn)> paidOrders, DateOnly month) =>
        paidOrders.GroupBy(o => o.Email.ToLowerInvariant()).Count(g => g.Min(o => o.PaidOn) is var d && d.Year == month.Year && d.Month == month.Month);

    /// Accounts that ended in that month (before today: this month isn't over yet) while the same e-mail has nothing
    /// running on after it: they didn't renew.
    public static int EndedWithoutRenewal(IEnumerable<(string Email, DateOnly? EndsOn)> accounts, DateOnly month, DateOnly today)
    {
        var list = accounts.Select(a => (Email: a.Email.ToLowerInvariant(), a.EndsOn)).ToList();
        return list.Where(a => a.EndsOn is { } end && end.Year == month.Year && end.Month == month.Month && end < today)
            .Count(a => !list.Any(b => b.Email == a.Email && (b.EndsOn is null || b.EndsOn > a.EndsOn)));
    }

    public record Comparison(string Title, decimal Now, decimal Before, bool Money);
    public record View(bool StripeOn, DateTime? LastSync, List<Mismatch> Mismatches, List<MonthTotals> Months,
        List<Comparison> MonthVsMonth, List<MonthTotals> ThisYear, List<MonthTotals> LastYear);

    public async Task<View> LoadAsync(DateTime nowUtc)
    {
        var today = Dashboard.Today(nowUtc);
        var month = new DateOnly(today.Year, today.Month, 1);
        var lastYearStart = new DateOnly(today.Year - 1, 1, 1);
        var invoices = (await _db.Invoices.AsNoTracking().Where(i => i.IssuedOn >= lastYearStart)
            .Select(i => new { i.IssuedOn, i.Total, i.AmountExclVat, i.VatAmount }).ToListAsync())
            .Select(i => new InvoiceLine(i.IssuedOn, i.Total, i.AmountExclVat, i.VatAmount)).ToList();
        var refunds = await _db.StripeTransactions.AsNoTracking().Where(t => t.Kind == StripeTransaction.Refund).ToListAsync();
        var paidOrders = (await _db.Orders.AsNoTracking().Where(o => o.IsPaid && o.PaidAt != null).Select(o => new { o.Email, o.PaidAt }).ToListAsync())
            .Select(o => (o.Email, Dashboard.Today(o.PaidAt!.Value))).ToList();
        var accounts = (await _db.Accounts.AsNoTracking().Select(a => new { a.Email, a.EndsOn }).ToListAsync())
            .Select(a => (a.Email, a.EndsOn)).ToList();

        var months = PerMonth(invoices, refunds, month.AddMonths(-11), 12);
        var previous = month.AddMonths(-1);
        List<Comparison> vs =
        [
            new("Income excl. VAT", months[^1].ExclVat, months[^2].ExclVat, true),
            new("New customers", NewCustomers(paidOrders, month), NewCustomers(paidOrders, previous), false),
            new("Ended without renewing", EndedWithoutRenewal(accounts, month, today), EndedWithoutRenewal(accounts, previous, today), false),
        ];
        return new(_stripe.Enabled, await LastSyncAsync(_db), await MismatchesAsync(_db), months, vs,
            PerMonth(invoices, refunds, new DateOnly(today.Year, 1, 1), 12), PerMonth(invoices, refunds, lastYearStart, 12));
    }

    // ---- CSV for the accountant --------------------------------------------------------------------------------------

    /// One line per invoice of that month + a total line. Semicolons and a dot for cents (Excel in Belgium opens it
    /// with Data › From text). Text from customers can't start a formula (CSV injection).
    public async Task<string> CsvAsync(DateOnly month)
    {
        var next = month.AddMonths(1);
        var rows = await _db.Invoices.AsNoTracking().Where(i => i.IssuedOn >= month && i.IssuedOn < next).ToListAsync();
        rows = rows.OrderBy(i => i.Number, StringComparer.Ordinal).ToList();
        string Amount(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);
        var csv = new StringBuilder("Invoice;Date;Customer;Company;VAT number;Country;Excl. VAT;VAT rate;VAT;Total;Reverse charge\r\n");
        foreach (var i in rows)
            csv.Append(string.Join(';', Cell(i.Number), i.IssuedOn.ToString("dd/MM/yyyy"), Cell(i.BillingName), Cell(i.BillingCompany),
                Cell(i.BillingVatNumber), Cell(i.BillingCountry), Amount(i.AmountExclVat), Amount(i.VatRate), Amount(i.VatAmount),
                Amount(i.Total), i.ReverseCharge ? "yes" : "no")).Append("\r\n");
        csv.Append(string.Join(';', "Total", "", "", "", "", "", Amount(rows.Sum(i => i.AmountExclVat)), "",
            Amount(rows.Sum(i => i.VatAmount)), Amount(rows.Sum(i => i.Total)), "")).Append("\r\n");
        return csv.ToString();
    }

    public static string Cell(string? text)
    {
        var t = text ?? "";
        if (t.Length > 0 && "=+-@\t\r".Contains(t[0])) t = "'" + t;
        return t.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? $"\"{t.Replace("\"", "\"\"")}\"" : t;
    }
}

/// #97: the daily finance sync (like ExpireAccountsService). On F1 the app sleeps: it runs at start and then every 24 h.
public class FinanceSyncService(IServiceScopeFactory scopes, ILogger<FinanceSyncService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var finance = scope.ServiceProvider.GetRequiredService<Finance>();
                if (finance.StripeOn) logger.LogInformation("Finance sync: {Result}", await finance.SyncAsync("system"));
            }
            catch (Exception ex) { logger.LogWarning("Finance sync failed ({Error})", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
