using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #99: Marieke's agent explains each Stripe mismatch, proposes "mark paid" for a payment whose order stayed unpaid,
/// and mails a summary of last week once.
public class FinanceAgentTests
{
    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    /// A lost Stripe confirmation (order unpaid, Stripe paid), a refund (no credit notes yet), an invoice last week.
    private static async Task<(IServiceProvider Sp, AppDbContext Db, FakeApi N8n, int Lost)> SeedAsync()
    {
        var n8n = new FakeApi(HttpStatusCode.OK, "{}");
        var sp = TestDb.Services(n8n: n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        await sp.GetRequiredService<StaffService>().InviteAsync("Marieke De Smet", "marieke@loopcasts.example", [StaffService.Finance], "seed");
        await sp.GetRequiredService<StaffService>().InviteAsync("Lotte Janssens", "lotte@loopcasts.example", [StaffService.Support], "seed");

        var db = sp.GetRequiredService<AppDbContext>();
        var lost = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "a", PaymentId = "cs_lost" };
        db.Orders.Add(lost);
        var now = DateTime.UtcNow;
        db.StripeTransactions.AddRange(
            new StripeTransaction { StripeId = "cs_lost", Kind = StripeTransaction.Payment, AmountCents = 18029, Currency = "eur", PaymentIntent = "pi_1", CreatedAt = now.AddHours(-3) },
            new StripeTransaction { StripeId = "re_1", Kind = StripeTransaction.Refund, AmountCents = 1815, Currency = "eur", CreatedAt = now.AddHours(-2) });
        var monday = Finance.LastWeek(Dashboard.Today(now));
        db.Invoices.Add(new Invoice { OrderId = 999, Number = "2026-0042", IssuedOn = monday.AddDays(1), BillingName = "Bob", BillingCountry = "BE",
            AmountExclVat = 149m, VatAmount = 31.29m, Total = 180.29m });
        Audit.Add(db, "system", Finance.SyncAction, "stripe", "ok: 2 new");
        await db.SaveChangesAsync();
        return (sp, db, n8n, lost.Id);
    }

    private static Task<AgentRun?> RunAsync(IServiceProvider sp, bool dryRun = false) =>
        sp.GetRequiredService<AgentRunner>().RunOnceAsync(FinanceAgent.Definition, dryRun ? AgentRunner.DryRunTrigger : "schedule", dryRun);

    /// The reports sent to n8n, as "to | subject | text" (the JSON escapes € and ›).
    private static List<string> Mails(FakeApi n8n) => n8n.Requests.Select(r => JsonNode.Parse(r.Body!)!)
        .Where(j => (string?)j["event"] == "agent.report").Select(j => $"{j["to"]} | {j["subject"]} | {j["text"]}").ToList();

    [Fact]   // criteria 1, 2, 3, 6: causes in words, one case for Finance (#159), one summary mail; nothing opened or mailed twice
    public async Task Run_ExplainsOpensACaseAndMailsOnce()
    {
        var (sp, db, n8n, lost) = await SeedAsync();

        var run = (await RunAsync(sp))!;

        Assert.Equal(AgentRunStatus.Ok, run.Status);
        Assert.Contains("Stripe's confirmation never reached the site", run.Log);
        Assert.Contains("make one by hand for this refund", run.Log);   // explained, no fix: never a money move
        var c = Assert.Single(db.Cases.AsNoTracking());   // #159: a case for Finance, not a proposal
        Assert.Equal(($"order.markpaid {lost}", StaffService.Finance), (c.About, c.Department));

        var mail = Assert.Single(Mails(n8n));
        Assert.Contains("marieke@loopcasts.example", mail);           // Finance (and Admin) get it ...
        Assert.DoesNotContain("lotte@loopcasts.example", mail);       // ... Support doesn't
        Assert.Contains("Income excl. VAT: €149.00 (week before €0.00", mail);
        Assert.Contains("(On the board for Finance: the Finance agent marks it paid.)", mail);
        Assert.DoesNotContain("ann@example.com", mail);               // amounts and numbers, no customers

        var again = (await RunAsync(sp))!;                             // the next morning
        Assert.Single(db.Cases.AsNoTracking());
        Assert.Single(Mails(n8n));
        Assert.Contains("was mailed before", again.Log);
        await sp.GetRequiredService<AgentRunner>().RunOnceAsync(FinanceAgent.Definition, "event " + FinanceAgent.StripeSynced);   // #136
        Assert.Single(db.Cases.AsNoTracking());
        Assert.Single(Mails(n8n));

        Assert.EndsWith("is done.", await Cases.CloseAsync(db, Cases.Agent("agent-finance")!, c.Id, "I'll check Stripe first."));
        await RunAsync(sp);                                            // a "no" isn't asked again the next day
        Assert.Single(db.Cases.AsNoTracking());
    }

