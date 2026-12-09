using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #147 (ADR 0007): the simulation marks what it makes, keeps it out of the books and removes only that.
public class SimulationTests
{
    private const string Sim = "ann.peeters.1234@simulated.invalid";
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private PaymentService Pay => _sp.GetRequiredService<PaymentService>();

    private async Task<Order> PaidAsync(string email, string plan = "monthly")
    {
        var order = new Order { Name = "Ann", Email = email, Country = "BE", PlanCode = plan, Price = Plans.Find(plan)!.Price,
            CreatedAt = DateTime.UtcNow, AccessKey = "key" };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        Assert.True(await Pay.MarkPaidAsync(order.Id));
        return order;
    }

    private Simulation Runner() => new(_sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<Simulation>.Instance);

    [Theory]
    [InlineData(Sim, true)]
    [InlineData(" Ann.Peeters.1@SIMULATED.INVALID ", true)]
    [InlineData("ann@example.com", false)]
    [InlineData("ann@simulated.invalid.example.com", false)]
    [InlineData("ann@notsimulated.invalid", false)]
    [InlineData(null, false)]
    public void IsSimulated_OnlyTheReservedDomain(string? email, bool simulated) =>
        Assert.Equal(simulated, Simulation.IsSimulated(email));

    [Fact]   // review: no form (contact, order, seats, newsletter, staff invite) takes the simulation's domain
    public void IsEmail_RefusesTheSimulatedDomain()
    {
        Assert.False(Input.IsEmail(Sim));
        Assert.True(Input.IsEmail("ann@example.com"));
    }

