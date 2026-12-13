using System.Net;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #190 (findings 9 + 11): the agents act under their own name with the AI label, and only say what a tool did.
public class HonestAgentsTests
{
    private readonly FakeApi _n8n = new(HttpStatusCode.OK, "{}");
    private readonly ServiceProvider _sp;
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    // HttpContextAccessor keeps its context in an AsyncLocal: made (and set) where the tool is called, not once in a static
    private static IHttpContextAccessor Support => new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = McpScopes.Principal("agent-support") } };

    public HonestAgentsTests() =>
        _sp = TestDb.Services(n8n: _n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });

    [Fact]   // criterion 1: no agent carries a person's name, every agent says it is an AI
    public void Agents_OwnNames_WithTheAiLabel()
    {
        var people = StaffService.Team.Select(p => p.Name.Split(' ')[0]).ToList();
        Assert.All(Cases.Agents, a =>
        {
            Assert.EndsWith(" (AI)", a.Name);
            Assert.DoesNotContain(people, first => a.Name.Contains(first));
        });
        Assert.Equal("Support agent (AI)", Cases.ActorName("agent-support"));   // timelines, Office, case page
    }

    /// A ticket of ann@example.com with Support, and her paid order with its invoice.
    private async Task<(int Case, int Order)> SupportCaseAsync(bool invoiced = true)
    {
        var ticket = await _sp.GetRequiredService<Tickets>().OpenAsync("Ann", "ann@example.com", "Invoice", "Can you send my invoice again?", Ticket.Form);
        var c = Db.Cases.Single(x => x.About == $"ticket {ticket.Id}").Id;
        await Cases.HandOffAsync(Db, Cases.Agent(Cases.Orchestrator)!, c, "Support", "Wants the invoice again.");
        var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "k",
            IsPaid = true, PaidAt = DateTime.UtcNow };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        if (invoiced)
        {
            Db.Invoices.Add(new Invoice { OrderId = order.Id, Number = "2026-0007", IssuedOn = Dashboard.Today(DateTime.UtcNow), Description = "Yearly",
                BillingName = "Ann", BillingCountry = "BE", AmountExclVat = 149m, VatRate = 0.21m, VatAmount = 31.29m, Total = 180.29m });
            await Db.SaveChangesAsync();
        }
        return (c, order.Id);
    }

    [Fact]   // criterion 5: the existing invoice mail again (same number, no password link), audited, on the case
    public async Task ResendInvoice_SendsTheSameInvoiceMail()
    {
        var (c, order) = await SupportCaseAsync();

        var result = await McpTools.ResendInvoice(Db, _sp.GetRequiredService<N8nNotifier>(), Support, c, order);

        Assert.Equal("Invoice 2026-0007 e-mailed again to the customer.", result);
        var sent = Assert.Single(_n8n.Requests).Body!;
        Assert.Contains("\"event\":\"invoice.created\"", sent);
        Assert.Contains("\"invoiceNumber\":\"2026-0007\"", sent);
        Assert.Contains("\"setPasswordUrl\":null", sent);
        Assert.Contains(Db.AuditEntries.AsNoTracking().ToList(), a => a.Action == "invoice.resent" && a.Target == "invoice 2026-0007");
        Assert.Contains(Db.CaseEvents.AsNoTracking().Where(e => e.CaseId == c).ToList(), e => e.Kind == "acted" && e.Text.Contains("2026-0007"));

        // once a day per invoice (the ticket's e-mail address isn't verified: no mail storm to the owner)
        Assert.Contains("already e-mailed again today", await McpTools.ResendInvoice(Db, _sp.GetRequiredService<N8nNotifier>(), Support, c, order));
        Assert.Single(_n8n.Requests);
    }

    [Fact]   // criterion 5: never another customer's invoice, never an invoice that doesn't exist
    public async Task ResendInvoice_OnlyThisCustomersInvoice()
    {
        var (c, _) = await SupportCaseAsync();
        var other = new Order { Name = "Bob", Email = "bob@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "b", IsPaid = true };
        Db.Orders.Add(other);
        await Db.SaveChangesAsync();
        var (c2, unpaid) = await SupportCaseAsync(invoiced: false);

        Assert.Contains("isn't this case's customer's order", await McpTools.ResendInvoice(Db, _sp.GetRequiredService<N8nNotifier>(), Support, c, other.Id));
        Assert.Contains("has no invoice", await McpTools.ResendInvoice(Db, _sp.GetRequiredService<N8nNotifier>(), Support, c2, unpaid));
        Assert.Empty(_n8n.Requests);
    }

    [Fact]   // criterion 4 (T-75): "your money is on its way" waits for Marieke until a refund ran on the case, a promise isn't enough
    public async Task Reply_MoneyOnItsWay_HeldWithoutARefund()
    {
        var (c, _) = await SupportCaseAsync();
        Db.Proposals.Add(new Proposal { Type = "case.promise", Target = c.ToString(), Payload = "We look at a refund.", Reason = "r",
            Department = StaffService.Admin, ProposedBy = "mcp: agent-support", CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Approved, CaseId = c });
        await Db.SaveChangesAsync();

        var result = await McpTools.ReplyToTicket(Db, _sp.GetRequiredService<Approvals>(), Support, _sp.GetRequiredService<N8nNotifier>(),
            c, "Your money is on its way.", false);

        Assert.StartsWith("Held", result);
        Assert.Empty(_n8n.Requests);
    }
}
