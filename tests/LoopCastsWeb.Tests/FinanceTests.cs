using System.Net;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LoopCastsWeb.Services.Finance;

namespace LoopCastsWeb.Tests;

/// #97: Stripe payments and refunds pulled in, checked against the invoices; income per month and comparisons.
public class FinanceTests
{
    private static readonly DateTime Synced = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static StripeTransaction Pay(string session, long cents, string? intent = null, string currency = "eur") =>
        new() { StripeId = session, Kind = StripeTransaction.Payment, AmountCents = cents, Currency = currency, PaymentIntent = intent, CreatedAt = Synced.AddDays(-1) };

    [Fact]   // criterion 5: cents ↔ euro without rounding drift
    public void Money_CentsAndEuro()
    {
        Assert.Equal(18029, Cents(180.29m));
        Assert.Equal(18030, Cents(180.295m));   // half a cent rounds up, like the invoice
        Assert.Equal(180.29m, Euro(18029));
        Assert.Equal("€180.29", Money(180.29m));
    }

    [Fact]   // criterion 2: each kind of mismatch, and a matching pair is quiet
    public void Reconcile_FindsEachMismatch()
    {
        List<StripeTransaction> stripe =
        [
            Pay("cs_ok", 18029, "pi_ok"),
            Pay("cs_orphan", 1815),                       // no invoice: paid twice?
            Pay("cs_wrong", 18000),                       // amount differs
            new() { StripeId = "re_1", Kind = StripeTransaction.Refund, AmountCents = 18029, PaymentIntent = "pi_ok", CreatedAt = Synced.AddHours(-2) },
        ];
        List<PaidInvoice> invoices =
        [
            new("2026-0001", "cs_ok", 180.29m, Synced.AddDays(-1)),
            new("2026-0002", "cs_wrong", 180.29m, Synced.AddDays(-1)),
            new("2026-0003", "cs_missing", 18.15m, Synced.AddDays(-1)),   // Stripe doesn't know it
            new("2026-0004", "cs_new", 18.15m, Synced.AddHours(1)),       // paid after the sync: next time
        ];

        var found = Reconcile(stripe, invoices, Synced);

        Assert.Equal([Problem.PaymentWithoutInvoice, Problem.AmountDiffers, Problem.InvoiceWithoutPayment, Problem.RefundWithoutCreditNote],
            found.Select(m => m.Problem));
        Assert.Contains("€18.15", found[0].Text);
        Assert.Equal("Invoice 2026-0002 is €180.29, Stripe received €180.00.", found[1].Text);
        Assert.Contains("2026-0003", found[2].Text);
        Assert.Contains("for invoice 2026-0001", found[3].Text);
        Assert.Empty(Reconcile(stripe, invoices, null));   // never synced: nothing to say yet
        Assert.Single(Reconcile([Pay("cs_ok", 18029, currency: "usd")], [invoices[0]], Synced), m => m.Problem == Problem.AmountDiffers);
    }

    [Fact]   // criterion 1: the sync stores this site's paid sessions and their refunds once; no key = nothing
    public async Task Sync_StoresOnce()
    {
        // cs_test_3 + re_test_3: the same Stripe test account, paid on another site (other host or port) → not ours
        const string page = """
        { "object": "list", "has_more": false, "data": [
          { "id": "cs_test_1", "object": "checkout.session", "payment_status": "paid", "amount_total": 18029, "currency": "eur", "created": 1764500000, "payment_intent": "pi_1", "success_url": "http://localhost:5180/Pay?id=1&key=k" },
          { "id": "cs_test_2", "object": "checkout.session", "payment_status": "unpaid", "amount_total": 1815, "currency": "eur", "created": 1764500000, "success_url": "http://localhost:5180/Pay?id=2&key=k" },
          { "id": "cs_test_3", "object": "checkout.session", "payment_status": "paid", "amount_total": 1815, "currency": "eur", "created": 1764500000, "payment_intent": "pi_3", "success_url": "http://localhost:5199/Pay?id=1&key=k" },
          { "id": "re_test_1", "object": "refund", "status": "succeeded", "amount": 1815, "currency": "eur", "created": 1764600000, "payment_intent": "pi_1" },
          { "id": "re_test_3", "object": "refund", "status": "succeeded", "amount": 1815, "currency": "eur", "created": 1764600000, "payment_intent": "pi_3" } ] }
        """;
        var stripe = new FakeApi(HttpStatusCode.OK, page);
        var sp = TestDb.Services(stripe);
        var finance = sp.GetRequiredService<Finance>();
        var db = sp.GetRequiredService<AppDbContext>();

        Assert.StartsWith("Synced with Stripe: 2 new", await finance.SyncAsync("marieke@loopcasts.example"));
        Assert.StartsWith("Synced with Stripe: 0 new", await finance.SyncAsync("system"));

        var stored = db.StripeTransactions.AsNoTracking().OrderBy(t => t.StripeId).ToList();
        Assert.Equal([("cs_test_1", StripeTransaction.Payment, 18029L), ("re_test_1", StripeTransaction.Refund, 1815L)],
            stored.Select(t => (t.StripeId, t.Kind, t.AmountCents)));
        Assert.Contains(stripe.Requests, r => r.Path.EndsWith("/checkout/sessions"));
        Assert.Contains(stripe.Requests, r => r.Path.EndsWith("/refunds"));
        Assert.NotNull(await LastSyncAsync(db));

        var off = TestDb.Services().GetRequiredService<Finance>();
        Assert.StartsWith("Stripe isn't connected", await off.SyncAsync("system"));
    }