    [Theory]
    [InlineData("localhost", null, true)]
    [InlineData("127.0.0.1", "", true)]
    [InlineData("sandbox.smtp.mailtrap.io", "user", false)]   // the live mail service
    [InlineData("localhost", "user", false)]                  // a login = not Mailpit
    [InlineData(null, null, false)]
    public void IsMailpit_LocalHostWithoutLogin(string? host, string? user, bool mailpit)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = host, ["Smtp:User"] = user,
        }).Build();
        Assert.Equal(mailpit, Simulation.IsMailpit(config));
    }

    [Fact]
    public async Task MarkPaid_Simulated_OwnSequence_RealOneUntouched()
    {
        await PaidAsync("ann@example.com");
        await PaidAsync(Sim);
        await PaidAsync("bob@example.com");

        var year = DateOnly.FromDateTime(DateTime.UtcNow).Year;
        Assert.Equal([$"{year}-0001", $"SIM-{year}-0001", $"{year}-0002"],
            await Db.Invoices.OrderBy(i => i.Id).Select(i => i.Number).ToListAsync());
    }

    [Fact]
    public async Task MoneyViews_LeaveSimulatedOut()
    {
        await PaidAsync("ann@example.com");           // €15 excl. VAT
        await PaidAsync(Sim, "yearly");               // €149, simulated
        Db.AuditEntries.Add(new AuditEntry { At = DateTime.UtcNow.AddMinutes(1), Actor = "system", Action = Finance.SyncAction, Target = "", Result = "ok" });
        await Db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        var month = Dashboard.Today(now) is var t ? new DateOnly(t.Year, t.Month, 1) : default;

        var finance = await _sp.GetRequiredService<Finance>().LoadAsync(now);
        Assert.Equal(15m, finance.Months[^1].ExclVat);
        Assert.Equal(1m, finance.MonthVsMonth.Single(c => c.Title == "New customers").Now);
        Assert.Empty(finance.Mismatches);   // a test payment has no Stripe session: never "invoice without payment"
        Assert.DoesNotContain("SIM-", await _sp.GetRequiredService<Finance>().CsvAsync(month));
        Assert.Equal(15m, (await _sp.GetRequiredService<Dashboard>().IncomeAsync(now))[^1].Value);
    }

    [Fact]
    public void Start_OffByDefault_OnlyItsOwnChoices_OneAtATime()
    {
        var sim = Runner();
        Assert.Null(sim.Current);
        Assert.Equal(Simulation.Tick.Idle, sim.Next(Now));

        Assert.NotNull(sim.Start(Simulation.Pace.Busy, 60, "admin", Now));            // not one of the durations
        Assert.NotNull(sim.Start((Simulation.Pace)7, 5, "admin", Now));               // not a pace
        Assert.Null(sim.Start(Simulation.Pace.Busy, 5, "admin", Now));
        Assert.NotNull(sim.Start(Simulation.Pace.Calm, 5, "admin", Now));              // already running
        Assert.Equal(Now.AddMinutes(5), sim.Current!.Until);
    }

    [Fact]
    public void Next_AtItsPace_StopsByItself()
    {
        var sim = Runner();
        sim.Start(Simulation.Pace.Busy, 5, "admin", Now);

        Assert.Equal(Simulation.Tick.Due, sim.Next(Now));
        Assert.Equal(Simulation.Tick.Idle, sim.Next(Now.AddSeconds(4)));
        Assert.Equal(Simulation.Tick.Due, sim.Next(Now.AddSeconds(8)));
        Assert.Equal(2, sim.Current!.Steps);
        Assert.Equal(Simulation.Tick.Ended, sim.Next(Now.AddMinutes(5)));   // once: the runner audits it
        Assert.Equal(Simulation.Tick.Idle, sim.Next(Now.AddMinutes(5).AddSeconds(8)));
        Assert.Null(sim.Current);
        Assert.False(sim.Stop());
    }

    [Fact]
    public async Task Step_MakesOnlyMarkedCustomers_PricesFromPlans()
    {
        var rnd = new Random(147);
        var lines = new List<string>();
        for (var i = 0; i < 40; i++) lines.Add((await Simulation.StepAsync(_sp, rnd, DateTime.UtcNow)).Line);

        Assert.All(await Db.Orders.ToListAsync(), o =>
        {
            Assert.True(Simulation.IsSimulated(o.Email));
            Assert.Equal(o.CourseId is null ? Plans.Find(o.PlanCode)!.Price : o.Price, o.Price);
        });
        Assert.All(await Db.Invoices.Select(i => i.Number).ToListAsync(), n => Assert.StartsWith(Simulation.InvoicePrefix, n));
        Assert.All(await Db.Tickets.Select(t => t.Email).ToListAsync(), e => Assert.True(Simulation.IsSimulated(e)));
        Assert.All(await Db.Users.Select(u => u.Email).ToListAsync(), e => Assert.True(Simulation.IsSimulated(e)));
        // every kind of visitor shows up in 40 steps
        Assert.Contains(lines, l => l.Contains("paid with the test payment"));
        Assert.Contains(lines, l => l.Contains("came back"));
        Assert.Contains(lines, l => l.Contains(", angry)"));
        Assert.Contains(lines, l => l.EndsWith("logged in."));
        Assert.Contains(await Db.Orders.ToListAsync(), o => !o.IsPaid);
    }

    [Fact]
    public async Task Remove_TakesOnlySimulated_RealCustomersStay()
    {
        var real = await PaidAsync("ann@example.com");
        var tickets = _sp.GetRequiredService<Tickets>();
        var realTicket = await tickets.OpenAsync("Ann", "ann@example.com", "Invoice", "Where is my invoice?", Ticket.Form);
        var rnd = new Random(147);
        for (var i = 0; i < 30; i++) await Simulation.StepAsync(_sp, rnd, DateTime.UtcNow);
        var simTicket = await Db.Tickets.FirstAsync(t => t.Email.EndsWith(Simulation.At));
        Db.Proposals.AddRange(
            new Proposal { Type = "ticket.reply", Target = simTicket.Id.ToString(), Payload = "{}", Reason = "sim", CreatedAt = DateTime.UtcNow },
            new Proposal { Type = "ticket.reply", Target = realTicket.Id.ToString(), Payload = "{}", Reason = "real", CreatedAt = DateTime.UtcNow });
        await Db.SaveChangesAsync();
        var before = await Simulation.CountAsync(Db);
        Db.ChangeTracker.Clear();

        var removed = await Simulation.RemoveAsync(Db, _sp.GetRequiredService<UserManager<IdentityUser>>());

        Assert.Equal(before, removed);
        Assert.False((await Simulation.CountAsync(Db)).Any);
        Assert.Equal(real.Id, (await Db.Orders.SingleAsync()).Id);
        Assert.Equal(real.Id, (await Db.Invoices.SingleAsync()).OrderId);
        Assert.Equal("ann@example.com", (await Db.Accounts.SingleAsync()).Email);
        Assert.Equal(realTicket.Id, (await Db.Tickets.SingleAsync()).Id);
        Assert.Equal("real", (await Db.Proposals.SingleAsync()).Reason);
        var realCase = await Db.Cases.SingleAsync();   // #159: the simulated cases went too
        Assert.Equal($"ticket {realTicket.Id}", realCase.About);
        Assert.All(await Db.CaseEvents.ToListAsync(), e => Assert.Equal(realCase.Id, e.CaseId));
        Assert.Equal("ann@example.com", (await Db.Users.SingleAsync()).Email);
        Assert.Empty(await Db.Set<TicketMessage>().Where(m => m.TicketId != realTicket.Id).ToListAsync());
    }

    /// n8n that answers only when the test says so: a paid step waits there, after its order and invoice are saved.
    private class HeldN8n : HttpMessageHandler
    {
        public readonly TaskCompletionSource Called = new(), Release = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Called.TrySetResult();
            await Release.Task;
            return new(System.Net.HttpStatusCode.OK);
        }
    }

    /// Every choice = 1: a new customer, monthly plan, paid (one in ten, = 0, stays unpaid).
    private class Ones : Random
    {
        public override int Next(int maxValue) => 1 % maxValue;
        public override int Next(int minValue, int maxValue) => minValue + 1;
    }

    [Fact]   // review: Remove waits for a step that is busy, and a step after Stop makes nothing
    public async Task StopAndRemove_WaitsForTheBusyStep_LeavesNothing()
    {
        var n8n = new HeldN8n();
        using var sp = TestDb.Services(n8n: n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });
        var db = sp.GetRequiredService<AppDbContext>();
        var sim = new Simulation(sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<Simulation>.Instance);
        sim.Start(Simulation.Pace.Busy, 5, "admin", DateTime.UtcNow);

        var step = sim.StepOnceAsync(sp, new Ones(), DateTime.UtcNow);
        await n8n.Called.Task;                               // the step is busy: order and SIM invoice saved, mail on its way
        var remove = sim.StopAndRemoveAsync(db, sp.GetRequiredService<UserManager<IdentityUser>>());
        await Task.Delay(200);
        Assert.False(remove.IsCompleted);                    // Remove waits instead of listing half a step
        n8n.Release.SetResult();
        await step;
        var (stopped, removed) = await remove;

        Assert.True(stopped);
        Assert.Equal(1, removed.Orders);
        Assert.False((await Simulation.CountAsync(db)).Any);
        Assert.Null(await sim.StepOnceAsync(sp, new Ones(), DateTime.UtcNow));   // stopped: a late step makes nothing
        Assert.False((await Simulation.CountAsync(db)).Any);
    }

    [Fact]   // criterion 5: Start, Stop and Remove each leave an audit line with who
    public async Task Page_StartStopRemove_Audited()
    {
        var sim = Runner();
        SimulationModel Page() => new(Db, sim, _sp.GetRequiredService<UserManager<IdentityUser>>(), NullLogger<SimulationModel>.Instance)
        {
            PageContext = new(new ActionContext(new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin@loopcasts.example")], "test")),
            }, new RouteData(), new CompiledPageActionDescriptor())),
        };

        Assert.IsType<RedirectToPageResult>(await Page().OnPostStartAsync(Simulation.Pace.Calm, 99));   // refused: no run, no line
        Assert.Null(sim.Current);
        await Page().OnPostStartAsync(Simulation.Pace.Calm, 5);
        await sim.StepOnceAsync(_sp, new Random(1), DateTime.UtcNow);
        await Page().OnPostStopAsync();
        await Page().OnPostRemoveAsync();

        var lines = await Db.AuditEntries.Where(a => a.Action.StartsWith("simulation.")).OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(["simulation.started", "simulation.stopped", "simulation.removed"], lines.Select(a => a.Action));
        Assert.All(lines, a => Assert.Equal("admin@loopcasts.example", a.Actor));
        Assert.Equal("Calm, 5 minutes", lines[0].Result);
    }

    [Fact]
    public void Page_AdminOnly_InOverview()
    {
        Assert.Equal([StaffService.Admin], StaffService.RolesFor("/Admin/Simulation"));
        Assert.Contains(StaffService.Navigation, g => g.Group == "Overview" && g.Links.Any(l => l.Page == "/Admin/Simulation"));
    }
}
