using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #92: the admin dashboard (tiles, needs attention), the side nav per department and the list filters.
public class DashboardTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private Dashboard Dashboard => _sp.GetRequiredService<Dashboard>();

    private static ClaimsPrincipal As(params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "staff@loopcasts.example"), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    private static readonly ClaimsPrincipal Marieke = As(StaffService.Admin), Lotte = As(StaffService.Support),
        Pieter = As(StaffService.Content), Yasmine = As(StaffService.Marketing);

    private static readonly DateTime Now = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private static Order Order(DateTime createdAtUtc, bool paid = false, string name = "Ann Peeters", string? company = null) =>
        new() { Name = name, Email = $"{name.Split(' ')[0].ToLowerInvariant()}@example.com", PlanCode = "monthly", Price = 25m,
            CreatedAt = createdAtUtc, IsPaid = paid, IsCompany = company is not null, Company = company };

    private static Invoice Invoice(int orderId, DateOnly issuedOn, decimal amount, bool reverseCharge = false) =>
        new() { OrderId = orderId, Number = $"2026-{orderId:0000}", IssuedOn = issuedOn, BillingName = "Ann Peeters",
            BillingCountry = "BE", AmountExclVat = amount, Total = amount, ReverseCharge = reverseCharge };

    private static List<string> Titles(Dashboard.View view) => view.Tiles.Select(t => t.Title).ToList();

    [Fact]   // criterion 1: a tile only for people who may open the page it links to
    public async Task Tiles_FollowWhoMayOpenThePage()
    {
        Assert.Equal(["Income this month", "Active members", "New orders this month", "Approvals waiting", "Open tickets", "Courses without lessons", "Automatic checks"],
            Titles(await Dashboard.LoadAsync(Marieke, Now)));
        Assert.Equal(["Income this month", "Active members", "New orders this month", "Approvals waiting", "Open tickets", "Automatic checks"],
            Titles(await Dashboard.LoadAsync(Lotte, Now)));
        Assert.Equal(["Approvals waiting", "Courses without lessons", "Automatic checks"], Titles(await Dashboard.LoadAsync(Pieter, Now)));
        Assert.Equal(["Approvals waiting", "Automatic checks"], Titles(await Dashboard.LoadAsync(Yasmine, Now)));
        Assert.Empty((await Dashboard.LoadAsync(As(MemberService.MemberRole), Now)).Tiles);   // a customer
    }

    [Fact]   // criteria 1 + 7: months are Brussels months; the trend is the last 6 of them
    public async Task Numbers_UseBrusselsMonths()
    {
        Db.Orders.AddRange(
            Order(new DateTime(2026, 11, 30, 23, 30, 0)),   // 00:30 on 1 December in Brussels → December
            Order(new DateTime(2026, 11, 30, 22, 30, 0), paid: true),   // 23:30 on 30 November → November
            Order(new DateTime(2026, 5, 20, 12, 0, 0), paid: true),   // older than 6 months → not in the trend
            Order(new DateTime(2027, 2, 1, 12, 0, 0), paid: true));   // future (typo in an import) → not counted, no crash
        Db.Invoices.AddRange(Invoice(1, new DateOnly(2026, 12, 1), 100m), Invoice(2, new DateOnly(2026, 11, 15), 50m),
            Invoice(3, new DateOnly(2026, 6, 30), 999m), Invoice(4, new DateOnly(2027, 3, 1), 777m));   // June and the future: out
        Db.Accounts.AddRange(new Account { Email = "a@example.com", StartsOn = new DateOnly(2026, 12, 1), EndsOn = new DateOnly(2027, 1, 1) },
            new Account { Email = "b@example.com", StartsOn = new DateOnly(2026, 10, 1), EndsOn = null },
            new Account { Email = "c@example.com", StartsOn = new DateOnly(2026, 1, 1), EndsOn = new DateOnly(2026, 2, 1), IsActive = false });
        await Db.SaveChangesAsync();

        var tiles = (await Dashboard.LoadAsync(Marieke, Now)).Tiles;
        var orders = tiles.Single(t => t.Page == "/Admin/Orders");
        Assert.Equal("1", orders.Value);
        Assert.Equal("1 waiting for payment", orders.Detail);
        Assert.Equal(["Jul 2026", "Aug 2026", "Sep 2026", "Oct 2026", "Nov 2026", "Dec 2026"], orders.Trend!.Select(p => p.Month));
        Assert.Equal([0m, 0m, 0m, 0m, 1m, 1m], orders.Trend!.Select(p => p.Value));

        var income = tiles.Single(t => t.Title == "Income this month");
        Assert.Equal(Dashboard.Euro(100m), income.Value);
        Assert.Contains(Dashboard.Euro(50m), income.Detail);
        Assert.Equal([0m, 0m, 0m, 0m, 50m, 100m], income.Trend!.Select(p => p.Value));   // June's 999 is out

        var members = tiles.Single(t => t.Title == "Active members");
        Assert.Equal("2", members.Value);
        Assert.Equal("1 new this month", members.Detail);
    }

    [Fact]   // #134 criterion 3: a draft waiting more than a day is late: first in the inbox, counted and named for the Admin
    public async Task Approvals_LateFirst_CountedOnTheDashboard()
    {
        Assert.False(Approvals.IsLate(Now.AddHours(-24), Now));
        Assert.True(Approvals.IsLate(Now.AddHours(-25), Now));

        var now = DateTime.UtcNow;   // the inbox sorts by the real clock
        var courses = new[] { "Fresh", "Old", "Almost", "Oldest" }.Select(t => new Course { Title = t, Status = "draft" }).ToList();
        Db.Courses.AddRange(courses);
        await Db.SaveChangesAsync();
        Db.Proposals.AddRange(new[] { 2, 26, 23, 30 }.Select((hours, i) => new Proposal
        {
            Type = "case.promise", Target = courses[i].Id.ToString(), Payload = "", Reason = "r", Department = StaffService.Admin,   // #162: the gate
            ProposedBy = "agent-support", CreatedAt = now.AddHours(-hours), Status = ProposalStatus.Pending,
        }));
        await Db.SaveChangesAsync();

        var (pending, _) = await _sp.GetRequiredService<Approvals>().ListAsync(Marieke);
        Assert.Equal(["Oldest", "Old", "Fresh", "Almost"], pending.Select(p => courses.Single(c => c.Id.ToString() == p.Target).Title));
        var view = await Dashboard.LoadAsync(Marieke, now);
        Assert.Equal("for every department, 2 late (over a day)", view.Tiles.Single(t => t.Title == "Approvals waiting").Detail);
        Assert.StartsWith("Late, waiting 30 h: approve or reject", view.Attention[0].Text);
        Assert.StartsWith("Approve or reject", view.Attention[2].Text);
    }

    [Fact]   // criterion 3: approvals for my department and failing agents, each linking to the item
    public async Task Attention_MyApprovals_AndFailingAgents()
    {
        Assert.Empty((await Dashboard.LoadAsync(Pieter, Now)).Attention);   // nothing waiting → "All clear"

        var proposal = new Proposal { Type = "case.promise", Target = "1", Payload = "10% off", Reason = "Asked", Department = StaffService.Admin,
            ProposedBy = "agent-support", CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending };   // #162: a gate request
        Db.Proposals.Add(proposal);
        Db.AgentRuns.Add(new AgentRun { Agent = "content", Trigger = "schedule", StartedAt = Now, Status = AgentRunStatus.Failed });
        await Db.SaveChangesAsync();

        Assert.Equal([("/Admin/Agents", "agent-content")], (await Dashboard.LoadAsync(Pieter, Now)).Attention.Select(i => (i.Page, i.Fragment)));
        Assert.Equal([("/Admin/Approvals", $"prop-{proposal.Id}"), ("/Admin/Agents", "agent-content")],
            (await Dashboard.LoadAsync(Marieke, Now)).Attention.Select(i => (i.Page, i.Fragment)));   // the gate is hers alone

        var lotte = await Dashboard.LoadAsync(Lotte, Now);
        Assert.Empty(lotte.Attention);   // not her department's approval, not her agent
        Assert.Equal("1 failing", lotte.Tiles.Single(t => t.Title == "Automatic checks").Detail);
    }

    [Fact]   // criterion 5: the sparkline; an empty trend is a flat line at the bottom
    public void Points_ScaleToTheHighestMonth()
    {
        Dashboard.Point P(decimal v) => new("m", v);
        Assert.Equal("0,40 120,40", Dashboard.Points([P(0), P(0)], 120, 40));
        Assert.Equal("0,40 60,0 120,20", Dashboard.Points([P(0), P(10), P(5)], 120, 40));
    }

    [Fact]   // criterion 2: grouped by department, only what you may open, empty groups hidden
    public void Navigation_PerDepartment()
    {
        var lotte = StaffService.NavigationFor(Lotte);
        Assert.Equal(["Your agent", "Overview", "Finance", "Customers and support"], lotte.Select(g => g.Group));   // #199: her agent first
        Assert.Equal([("/Admin/Agent", "agent-support")], lotte[0].Links.Select(l => (l.Page, l.Scope!)));
        Assert.Equal(["/Admin/Tickets", "/Admin/Orders", "/Admin/Customers"], lotte[3].Links.Select(l => l.Page));   // not Import (Admin only)

        var marieke = StaffService.NavigationFor(Marieke);
        Assert.Contains("Marketing", marieke.Select(g => g.Group));   // #87: the newsletter; Admin sees every page
        Assert.Equal(15, marieke.Sum(g => g.Links.Length));   // + Office (#105), + Newsletter (#87), + Simulation (#147), - Agents (#162), + Connections (#198)
        Assert.Empty(StaffService.NavigationFor(As(MemberService.MemberRole)));
    }

    [Fact]   // criterion 2: a new admin page can't be forgotten in the side nav (one course/customer = part of the list)
    public void Navigation_HasEveryAdminPage()
    {
        var pages = Directory.GetFiles(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin"), "*.cshtml")
            .Select(Path.GetFileNameWithoutExtension).Where(n => !n!.StartsWith('_') && n is not "Course" and not "Customer" and not "StaffChange" and not "Ticket" and not "Agent" and not "Case"
                and not "Agents")     // #162: Automatic checks (the file is still Agents), reached from the dashboard; the agents are under People
            .Select(n => $"/Admin/{n}");
        var inNav = StaffService.Navigation.SelectMany(g => g.Links).Select(l => l.Page).ToList();
        Assert.All(pages, p => Assert.Contains(p, inNav));
    }

    [Fact]   // criterion 4: Orders search + status, checked on the server
    public async Task Orders_SearchAndStatus()
    {
        Db.Orders.AddRange(Order(Now, paid: true, name: "Ann Peeters"), Order(Now, name: "Bob Maes"),
            Order(Now, name: "Cleo Smet", company: "Acme NV"));
        await Db.SaveChangesAsync();

        async Task<List<string>> Names(string? q, string? status)
        {
            var page = new OrdersModel(Db, _sp.GetRequiredService<PaymentService>(), _sp.GetRequiredService<StripeService>()) { Q = q, Status = status };
            await page.OnGetAsync();
            return page.Orders.Select(o => o.Name).Order().ToList();
        }
        Assert.Equal(["Cleo Smet"], await Names("acme", null));   // company, any case
        Assert.Equal(["Bob Maes"], await Names("#2", null));        // order number
        Assert.Equal(["Bob Maes", "Cleo Smet"], await Names(null, "waiting"));
        Assert.Equal(["Ann Peeters"], await Names(null, "paid"));
        Assert.Equal(3, (await Names("   ", "bogus")).Count);       // empty search, unknown status = all
    }

    [Fact]   // criterion 4: Invoices (reverse charge) and accounts (ending soon / ended)
    public async Task Invoices_FiltersForInvoicesAndAccounts()
    {
        var today = Dashboard.Today(DateTime.UtcNow);
        Db.Invoices.AddRange(Invoice(1, today, 100m), Invoice(2, today.AddMonths(-2), 80m, reverseCharge: true));
        Db.Accounts.AddRange(new Account { Email = "soon@example.com", StartsOn = today.AddMonths(-1), EndsOn = today.AddDays(10) },
            new Account { Email = "later@example.com", StartsOn = today, EndsOn = today.AddDays(90) },
            new Account { Email = "gone@example.com", StartsOn = today.AddYears(-1), EndsOn = today.AddDays(-5), IsActive = false });
        await Db.SaveChangesAsync();

        async Task<InvoicesModel> Load(string? show = null, string? accounts = null, string? q = null)
        {
            var page = new InvoicesModel(Db) { Show = show, AccountFilter = accounts, Q = q };
            await page.OnGetAsync();
            return page;
        }
        Assert.Equal(["2026-0002"], (await Load(show: "reverse")).Invoices.Select(i => i.Number));
        Assert.Equal(["soon@example.com"], (await Load(accounts: "ending")).Accounts.Select(a => a.Email));
        Assert.Equal(["gone@example.com"], (await Load(accounts: "ended")).Accounts.Select(a => a.Email));
        Assert.Equal(["later@example.com"], (await Load(q: "LATER")).Accounts.Select(a => a.Email));
        Assert.Equal(Dashboard.Euro(100m), Dashboard.Euro((await Load(show: "reverse")).MonthRevenue));   // the total ignores filters
    }

    [Fact]   // criterion 4: Courses by status, "without lessons" = live or draft with no lesson
    public async Task Courses_StatusAndWithoutLessons()
    {
        var withLesson = new Course { Title = "n8n basics", Status = "live" };
        Db.Courses.AddRange(withLesson, new Course { Title = "MCP basics", Status = "draft" },
            new Course { Title = "Old Zapier", Status = "retired" }, new Course { Title = "Make for teams", Status = "live" });
        await Db.SaveChangesAsync();
        Db.Videos.Add(new Video { CourseId = withLesson.Id, Title = "Welcome", DurationSeconds = 300, Position = 1 });
        await Db.SaveChangesAsync();

        async Task<List<string>> Titles(string? status, string? q = null)
        {
            var page = new CoursesModel(Db) { Status = status, Q = q };
            await page.OnGetAsync();
            return page.Courses.Select(c => c.Title).Order(StringComparer.Ordinal).ToList();
        }
        Assert.Equal(["MCP basics", "Make for teams"], await Titles("bare"));
        Assert.Equal(["Make for teams", "n8n basics"], await Titles("live"));
        Assert.Equal(["MCP basics"], await Titles(null, "mcp"));
    }
}
