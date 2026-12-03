using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #94: remove a customer in one action: Disable (undo with Enable), Erase on request (GDPR); also as a proposal.
public class CustomerRemovalTests
{
    private readonly FakeApi _n8n = new(HttpStatusCode.OK, "{}");
    private readonly FakeApi _stripe = new(HttpStatusCode.OK, """{"data":[{"id":"cus_123"}]}""");
    private readonly ServiceProvider _sp;

    public CustomerRemovalTests() =>
        _sp = TestDb.Services(_stripe, _n8n, new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });

    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private CustomerRemoval Customers => _sp.GetRequiredService<CustomerRemoval>();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();

    private static ClaimsPrincipal Staff(string email, string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, email), new Claim(ClaimTypes.Role, role)], "test"));

    private static readonly ClaimsPrincipal Lotte = Staff("lotte@loopcasts.example", StaffService.Support);
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    /// Ann bought a team licence (her own seat + Bob's) and has an old seat that was removed (off, not ended).
    private async Task<(IdentityUser Ann, Order Team, Account Own, Account Bob, Account Removed)> Seed()
    {
        var ann = await _sp.GetRequiredService<MemberService>().EnsureMemberAsync("ann@example.com");
        var team = new Order { Name = "Ann Peeters", Email = "ann@example.com", Company = "Acme NV", IsCompany = true, VatNumber = "BE0123456789",
            Address = "Veldstraat 1, Gent", Country = "BE", PlanCode = "team", Price = 499m, IsPaid = true, AccessKey = "k", CreatedAt = DateTime.UtcNow };
        Db.Orders.Add(team);
        await Db.SaveChangesAsync();
        var own = new Account { OrderId = team.Id, Email = "ann@example.com", StartsOn = Today, EndsOn = Today.AddDays(10) };
        var bob = new Account { OrderId = team.Id, Email = "bob@example.com", StartsOn = Today, EndsOn = Today.AddDays(10) };
        var removed = new Account { OrderId = team.Id, Email = "Ann@Example.com", StartsOn = Today, EndsOn = Today.AddDays(10), IsActive = false };
        Db.Accounts.AddRange(own, bob, removed);
        Db.Invoices.Add(new Invoice { OrderId = team.Id, Number = "2026-0001", IssuedOn = Today, BillingName = "Ann Peeters",
            BillingCompany = "Acme NV", BillingCountry = "BE", AmountExclVat = 499m, Total = 603.79m });
        await Db.SaveChangesAsync();
        return (ann, team, own, bob, removed);
    }

    private List<string> N8nEvents() => _n8n.Requests.Select(r => r.Body ?? "").ToList();

    private async Task<IdentityUser> Fresh(string id)
    {
        Db.ChangeTracker.Clear();
        return (await Users.FindByIdAsync(id))!;
    }

    [Fact]   // criterion 2: login and own access stop at once, teammates keep theirs, reminders stop, one mail
    public async Task Disable_StopsLoginAndAccess_TeammatesKeepTheirs()
    {
        var (ann, _, own, bob, _) = await Seed();
        var stamp = ann.SecurityStamp;

        var result = await Customers.DisableAsync(ann.Id, Lotte);

        Assert.Null(result.Error);
        var after = await Fresh(ann.Id);
        Assert.Equal(DateTimeOffset.MaxValue, after.LockoutEnd);
        Assert.NotEqual(stamp, after.SecurityStamp);   // open sessions end within a minute
        Assert.False(Db.Accounts.Single(a => a.Id == own.Id).IsActive);
        Assert.True(Db.Accounts.Single(a => a.Id == bob.Id).IsActive);   // decision in #94: seats flagged, not released
        Assert.DoesNotContain(await RenewalReminders.DueAsync(Db, Today, 14, "https://x"), d => d.Email == "ann@example.com");
        Assert.True((await Customers.FindAsync(ann.Id))!.Disabled);
        Assert.Contains(N8nEvents(), b => b.Contains("customer.disabled") && b.Contains("ann@example.com"));
        Assert.Equal("This customer is already disabled.", (await Customers.DisableAsync(ann.Id, Lotte)).Error);
    }

    [Fact]   // criterion 3: Enable brings back exactly what Disable switched off (not the seat that was removed earlier)
    public async Task Enable_RestoresOnlyWhatDisableSwitchedOff()
    {
        var (ann, _, own, _, removed) = await Seed();
        await Customers.DisableAsync(ann.Id, Lotte);

        var result = await Customers.EnableAsync(ann.Id, Lotte);

        Assert.Null(result.Error);
        Assert.Null((await Fresh(ann.Id)).LockoutEnd);
        Assert.True(Db.Accounts.Single(a => a.Id == own.Id).IsActive);
        Assert.False(Db.Accounts.Single(a => a.Id == removed.Id).IsActive);
        Assert.False((await Customers.FindAsync(ann.Id))!.Disabled);
        Assert.Equal("This customer is not disabled.", (await Customers.EnableAsync(ann.Id, Lotte)).Error);
    }

    [Fact]   // criteria 4 + 5 + 7: erase only with the typed e-mail; invoices stay; no e-mail left in the audit log
    public async Task Erase_WithTheEmail_AnonymisesEverything_KeepsInvoices()
    {
        var (ann, team, own, bob, _) = await Seed();
        var unpaid = new Order { Name = "Ann Peeters", Email = "Ann@Example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "k2" };
        Db.Orders.Add(unpaid);
        await Db.SaveChangesAsync();
        await _sp.GetRequiredService<Tickets>().OpenAsync("Ann", "ANN@example.com", "Delete me", "Please erase my data", Ticket.Form);   // #96
        Db.NewsletterSubscribers.Add(new() { Email = "ann@example.com", Token = new string('a', 32), SubscribedAt = DateTime.UtcNow });   // #87
        await Db.SaveChangesAsync();

        Assert.NotNull((await Customers.EraseAsync(ann.Id, "bob@example.com", Lotte)).Error);   // wrong confirmation
        Assert.NotNull(await Users.FindByIdAsync(ann.Id));

        var result = await Customers.EraseAsync(ann.Id, " ANN@example.com ", Lotte);

        Assert.Null(result.Error);
        Db.ChangeTracker.Clear();
        Assert.Null(await Users.FindByIdAsync(ann.Id));
        var order = Db.Orders.Single(o => o.Id == team.Id);
        Assert.Equal(("Erased customer", "Erased", null, null), (order.Name, order.Company, order.VatNumber, order.Address));
        Assert.EndsWith("@erased.invalid", order.Email);
        Assert.EndsWith("@erased.invalid", Db.Accounts.Single(a => a.Id == own.Id).Email);
        Assert.Empty(Db.Tickets);   // #96: their questions go too
        Assert.Empty(Db.NewsletterSubscribers);   // #87: off the newsletter list
        Assert.Equal("bob@example.com", Db.Accounts.Single(a => a.Id == bob.Id).Email);   // Bob's data is Bob's
        Assert.Equal(("Ann Peeters", "Acme NV"), Db.Invoices.Select(i => new { i.BillingName, i.BillingCompany }).AsEnumerable()
            .Select(i => (i.BillingName, i.BillingCompany)).Single());   // kept 7 years (Belgian law)
        Assert.Contains(_stripe.Requests, r => r.Method == HttpMethod.Delete && r.Path.EndsWith("/customers/cus_123"));
        Assert.Equal(2, _stripe.Requests.Count(r => r.Method == HttpMethod.Get));   // Stripe's filter is case-sensitive: both spellings

        // the unpaid order is paid after all (a late Stripe checkout): no login, account or mail for the dead address
        Assert.False(await _sp.GetRequiredService<PaymentService>().MarkPaidAsync(unpaid.Id));
        Assert.Empty(Db.Users.AsNoTracking().Where(u => u.Email!.EndsWith("@erased.invalid")));
        Assert.DoesNotContain(N8nEvents(), b => b.Contains("invoice.created"));
        Assert.Contains(N8nEvents(), b => b.Contains("customer.erased"));

        var audit = Db.AuditEntries.AsNoTracking().ToList();
        Assert.Contains(audit, a => a.Action == "customer.erase" && a.Target == ann.Id);
        Assert.DoesNotContain(audit, a => (a.Target + a.Result).Contains("ann@", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("This customer no longer exists.", (await Customers.EnableAsync(ann.Id, Lotte)).Error);   // not after erase
    }

    [Fact]   // criterion 7: the mail only informs: n8n down = the customer is disabled all the same
    public async Task Disable_N8nDown_StillDisabled()
    {
        var sp = TestDb.Services(n8n: new FakeApi(HttpStatusCode.InternalServerError, "{}"), config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });
        var user = await sp.GetRequiredService<MemberService>().EnsureMemberAsync("cara@example.com");

        Assert.Null((await sp.GetRequiredService<CustomerRemoval>().DisableAsync(user.Id, Lotte)).Error);
        Assert.True(await CustomerRemoval.IsDisabledAsync(sp.GetRequiredService<AppDbContext>(), user.Id));
    }

    [Fact]   // criterion 5: free text in the append-only log never keeps an e-mail address
    public void Audit_MasksEmailAddresses()
    {
        Audit.Add(Db, "mcp: customer-service", "mcp.call", "x", "{\"q\":\"Ann.Peeters+1@mail.example\"} and bob@example.com → ok");
        Assert.Equal("{\"q\":\"(e-mail)\"} and (e-mail) → ok", Db.AuditEntries.Local.Single().Result);
    }

    [Fact]   // criterion 1: staff logins are managed in People, never here
    public async Task StaffLogin_NotACustomerHere()
    {
        var tom = await _sp.GetRequiredService<MemberService>().EnsureMemberAsync("tom@loopcasts.example");
        await _sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(StaffService.IT));
        await Users.AddToRoleAsync(tom, StaffService.IT);
        var (ann, _, _, _, _) = await Seed();

        Assert.Null(await Customers.FindAsync(tom.Id));
        Assert.NotNull((await Customers.DisableAsync(tom.Id, Lotte)).Error);
        Assert.Equal(["ann@example.com"], (await Customers.SearchAsync(null)).Rows.Select(r => r.Email));
        Assert.Equal(["ann@example.com"], (await Customers.SearchAsync("acme")).Rows.Select(r => r.Email));   // by company
        Assert.Empty((await Customers.SearchAsync("nobody")).Rows);
        Assert.Equal("Ann Peeters", (await Customers.SearchAsync("ann")).Rows.Single().Name);   // from the order

        await Users.AddClaimAsync(ann, new Claim(MemberService.NameClaim, "Annie P"));   // her own account name (#88) wins
        Assert.Equal("Annie P", (await Customers.SearchAsync("annie")).Rows.Single().Name);
    }

    [Fact]   // criterion 6: an outside AI proposes by e-mail; only Support decides; it runs once with one mail
    public async Task Disable_AsProposal_FromMcp_SupportApproves()
    {
        var (ann, _, own, _, _) = await Seed();
        var approvals = _sp.GetRequiredService<Approvals>();
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = McpScopes.Principal("customer-service") } };

        Assert.StartsWith("Not proposed", await McpTools.ProposeDisableCustomer(approvals, Users, http, "nobody@example.com", "x"));
        var answer = await McpTools.ProposeDisableCustomer(approvals, Users, http, "ann@example.com", "ann@example.com asked to cancel by mail");

        Assert.Contains("Support", answer);
        var proposal = Db.Proposals.Single();
        Assert.Equal((ann.Id, "mcp: customer-service", StaffService.Support), (proposal.Target, proposal.ProposedBy, proposal.Department));
        Assert.False(Approvals.MayDecide(Staff("pieter@loopcasts.example", StaffService.Content), proposal));
        Assert.True(Db.Accounts.Single(a => a.Id == own.Id).IsActive);   // nothing happened yet

        var approved = await approvals.ApproveAsync(proposal.Id, Lotte);

        Assert.Null(approved.Error);
        Db.ChangeTracker.Clear();
        Assert.False(Db.Accounts.Single(a => a.Id == own.Id).IsActive);
        Assert.True(await CustomerRemoval.IsDisabledAsync(Db, ann.Id));
        Assert.Single(N8nEvents(), b => b.Contains("customer.disabled"));
        Assert.NotNull((await approvals.ApproveAsync(proposal.Id, Lotte)).Error);   // runs once
        // free text from outside (the reason) is masked in the append-only log: an erase later leaves nothing behind
        Assert.DoesNotContain(Db.AuditEntries.AsNoTracking().ToList(), a => (a.Target + a.Result).Contains("ann@"));
        Assert.Contains(Db.AuditEntries.AsNoTracking().ToList(), a => a is { Action: "proposal.created", Result: "(text on the proposal)" });

        await Customers.EraseAsync(ann.Id, "ann@example.com", Lotte);   // erase after disable: the reason goes too
        Assert.Equal("(erased)", Db.Proposals.AsNoTracking().Single().Reason);
    }
}