    [Theory]   // criterion 1: Stripe down, or more than 50 pages (FakeApi answers has_more forever) → nothing stored
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, """{ "has_more": true, "data": [ { "id": "cs_test_1", "object": "checkout.session", "payment_status": "paid", "amount_total": 100, "currency": "eur", "created": 1764500000, "success_url": "http://localhost:5180/Pay" } ] }""")]
    public async Task Sync_FailsWithoutStoringAnything(HttpStatusCode status, string json)
    {
        var sp = TestDb.Services(new FakeApi(status, json));
        var db = sp.GetRequiredService<AppDbContext>();

        Assert.StartsWith("Stripe didn't answer", await sp.GetRequiredService<Finance>().SyncAsync("system"));

        Assert.Empty(db.StripeTransactions);
        Assert.Equal("failed", db.AuditEntries.Single(a => a.Action == SyncAction).Result);
        Assert.Null(await LastSyncAsync(db));
    }

    [Fact]   // criterion 3: income per month incl./excl. VAT, VAT due and refunds
    public void PerMonth_SumsInvoicesAndRefunds()
    {
        List<InvoiceLine> invoices =
        [
            new(new(2026, 10, 31), 180.29m, 149m, 31.29m),
            new(new(2026, 11, 1), 180.29m, 149m, 31.29m),
            new(new(2026, 11, 20), 149m, 149m, 0m),     // reverse charge: no VAT due
        ];
        // 30/11 23:30 UTC is already December in Brussels
        List<StripeTransaction> refunds = [new() { Kind = StripeTransaction.Refund, AmountCents = 18029, CreatedAt = new(2026, 11, 30, 23, 30, 0, DateTimeKind.Utc) }];

        var months = PerMonth(invoices, refunds, new(2026, 10, 1), 3);

        Assert.Equal([(180.29m, 149m, 31.29m, 0m), (329.29m, 298m, 31.29m, 0m), (0m, 0m, 0m, 180.29m)],
            months.Select(m => (m.Total, m.ExclVat, m.Vat, m.Refunds)));
    }

    [Fact]   // criterion 3: new customers = first paid order in that month; ended = no account running on after it
    public void NewCustomers_AndEndedWithoutRenewal()
    {
        var nov = new DateOnly(2026, 11, 1);
        List<(string, DateOnly)> orders = [("ann@example.com", new(2026, 10, 3)), ("ANN@example.com", new(2026, 11, 3)), ("bob@example.com", new(2026, 11, 9))];
        Assert.Equal(1, NewCustomers(orders, nov));   // Ann ordered before: only Bob is new

        List<(string, DateOnly?)> accounts =
        [
            ("ann@example.com", new(2026, 11, 10)), ("ann@example.com", new(2027, 11, 10)),   // renewed
            ("bob@example.com", new(2026, 11, 15)),                                           // gone
            ("cy@example.com", null),                                                         // lifetime
        ];
        Assert.Equal(1, EndedWithoutRenewal(accounts, nov, new(2026, 12, 2)));
        Assert.Equal(0, EndedWithoutRenewal(accounts, nov, new(2026, 11, 12)));   // mid-November: Bob still has access
    }

    [Fact]   // #99 criterion 1: last week (Brussels), the week before and the same week a year earlier
    public void Week_LastWeekAndAYearEarlier()
    {
        Assert.Equal(new DateOnly(2026, 11, 23), LastWeek(new(2026, 11, 30)));   // on a Monday: the week before
        Assert.Equal(new DateOnly(2026, 11, 23), LastWeek(new(2026, 12, 6)));    // Sunday: this week isn't over yet
        Assert.Equal(new DateOnly(2026, 11, 30), LastWeek(new(2026, 12, 9)));    // Wednesday
        var monday = new DateOnly(2026, 11, 23);
        Assert.Equal(DayOfWeek.Monday, monday.AddDays(-YearOfWeeks).DayOfWeek);

        var books = new Books(
            [
                new(monday, 180.29m, 149m, 31.29m), new(monday.AddDays(6), 149m, 149m, 0m),   // Monday and Sunday
                new(monday.AddDays(7), 18.15m, 15m, 3.15m),                                     // next Monday: not this week
                new(monday.AddDays(-YearOfWeeks), 121m, 100m, 21m),                             // the same week, a year earlier
            ],
            // Sunday 22:30 UTC is 23:30 in Brussels: still this week
            [new() { Kind = StripeTransaction.Refund, AmountCents = 1815, CreatedAt = new(2026, 11, 29, 22, 30, 0, DateTimeKind.Utc) }],
            [("ann@example.com", monday.AddDays(1)), ("bob@example.com", new(2025, 1, 1)), ("bob@example.com", monday.AddDays(2))],
            [("cy@example.com", monday.AddDays(3))]);
        var today = new DateOnly(2026, 11, 30);

        var now = Sum(books, monday, monday.AddDays(7), today);
        Assert.Equal(new Totals(329.29m, 298m, 31.29m, 18.15m, 1, 1), now);   // Bob ordered before: only Ann is new
        var yearAgo = Sum(books, monday.AddDays(-YearOfWeeks), monday.AddDays(-YearOfWeeks + 7), today);
        Assert.Equal(new Totals(121m, 100m, 21m, 0m, 0, 0), yearAgo);
        var lines = Lines(new Week(monday, now, Sum(books, monday.AddDays(-7), monday, today), yearAgo, []));
        Assert.Equal("Income excl. VAT: €298.00 (week before €0.00, a year earlier €100.00)", lines[0]);
        Assert.Equal("New customers: 1 (week before 0, a year earlier 0)", lines[4]);
        Assert.Equal("23/11 to 29/11/2026", WeekName(monday));
    }

    [Fact]   // #99 criterion 4: more refunds than usual, a country outside our list, a VAT number VIES didn't verify
    public void Highlights_UnusualThings()
    {
        var monday = new DateOnly(2026, 11, 23);
        StripeTransaction Refund(DateOnly day) =>
            new() { Kind = StripeTransaction.Refund, AmountCents = 1815, CreatedAt = day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc) };

        var found = Highlights([Refund(monday), Refund(monday.AddDays(2)), Refund(monday.AddDays(-30))],
            [new("2026-0050", "BE", false), new("2026-0051", "XX", false), new("2026-0052", "DE", true), new("2026-0053", "ZZ", false)], monday);
        Assert.Equal(4, found.Count);
        Assert.StartsWith("More refunds than usual: 2 last week, about 0.1 a week", found[0]);
        Assert.Contains("2026-0051 is for a country outside our list (code XX)", found[1]);
        Assert.Contains("2026-0052: VIES didn't answer", found[2]);
        Assert.Contains("2026-0053 is for a country outside our list (code ZZ)", found[3]);

        Assert.Empty(Highlights([Refund(monday)], [], monday));   // one refund isn't a spike
        List<StripeTransaction> usual = [.. Enumerable.Range(0, 13).SelectMany(w => new[] { Refund(monday.AddDays(-7 * w)), Refund(monday.AddDays(1 - 7 * w)) })];
        Assert.Empty(Highlights(usual, [], monday));              // 2 a week is what we always have
    }

    [Fact]   // criterion 4: one line per invoice + totals; customer text can't start a formula
    public async Task Csv_MonthWithTotals()
    {
        var sp = TestDb.Services();
        var db = sp.GetRequiredService<AppDbContext>();
        var order = new Order { Name = "=HYPERLINK(\"x\")", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "k" };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.Invoices.Add(new Invoice { OrderId = order.Id, Number = "2026-0001", IssuedOn = new(2026, 11, 3), BillingName = order.Name,
            BillingCountry = "BE", AmountExclVat = 149m, VatRate = 0.21m, VatAmount = 31.29m, Total = 180.29m });
        await db.SaveChangesAsync();

        var lines = (await sp.GetRequiredService<Finance>().CsvAsync(new(2026, 11, 1))).TrimEnd().Split("\r\n");

        Assert.Equal(3, lines.Length);
        Assert.Equal("2026-0001;03/11/2026;\"'=HYPERLINK(\"\"x\"\")\";;;BE;149.00;0.21;31.29;180.29;no", lines[1]);
        Assert.Equal("Total;;;;;;149.00;;31.29;180.29;", lines[2]);
        Assert.Equal("'-1", Cell("-1"));
    }

    [Fact]   // criterion 2 + Finance only: the attention item, and the page is Finance + Admin
    public async Task Dashboard_MismatchItem_PageForFinance()
    {
        var sp = TestDb.Services();
        var db = sp.GetRequiredService<AppDbContext>();
        db.StripeTransactions.Add(Pay("cs_orphan", 1815));
        Audit.Add(db, "system", SyncAction, "stripe", "ok: 1 new");
        await db.SaveChangesAsync();
        var marieke = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, StaffService.Finance)], "test"));

        var view = await sp.GetRequiredService<Dashboard>().LoadAsync(marieke, DateTime.UtcNow);

        Assert.Contains(view.Attention, a => a.Page == "/Admin/Finance" && a.Fragment == "mismatches");
        Assert.Equal([StaffService.Admin, StaffService.Finance], StaffService.RolesFor("/Admin/Finance"));
    }
}