    [Fact]   // criterion 3 (#159): the agent marks it paid = the normal paid rules run once; the site checks Stripe first
    public async Task AgentMarksPaid_ChecksStripe()
    {
        var (sp, db, _, lost) = await SeedAsync();
        await RunAsync(sp);
        var approvals = sp.GetRequiredService<Approvals>();
        Assert.Single(db.Cases.AsNoTracking());

        var done = await approvals.RunNowAsync("order.markpaid", lost.ToString(), "", "mcp: agent-finance");   // #159: the agent does it

        Assert.Null(done.Error);
        var order = db.Orders.AsNoTracking().Single(o => o.Id == lost);
        Assert.True(order.IsPaid);
        Assert.Single(db.Invoices.AsNoTracking(), i => i.OrderId == lost);
        Assert.DoesNotContain(await Finance.MismatchesAsync(db), m => m.Problem == Finance.Problem.PaymentWithoutInvoice);
        Assert.Equal($"Order #{lost} is already paid.", await approvals.ProblemAsync("order.markpaid", lost.ToString(), "", "again", "test"));

        // another unpaid order whose Stripe amount isn't its price: refused, a person checks it
        var odd = new Order { Name = "Cy", Email = "cy@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "c", PaymentId = "cs_odd" };
        db.Orders.Add(odd);
        db.StripeTransactions.Add(new StripeTransaction { StripeId = "cs_odd", Kind = StripeTransaction.Payment, AmountCents = 100, Currency = "eur", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.StartsWith("Stripe received another amount", await approvals.ProblemAsync("order.markpaid", odd.Id.ToString(), "", "fix", "test"));

        // refunded in Stripe while the proposal waited: never marked paid; the agent doesn't propose it either
        var back = new Order { Name = "Di", Email = "di@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "d", PaymentId = "cs_back" };
        db.Orders.Add(back);
        db.StripeTransactions.AddRange(
            new StripeTransaction { StripeId = "cs_back", Kind = StripeTransaction.Payment, AmountCents = 18029, Currency = "eur", PaymentIntent = "pi_back", CreatedAt = DateTime.UtcNow },
            new StripeTransaction { StripeId = "re_back", Kind = StripeTransaction.Refund, AmountCents = 18029, Currency = "eur", PaymentIntent = "pi_back", CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        Assert.Equal("Stripe refunded this payment: check it in Stripe.", await approvals.ProblemAsync("order.markpaid", back.Id.ToString(), "", "fix", "test"));
        var run = (await RunAsync(sp))!;
        Assert.Contains($"Order #{back.Id} is still unpaid. Stripe refunded this payment", run.Log);
        Assert.DoesNotContain(db.Cases.AsNoTracking(), x => x.About == $"order.markpaid {back.Id}" || x.About == $"order.markpaid {odd.Id}");
        Assert.DoesNotContain(db.AuditEntries.AsNoTracking(), a => a.Action == "proposal.refused");   // nothing refused daily
    }

    [Fact]   // criterion 5: a dry run (demo) proposes and mails nothing; the agent is listed for the office and Agents
    public async Task DryRun_ProposesAndMailsNothing()
    {
        var (sp, db, n8n, _) = await SeedAsync();

        var run = (await RunAsync(sp, dryRun: true))!;

        Assert.Contains("Dry run, would open a case for Finance", run.Log);
        Assert.Contains("Dry run, would mail", run.Log);
        Assert.Empty(db.Proposals);
        Assert.Empty(db.Cases);
        Assert.Empty(Mails(n8n));
        var status = (await sp.GetRequiredService<AgentRunner>().StatusAsync(db, DateTime.UtcNow)).Single(s => s.Key == "finance");
        Assert.Equal(("Finance check", StaffService.Finance), (status.Name, status.Department));   // #196: a check, no owner
        Assert.Contains("Stripe", status.Checks);
    }
}
