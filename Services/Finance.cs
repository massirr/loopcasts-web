using System.Globalization;
using System.Text;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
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
    public const string SyncFailed = "Stripe didn't answer: nothing changed. The next sync tries again.";
    private const string SyncedText = "Synced with Stripe:";
    public static bool Synced(string result) => result.StartsWith(SyncedText);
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
            return SyncFailed;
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
        return $"{SyncedText} {added.Count} new payment(s) or refund(s).";
    }

    public static Task<DateTime?> LastSyncAsync(AppDbContext db) => db.AuditEntries.AsNoTracking()
        .Where(a => a.Action == SyncAction && a.Result.StartsWith("ok")).MaxAsync(a => (DateTime?)a.At);

    // ---- reconciliation -------------------------------------------------------------------------------------------

    public enum Problem { PaymentWithoutInvoice, InvoiceWithoutPayment, AmountDiffers, RefundWithoutCreditNote }
    /// StripeId: the Stripe payment of a payment without invoice (#99: the Finance agent looks up its order).
    public record Mismatch(Problem Problem, string Text, string? StripeId = null);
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
                result.Add(new(Problem.PaymentWithoutInvoice, $"Stripe payment of {StripeMoney(p)} on {Day(p.CreatedAt)} has no invoice.", p.StripeId));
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

    /// E-mails whose first paid order falls in that month (or from..to, to excluded: a week, #99).
    public static int NewCustomers(IEnumerable<(string Email, DateOnly PaidOn)> paidOrders, DateOnly month) =>
        NewCustomers(paidOrders, month, month.AddMonths(1));
    public static int NewCustomers(IEnumerable<(string Email, DateOnly PaidOn)> paidOrders, DateOnly from, DateOnly to) =>
        paidOrders.GroupBy(o => o.Email.ToLowerInvariant()).Count(g => g.Min(o => o.PaidOn) is var d && d >= from && d < to);

    /// Accounts that ended in that month (before today: this month isn't over yet) while the same e-mail has nothing
    /// running on after it: they didn't renew.
    public static int EndedWithoutRenewal(IEnumerable<(string Email, DateOnly? EndsOn)> accounts, DateOnly month, DateOnly today) =>
        EndedWithoutRenewal(accounts, month, month.AddMonths(1), today);
    public static int EndedWithoutRenewal(IEnumerable<(string Email, DateOnly? EndsOn)> accounts, DateOnly from, DateOnly to, DateOnly today)
    {
        var list = accounts.Select(a => (Email: a.Email.ToLowerInvariant(), a.EndsOn)).ToList();
        return list.Where(a => a.EndsOn is { } end && end >= from && end < to && end < today)
            .Count(a => !list.Any(b => b.Email == a.Email && (b.EndsOn is null || b.EndsOn > a.EndsOn)));
    }

    public record Comparison(string Title, decimal Now, decimal Before, bool Money);
    public record View(bool StripeOn, DateTime? LastSync, List<Mismatch> Mismatches, List<MonthTotals> Months,
        List<Comparison> MonthVsMonth, List<MonthTotals> ThisYear, List<MonthTotals> LastYear, Week LastWeek);

    public async Task<View> LoadAsync(DateTime nowUtc)
    {
        var today = Dashboard.Today(nowUtc);
        var month = new DateOnly(today.Year, today.Month, 1);
        var lastYearStart = new DateOnly(today.Year - 1, 1, 1);
        var books = await BooksAsync(_db, today);
        var (invoices, refunds, paidOrders, accounts) = (books.Invoices, books.Refunds, books.PaidOrders, books.Accounts);

        var months = PerMonth(invoices, refunds, month.AddMonths(-11), 12);
        var previous = month.AddMonths(-1);
        List<Comparison> vs =
        [
            new("Income excl. VAT", months[^1].ExclVat, months[^2].ExclVat, true),
            new("New customers", NewCustomers(paidOrders, month), NewCustomers(paidOrders, previous), false),
            new("Ended without renewing", EndedWithoutRenewal(accounts, month, today), EndedWithoutRenewal(accounts, previous, today), false),
        ];
        return new(_stripe.Enabled, await LastSyncAsync(_db), await MismatchesAsync(_db), months, vs,
            PerMonth(invoices, refunds, new DateOnly(today.Year, 1, 1), 12), PerMonth(invoices, refunds, lastYearStart, 12),
            await WeekAsync(_db, today, books));
    }

    /// What the figures are made of: invoices since January last year (or the same week a year ago, if earlier), every
    /// refund, every paid order (first order = new customer) and every account (ended = not renewed).
    public record Books(List<InvoiceLine> Invoices, List<StripeTransaction> Refunds, List<(string Email, DateOnly PaidOn)> PaidOrders,
        List<(string Email, DateOnly? EndsOn)> Accounts);

    private static async Task<Books> BooksAsync(AppDbContext db, DateOnly today)
    {
        var from = new[] { new DateOnly(today.Year - 1, 1, 1), LastWeek(today).AddDays(-YearOfWeeks) }.Min();
        var invoices = (await Simulation.Real(db.Invoices.AsNoTracking()).Where(i => i.IssuedOn >= from)   // #147: real books only
            .Select(i => new { i.IssuedOn, i.Total, i.AmountExclVat, i.VatAmount }).ToListAsync())
            .Select(i => new InvoiceLine(i.IssuedOn, i.Total, i.AmountExclVat, i.VatAmount)).ToList();
        var refunds = await db.StripeTransactions.AsNoTracking().Where(t => t.Kind == StripeTransaction.Refund).ToListAsync();
        refunds.AddRange(await SiteRefundsAsync(db));
        var paidOrders = (await Simulation.Real(db.Orders.AsNoTracking()).Where(o => o.IsPaid && o.PaidAt != null).Select(o => new { o.Email, o.PaidAt }).ToListAsync())
            .Select(o => (o.Email, Dashboard.Today(o.PaidAt!.Value))).ToList();
        var accounts = (await Simulation.Real(db.Accounts.AsNoTracking()).Select(a => new { a.Email, a.EndsOn }).ToListAsync())
            .Select(a => (a.Email, a.EndsOn)).ToList();
        return new(invoices, refunds, paidOrders, accounts);
    }

    /// #188: a real order refunded in the site that Stripe never got paid for (a hand-paid or test order, or a checkout
    /// session left open and then paid by hand) counts as a refund too, for its invoice total on the day Marieke approved
    /// it. When Stripe has the payment, the refund comes from Stripe's own list: counted once, never twice. #214: a refund
    /// Stripe refused sent no money back, so it doesn't count until Finance closes it.
    private static async Task<List<StripeTransaction>> SiteRefundsAsync(AppDbContext db) =>
        (await Simulation.Real(db.Orders.AsNoTracking())
            .Where(o => o.RefundedAt != null && o.RefundFailedAt == null && !db.StripeTransactions.Any(t => t.Kind == StripeTransaction.Payment && t.StripeId == o.PaymentId))
            .Join(db.Invoices, o => o.Id, i => i.OrderId, (o, i) => new { o.RefundedAt, i.Total }).ToListAsync())
        .Select(r => new StripeTransaction { Kind = StripeTransaction.Refund, CreatedAt = r.RefundedAt!.Value, AmountCents = (long)Math.Round(r.Total * 100) })
        .ToList();

    // ---- last week (#99): what the Finance agent mails on Monday, and Admin › Finance shows ---------------------------

    public record Totals(decimal Total, decimal ExclVat, decimal Vat, decimal Refunds, int NewCustomers, int Ended);
    /// Last week (Monday to Sunday, Brussels), the week before, and the same week a year earlier.
    public record Week(DateOnly Monday, Totals Now, Totals Before, Totals YearAgo, List<string> Highlights);

    /// 52 weeks back: the same week a year earlier, starting on a Monday too.
    public const int YearOfWeeks = 364;
    public const int UsualWeeks = 12;   // "more refunds than usual" compares with this many weeks before

    /// The Monday of the last full week (on a Monday: a week ago).
    public static DateOnly LastWeek(DateOnly today) => today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7);

    public static string WeekName(DateOnly monday) =>
        $"{monday.ToString("dd/MM", CultureInfo.InvariantCulture)} to {monday.AddDays(6).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";

    /// The same rules as the months above, for from..to (to excluded).
    public static Totals Sum(Books b, DateOnly from, DateOnly to, DateOnly today)
    {
        var invoices = b.Invoices.Where(i => i.IssuedOn >= from && i.IssuedOn < to).ToList();
        var refunds = b.Refunds.Where(r => Dashboard.Today(r.CreatedAt) is var d && d >= from && d < to).Sum(r => Euro(r.AmountCents));
        return new(invoices.Sum(i => i.Total), invoices.Sum(i => i.ExclVat), invoices.Sum(i => i.Vat), refunds,
            NewCustomers(b.PaidOrders, from, to), EndedWithoutRenewal(b.Accounts, from, to, today));
    }

    public static async Task<Week> WeekAsync(AppDbContext db, DateTime nowUtc)
    {
        var today = Dashboard.Today(nowUtc);
        return await WeekAsync(db, today, await BooksAsync(db, today));
    }

    private static async Task<Week> WeekAsync(AppDbContext db, DateOnly today, Books b)
    {
        var monday = LastWeek(today);
        var sunday = monday.AddDays(7);
        var invoices = (await Simulation.Real(db.Invoices.AsNoTracking()).Where(i => i.IssuedOn >= monday && i.IssuedOn < sunday)
            .Select(i => new { i.Number, i.BillingCountry, i.BillingVatNumber, i.VatCheckResult }).ToListAsync())
            .Select(i => new InvoiceCheck(i.Number, i.BillingCountry,
                !string.IsNullOrEmpty(i.BillingVatNumber) && i.VatCheckResult == VatCheck.NotVerified)).ToList();
        Totals Of(DateOnly m) => Sum(b, m, m.AddDays(7), today);
        return new(monday, Of(monday), Of(monday.AddDays(-7)), Of(monday.AddDays(-YearOfWeeks)), Highlights(b.Refunds, invoices, monday));
    }

    public record InvoiceCheck(string Number, string Country, bool VatNotVerified);

    /// Unusual things in that week: more refunds than usual, a country outside our list, a VAT number VIES didn't verify.
    public static List<string> Highlights(IReadOnlyList<StripeTransaction> refunds, IEnumerable<InvoiceCheck> weekInvoices, DateOnly monday)
    {
        int RefundsIn(DateOnly from) => refunds.Count(r => r.Kind == StripeTransaction.Refund
            && Dashboard.Today(r.CreatedAt) is var d && d >= from && d < from.AddDays(7));
        var now = RefundsIn(monday);
        var usual = Enumerable.Range(1, UsualWeeks).Average(w => RefundsIn(monday.AddDays(-7 * w)));
        var list = new List<string>();
        // ponytail: a fixed rule Marieke can read (2 or more, and over twice the usual); a real baseline once there's a year of data
        if (now >= 2 && now > 2 * usual)
            list.Add($"More refunds than usual: {now} last week, about {usual.ToString("0.#", CultureInfo.InvariantCulture)} a week in the {UsualWeeks} weeks before.");
        foreach (var i in weekInvoices.OrderBy(i => i.Number, StringComparer.Ordinal))
        {
            // "XX" = the order form's "Other country (outside the EU)"; an unknown code = old data
            if (Countries.Find(i.Country) is not { Code: not "XX" })
                list.Add($"Invoice {i.Number} is for a country outside our list (code {i.Country}). Check the order and its VAT.");
            if (i.VatNotVerified) list.Add($"Invoice {i.Number}: VIES didn't answer, so the VAT number wasn't verified. Check it in VIES.");
        }
        return list;
    }

    /// The week's figures, in this order on Admin › Finance and in the Monday mail.
    public static readonly (string Title, Func<Totals, decimal> Value, bool Money)[] WeekRows =
    [
        ("Income excl. VAT", t => t.ExclVat, true),
        ("Income incl. VAT", t => t.Total, true),
        ("VAT to pay", t => t.Vat, true),
        ("Refunds", t => t.Refunds, true),
        ("New customers", t => t.NewCustomers, false),
        ("Ended without renewing", t => t.Ended, false),
    ];

    public static string Amount(decimal d, bool money) => money ? Money(d) : d.ToString("0", CultureInfo.InvariantCulture);

    public static List<string> Lines(Week w) => WeekRows.Select(r => $"{r.Title}: {Amount(r.Value(w.Now), r.Money)} "
        + $"(week before {Amount(r.Value(w.Before), r.Money)}, a year earlier {Amount(r.Value(w.YearAgo), r.Money)})").ToList();

    /// #99: why an unpaid order can't be marked paid from its Stripe payment (null = it can): no payment, refunded since,
    /// or another amount. The approval (order.markpaid) checks it again; the agent only proposes when it is null.
    public static async Task<string?> StripeProblemAsync(AppDbContext db, Order order)
    {
        var paid = order.PaymentId is null ? null : await db.StripeTransactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Kind == StripeTransaction.Payment && t.StripeId == order.PaymentId);
        if (paid is null) return "Stripe has no payment for this order.";
        if (paid.PaymentIntent is { } pi && await db.StripeTransactions.AnyAsync(t => t.Kind == StripeTransaction.Refund && t.PaymentIntent == pi))
            return "Stripe refunded this payment: check it in Stripe.";
        // the same check as Stripe's own confirmation (StripeService): the order's amount, in euro
        var total = StripeService.Total(order);
        return paid.Currency == "eur" && paid.AmountCents == Cents(total) ? null
            : $"Stripe received another amount or currency than this order costs ({Money(total)}): check it by hand.";
    }

    /// #99: the likely cause of a mismatch in plain words, and the order the site can fix: a Stripe payment whose order
    /// is still unpaid (the confirmation got lost). Every other kind is explained, and stays with a person.
    public static async Task<(string Cause, int? FixOrder)> CauseAsync(AppDbContext db, Mismatch m)
    {
        switch (m.Problem)
        {
            case Problem.PaymentWithoutInvoice:
                var order = m.StripeId is null ? null : await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.PaymentId == m.StripeId);
                if (order is null) return ("No order of this site belongs to it: a payment made in Stripe itself? Look it up in Stripe.", null);
                if (CustomerRemoval.IsErased(order.Email)) return ($"Order #{order.Id} was paid after the customer was erased: refund it in Stripe.", null);
                if (order.IsPaid) return ($"Order #{order.Id} is paid, but its invoice is missing: make it by hand.", null);
                if (await StripeProblemAsync(db, order) is { } problem) return ($"Order #{order.Id} is still unpaid. {problem}", null);
                return ($"Order #{order.Id} is still unpaid: Stripe's confirmation never reached the site. Marking it paid makes the invoice and the access.", order.Id);
            case Problem.InvoiceWithoutPayment:
                return ("The order was marked paid while its Stripe checkout wasn't paid (by hand in Admin › Orders?), or the payment is missing from the sync. Look the order up in Stripe.", null);
            case Problem.AmountDiffers:
                return ("Stripe charged another amount or currency than the invoice says (a price changed in between?). Correct it by hand: a credit note or an extra invoice.", null);
            default:
                return ("The site doesn't make credit notes yet: make one by hand for this refund.", null);
        }
    }

    // ---- CSV for the accountant --------------------------------------------------------------------------------------

    /// One line per invoice of that month + a total line. Semicolons and a dot for cents (Excel in Belgium opens it
    /// with Data › From text). Text from customers can't start a formula (CSV injection).
    public async Task<string> CsvAsync(DateOnly month)
    {
        var next = month.AddMonths(1);
        var rows = await Simulation.Real(_db.Invoices.AsNoTracking()).Where(i => i.IssuedOn >= month && i.IssuedOn < next).ToListAsync();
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
public class FinanceSyncService(IServiceScopeFactory scopes, AgentRunner agents, ILogger<FinanceSyncService> logger) : BackgroundService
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
                if (!finance.StripeOn) continue;
                var result = await finance.SyncAsync("system");
                logger.LogInformation("Finance sync: {Result}", result);
                if (result == Finance.SyncFailed) _ = agents.Raise(CoderAgent.StripeSyncFailed);       // #106: an issue for Marieke
                else if (Finance.Synced(result)) _ = agents.Raise(FinanceAgent.StripeSynced);          // #136: explain what it found
            }
            catch (Exception ex) { logger.LogWarning("Finance sync failed ({Error})", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
