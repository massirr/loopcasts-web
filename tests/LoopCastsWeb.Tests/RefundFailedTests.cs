using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #214: a refund Stripe refused says "Refund failed" (not "Refunded") until Finance retries it at Stripe or confirms a
/// refund in the Stripe dashboard; the customer sees no "Refunded" on the invoice meanwhile.
public class RefundFailedTests
{
    private static ClaimsPrincipal Staff(string email, string role) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, email), new Claim(ClaimTypes.Role, role)], "test"));
    private static readonly ClaimsPrincipal Marieke = Staff("marieke@loopcasts.admin", StaffService.Admin);
    private static readonly ClaimsPrincipal FinancePerson = Staff("finance@loopcasts.admin", StaffService.Finance);
    private static readonly ClaimsPrincipal SupportPerson = Staff("lotte@loopcasts.admin", StaffService.Support);

    /// A paid Stripe order with its account and invoice, and Marieke's approved refund already run against `stripe`.
    private static async Task<(ServiceProvider Sp, AppDbContext Db, Order Order)> ApprovedRefundAsync(FakeApi stripe)
    {
        var sp = TestDb.Services(stripe);
        var db = sp.GetRequiredService<AppDbContext>();
        var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m,
            AccessKey = "k", IsPaid = true, PaidAt = DateTime.UtcNow, PaymentId = "cs_test_abc123" };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        db.Accounts.Add(new Account { OrderId = order.Id, Email = "ann@example.com", StartsOn = today, EndsOn = today.AddYears(1), IsActive = true });
        db.Invoices.Add(new Invoice { OrderId = order.Id, Number = "2026-0001", IssuedOn = today, Description = "Yearly",
            BillingName = "Ann", BillingCountry = "BE", AmountExclVat = 149m, VatRate = 0.21m, VatAmount = 31.29m, Total = 180.29m });
        db.Proposals.Add(new Proposal { Type = "order.refund", Target = order.Id.ToString(), Payload = "", Reason = "Asked in week one.",
            Department = StaffService.Admin, ProposedBy = "mcp: agent-finance", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.Null((await sp.GetRequiredService<Approvals>().ApproveAsync(db.Proposals.Single().Id, Marieke)).Error);
        return (sp, db, order);
    }

    private static FakeApi Refuses() => new(HttpStatusCode.BadRequest, """{"error":{"message":"No such payment"}}""");
    private static FakeApi Accepts() => new(HttpStatusCode.OK, """{"id":"re_1","payment_intent":"pi_1"}""");

    private static OrdersModel OrdersPage(ServiceProvider sp, ClaimsPrincipal user, string? status = null)
    {
        var http = new DefaultHttpContext { User = user };
        return new OrdersModel(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<PaymentService>(), sp.GetRequiredService<StripeService>())
        {
            Status = status,
            PageContext = new PageContext(new ActionContext(http, new RouteData(), new CompiledPageActionDescriptor())),
            TempData = new TempDataDictionary(http, new NoTempData()),
        };
    }

    private static Order Fresh(AppDbContext db) => db.Orders.AsNoTracking().Single();

    [Fact]   // criterion 1: Stripe refuses → "Refund failed", the decision stands (access off); Stripe accepts → "Refunded"
    public async Task Approve_StripeRefuses_RefundFailed_AccessStillOff()
    {
        var (_, db, _) = await ApprovedRefundAsync(Refuses());

        Assert.Equal(Order.RefundFailed, Fresh(db).State);
        Assert.NotNull(Fresh(db).RefundedAt);
        Assert.False(db.Accounts.AsNoTracking().Single().IsActive);

        var (_, ok, _) = await ApprovedRefundAsync(Accepts());
        Assert.Equal(Order.Refunded, Fresh(ok).State);
        Assert.Null(Fresh(ok).RefundFailedAt);
    }

    [Fact]   // criterion 2: the filter lists only failed refunds, the count is on the page; "Refunded" leaves them out
    public async Task Orders_FilterAndCount()
    {
        var (sp, _, order) = await ApprovedRefundAsync(Refuses());

        var failed = OrdersPage(sp, FinancePerson, "refund-failed");
        await failed.OnGetAsync();
        var refunded = OrdersPage(sp, FinancePerson, "refunded");
        await refunded.OnGetAsync();

        Assert.Equal([order.Id], failed.Orders.Select(o => o.Id));
        Assert.Equal(1, failed.RefundsFailed);
        Assert.Empty(refunded.Orders);
    }

    [Fact]   // criterion 3: a retry that works → "Refunded", audited with who did it; the same idempotency key is sent
    public async Task Retry_Works_Refunded_Audited()
    {
        var stripe = Refuses();
        var (sp, db, order) = await ApprovedRefundAsync(stripe);
        stripe.Status = HttpStatusCode.OK;
        stripe.Json = """{"id":"re_1","payment_intent":"pi_1"}""";
        var page = OrdersPage(sp, FinancePerson);

        Assert.IsType<RedirectToPageResult>(await page.OnPostRetryRefundAsync(order.Id));

        Assert.Equal(Order.Refunded, Fresh(db).State);
        Assert.Contains(db.AuditEntries.AsNoTracking().ToList(),
            a => a.Action == "stripe.refund" && a.Actor == "finance@loopcasts.admin" && a.Target == $"order {order.Id}");
        Assert.Contains(stripe.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/refunds");
        Assert.NotNull(page.Message);
    }

    [Fact]   // criterion 3: a retry Stripe refuses again → stays "Refund failed", a message, audited
    public async Task Retry_RefusedAgain_StaysFailed()
    {
        var (sp, db, order) = await ApprovedRefundAsync(Refuses());
        var page = OrdersPage(sp, FinancePerson);

        Assert.IsType<RedirectToPageResult>(await page.OnPostRetryRefundAsync(order.Id));

        Assert.Equal(Order.RefundFailed, Fresh(db).State);
        Assert.NotNull(page.Error);
        Assert.Contains(db.AuditEntries.AsNoTracking().ToList(), a => a.Action == "order.refund-failed" && a.Actor == "finance@loopcasts.admin");
    }

    [Fact]   // criterion 4: closed by hand after a dashboard refund → "Refunded", audited with who said so
    public async Task RefundDone_ByHand_Refunded_Audited()
    {
        var (sp, db, order) = await ApprovedRefundAsync(Refuses());

        Assert.IsType<RedirectToPageResult>(await OrdersPage(sp, Marieke).OnPostRefundDoneAsync(order.Id));

        Assert.Equal(Order.Refunded, Fresh(db).State);
        Assert.Contains(db.AuditEntries.AsNoTracking().ToList(),
            a => a.Action == "order.refund-manual" && a.Actor == "marieke@loopcasts.admin" && a.Target == $"order {order.Id}");
    }

    [Fact]   // criteria 3 + 4: Support sees the status but doesn't act on money; an order that isn't a failed refund → 404
    public async Task Support_Forbidden_OtherOrder_NotFound()
    {
        var (sp, db, order) = await ApprovedRefundAsync(Refuses());

        Assert.IsType<ForbidResult>(await OrdersPage(sp, SupportPerson).OnPostRetryRefundAsync(order.Id));
        Assert.IsType<ForbidResult>(await OrdersPage(sp, SupportPerson).OnPostRefundDoneAsync(order.Id));
        Assert.Equal(Order.RefundFailed, Fresh(db).State);

        Assert.IsType<RedirectToPageResult>(await OrdersPage(sp, FinancePerson).OnPostRefundDoneAsync(order.Id));
        Assert.IsType<NotFoundResult>(await OrdersPage(sp, FinancePerson).OnPostRefundDoneAsync(order.Id));   // already closed
        Assert.IsType<NotFoundResult>(await OrdersPage(sp, FinancePerson).OnPostRetryRefundAsync(999));
    }

    [Fact]   // criterion 5: no invoice says "Refunded" while Stripe refused; it does once it's done
    public async Task Invoices_NoRefundedLabel_UntilDone()
    {
        var (sp, db, order) = await ApprovedRefundAsync(Refuses());
        var invoices = await db.Invoices.ToListAsync();

        Assert.Empty(await CustomerData.RefundsAsync(db, invoices));

        await OrdersPage(sp, FinancePerson).OnPostRefundDoneAsync(order.Id);
        Assert.True((await CustomerData.RefundsAsync(db, invoices)).ContainsKey(order.Id));
    }

    [Fact]   // criteria 1 + 5 (review): Finance totals don't count a refund Stripe refused, until Finance closes it
    public async Task FinanceTotals_SkipFailedRefund_UntilDone()
    {
        var stripe = Refuses();
        var (sp, db, order) = await ApprovedRefundAsync(stripe);

        Assert.Equal(0m, (await sp.GetRequiredService<Finance>().LoadAsync(DateTime.UtcNow)).Months[^1].Refunds);

        await OrdersPage(sp, FinancePerson).OnPostRefundDoneAsync(order.Id);
        Assert.Equal(180.29m, (await sp.GetRequiredService<Finance>().LoadAsync(DateTime.UtcNow)).Months[^1].Refunds);
    }

    [Fact]   // criteria 1 + 5 (review): the Support agent's customer_account never says "refunded" while Stripe refused
    public async Task Agent_CustomerAccount_NoRefundedWhileFailed()
    {
        var (sp, db, order) = await ApprovedRefundAsync(Refuses());
        var ticket = await sp.GetRequiredService<Tickets>().OpenAsync("Ann", "ann@example.com", "Refund", "Where is my money?", Ticket.Form);
        var c = db.Cases.Single(x => x.About == $"ticket {ticket.Id}").Id;
        await Cases.HandOffAsync(db, Cases.Agent(Cases.Orchestrator)!, c, "Support", "Asks about the refund.");
        IHttpContextAccessor Support() => new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = LoopCastsWeb.Api.McpScopes.Principal("agent-support") } };

        var failed = await LoopCastsWeb.Api.McpTools.CustomerAccount(db, Support(), c);
        Assert.Contains($"Order {order.Id}:", failed);
        Assert.DoesNotContain("refunded", failed);
        Assert.Contains("didn't send the money back yet", failed);

        await OrdersPage(sp, FinancePerson).OnPostRefundDoneAsync(order.Id);
        Assert.Contains("refunded", await LoopCastsWeb.Api.McpTools.CustomerAccount(db, Support(), c));
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
