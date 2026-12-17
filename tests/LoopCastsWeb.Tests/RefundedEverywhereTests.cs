using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #188 (finding 14): an approved refund really runs, and a refunded order says Refunded wherever it shows.
public class RefundedEverywhereTests
{
    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@loopcasts.admin"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    [Fact]   // criterion 2: one status, a refund wins over paid
    public void State_RefundWinsOverPaid()
    {
        Assert.Equal("Waiting", new Order().State);
        Assert.Equal("Paid", new Order { IsPaid = true }.State);
        Assert.Equal(Order.Refunded, new Order { IsPaid = true, RefundedAt = DateTime.UtcNow }.State);
    }

    private static async Task<(AppDbContext Db, Approvals Approvals, Order Order)> PaidOrderAsync(FakeApi? stripe, string? paymentId)
    {
        var sp = TestDb.Services(stripe);
        var db = sp.GetRequiredService<AppDbContext>();
        var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m,
            AccessKey = "k", IsPaid = true, PaidAt = DateTime.UtcNow, PaymentId = paymentId };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.Proposals.Add(new Proposal { Type = "order.refund", Target = order.Id.ToString(), Payload = "", Reason = "Asked in week one.",
            Department = StaffService.Admin, ProposedBy = "mcp: agent-finance", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return (db, sp.GetRequiredService<Approvals>(), order);
    }

    [Fact]   // criterion 1: a Stripe order: Marieke approves → Stripe (test mode) refunds the payment, audited
    public async Task ApproveRefund_StripeOrder_RefundsAtStripe()
    {
        var stripe = new FakeApi(HttpStatusCode.OK, """{"id":"re_1","payment_intent":"pi_1"}""");
        var (db, approvals, order) = await PaidOrderAsync(stripe, "cs_test_abc123");

        Assert.Null((await approvals.ApproveAsync(db.Proposals.Single().Id, Marieke)).Error);

        Assert.Contains(stripe.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/refunds" && r.Body == "payment_intent=pi_1");
        Assert.Contains(db.AuditEntries.AsNoTracking().ToList(), a => a.Action == "stripe.refund" && a.Target == $"order {order.Id}");
        Assert.Equal(Order.Refunded, db.Orders.AsNoTracking().Single().State);
    }

    [Fact]   // criterion 1: Stripe refuses → the refund decision stays (saved first: one approver, no double refund), the
             // audit log says Stripe didn't send the money back and what to do; #214: the order says "Refund failed"
    public async Task ApproveRefund_StripeRefuses_AuditSaysRefundAtStripe()
    {
        var stripe = new FakeApi(HttpStatusCode.BadRequest, """{"error":{"message":"No such payment"}}""");
        var (db, approvals, order) = await PaidOrderAsync(stripe, "cs_test_abc123");

        Assert.Null((await approvals.ApproveAsync(db.Proposals.Single().Id, Marieke)).Error);

        var audit = db.AuditEntries.AsNoTracking().ToList();
        Assert.DoesNotContain(audit, a => a.Action == "stripe.refund");
        Assert.Contains(audit, a => a.Action == "proposal.failed" && a.Result.Contains("refund it in the Stripe dashboard"));
        Assert.Equal(Order.RefundFailed, db.Orders.AsNoTracking().Single().State);
    }

    [Fact]   // criterion 1: a test-payment or hand-paid order (no Stripe payment): marked refunded and audited, Stripe untouched
    public async Task ApproveRefund_NoStripePayment_MarkedRefundedAndAudited()
    {
        var stripe = new FakeApi(HttpStatusCode.OK, "{}");
        var (db, approvals, order) = await PaidOrderAsync(stripe, null);

        var outcome = await approvals.ApproveAsync(db.Proposals.Single().Id, Marieke);

        Assert.Contains("nothing to send back at Stripe", outcome.Done);
        Assert.Empty(stripe.Requests);
        Assert.Contains(db.AuditEntries.AsNoTracking().ToList(), a => a.Action == "order.refund" && a.Target == order.Id.ToString());
        Assert.Equal(Order.Refunded, db.Orders.AsNoTracking().Single().State);
    }

    [Fact]   // criteria 2 + 3: Orders, Customer, the ticket sidebar, Invoices, the invoice itself and Finance say Refunded
    public async Task RefundedOrder_ShowsRefundedOnEveryPage()
    {
        using var app = new AppHost();
        var client = app.Browser();
        await AppHost.LogInAsync(client, "marieke@example.com", await app.UserAsync("marieke@example.com", AdminSeeder.AdminRole));
        var annPassword = await app.UserAsync("ann@example.com", null);   // a customer login: Admin › Customer shows her orders
        int ticketId, orderId;
        string number;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m,
                AccessKey = "k", IsPaid = true, PaidAt = DateTime.UtcNow.AddDays(-2), RefundedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow.AddDays(-2) };
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            number = "2026-0001";
            db.Invoices.Add(new Invoice { OrderId = order.Id, Number = number, IssuedOn = DateOnly.FromDateTime(DateTime.UtcNow), Description = "Yearly",
                BillingName = "Ann", BillingCountry = "BE", AmountExclVat = 149m, VatRate = 0.21m, VatAmount = 31.29m, Total = 180.29m });
            var ticket = await scope.ServiceProvider.GetRequiredService<Tickets>().OpenAsync("Ann", "ann@example.com", "Money back", "Refund please.", Ticket.Form);
            await db.SaveChangesAsync();
            (ticketId, orderId) = (ticket.Id, order.Id);
        }
        var annId = await UserIdAsync(app, "ann@example.com");

        foreach (var page in new[] { "/Admin/Orders", "/Admin/Orders?status=refunded", $"/Admin/Customer?id={annId}",
                     $"/Admin/Ticket?id={ticketId}", "/Admin/Invoices" })
        {
            var html = await client.GetStringAsync(page);
            Assert.Contains(">Refunded<", html);
            Assert.DoesNotContain("status-ok\">Paid<", html);
        }
        Assert.DoesNotContain($"#{orderId}<", await client.GetStringAsync("/Admin/Orders?status=paid"));
        Assert.Contains("excl. VAT", await client.GetStringAsync($"/Admin/Ticket?id={ticketId}"));
        Assert.Contains("Price excl. VAT", await client.GetStringAsync("/Admin/Orders"));
        var invoice = await client.GetStringAsync($"/Invoice?number={number}");
        Assert.Contains(">Refunded</span> on", invoice);
        Assert.Contains("Total incl. VAT", invoice);

        var ann = app.Browser();   // the customer herself: My courses and her invoice say Refunded, not "Paid online"
        await AppHost.LogInAsync(ann, "ann@example.com", annPassword);
        Assert.Contains(">Refunded ", await ann.GetStringAsync("/My"));
        var hers = await ann.GetStringAsync($"/Invoice?number={number}");
        Assert.Contains(">Refunded</span> on", hers);
        Assert.DoesNotContain("Paid online", hers);
    }

    [Theory]   // criterion 2: Finance counts each refund once: from Stripe's list when Stripe has the payment, else from the site
    [InlineData(null, false)]        // a hand-paid or test order
    [InlineData("cs_open", false)]   // a checkout left open, then paid by hand: Stripe never got the money
    [InlineData("cs_paid", true)]    // paid at Stripe: Stripe's own refund counts, the site's doesn't count it again
    public async Task Finance_CountsEachRefundOnce(string? paymentId, bool paidAtStripe)
    {
        var sp = TestDb.Services();
        var db = sp.GetRequiredService<AppDbContext>();
        var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m,
            AccessKey = "k", IsPaid = true, PaidAt = DateTime.UtcNow, RefundedAt = DateTime.UtcNow, PaymentId = paymentId };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.Invoices.Add(new Invoice { OrderId = order.Id, Number = "2026-0001", IssuedOn = Dashboard.Today(DateTime.UtcNow), Description = "Yearly",
            BillingName = "Ann", BillingCountry = "BE", AmountExclVat = 149m, VatRate = 0.21m, VatAmount = 31.29m, Total = 180.29m });
        if (paidAtStripe)
            db.StripeTransactions.AddRange(
                new StripeTransaction { StripeId = paymentId!, Kind = StripeTransaction.Payment, AmountCents = 18029, CreatedAt = DateTime.UtcNow, PaymentIntent = "pi_1" },
                new StripeTransaction { StripeId = "re_1", Kind = StripeTransaction.Refund, AmountCents = 18029, CreatedAt = DateTime.UtcNow, PaymentIntent = "pi_1" });
        await db.SaveChangesAsync();

        var view = await sp.GetRequiredService<Finance>().LoadAsync(DateTime.UtcNow);

        Assert.Equal(180.29m, view.Months[^1].Refunds);
    }

    private static async Task<string> UserIdAsync(AppHost app, string email)
    {
        using var scope = app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.Email == email)).Id;
    }
}
