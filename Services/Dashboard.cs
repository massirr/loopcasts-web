using System.Globalization;
using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #92: the numbers on Admin › Dashboard. Months are Brussels months (an order at 23:30 UTC on 30 November is a
/// December order). Each tile links to one admin page and is only built for people who may open that page
/// (StaffService.MayOpen), so the dashboard never shows a number its page would hide.
/// </summary>
public class Dashboard
{
    public static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
    public const int Months = 6;

    private readonly AppDbContext _db;
    private readonly Approvals _approvals;
    private readonly AgentRunner _runner;

    public Dashboard(AppDbContext db, Approvals approvals, AgentRunner runner) =>
        (_db, _approvals, _runner) = (db, approvals, runner);

    public record Point(string Month, decimal Value);
    /// Trend: the last 6 months, oldest first; null = no chart on this tile. Money: Value is in euro.
    /// Filter: the list filter the tile opens with (GET parameters of that page, #92), or null.
    public record Tile(string Page, string Title, string Value, string Detail, List<Point>? Trend = null, bool Money = false,
        object? Filter = null);
    /// Something a person should look at. Page + Fragment = the exact item (an anchor on that page).
    public record Item(string Text, string Page, string Fragment);

    public record View(List<Tile> Tiles, List<Item> Attention);

    /// The 6 Brussels months up to this one: first day of the oldest, first day of next month (upper bound: a
    /// future-dated row, e.g. a typo in an import, is never counted).
    private static (DateOnly Today, DateOnly Month, DateOnly First, DateOnly Next) Window(DateTime nowUtc)
    {
        var today = Today(nowUtc);
        var month = new DateOnly(today.Year, today.Month, 1);
        return (today, month, month.AddMonths(-(Months - 1)), month.AddMonths(1));
    }

    private static int Index(DateOnly first, DateOnly d) => (d.Year - first.Year) * 12 + d.Month - first.Month;   // 0 = oldest

    private static List<Point> Trend(DateOnly first, decimal[] values) =>
        values.Select((v, i) => new Point(first.AddMonths(i).ToString("MMM yyyy", CultureInfo.InvariantCulture), v)).ToList();

    /// Income excl. VAT per month, the last 6 Brussels months (dashboard tile and the MCP tool income_summary, #93).
    /// ponytail: summed in C# (SQLite can't SUM decimals); fine for thousands of invoices
    public async Task<List<Point>> IncomeAsync(DateTime nowUtc)
    {
        var (_, _, first, next) = Window(nowUtc);
        var invoices = await Simulation.Real(_db.Invoices.AsNoTracking()).Where(i => i.IssuedOn >= first && i.IssuedOn < next)   // #147
            .Select(i => new { i.IssuedOn, i.AmountExclVat }).ToListAsync();
        var income = new decimal[Months];
        foreach (var i in invoices) income[Index(first, i.IssuedOn)] += i.AmountExclVat;
        return Trend(first, income);
    }

    public async Task<View> LoadAsync(ClaimsPrincipal user, DateTime nowUtc)
    {
        var (today, month, first, next) = Window(nowUtc);

        var tiles = new List<Tile>();
        var attention = new List<Item>();
        bool May(string page) => StaffService.MayOpen(user, page);

        if (May("/Admin/Invoices"))
        {
            var income = await IncomeAsync(nowUtc);
            tiles.Add(new("/Admin/Invoices", "Income this month", Euro(income[^1].Value),
                $"excl. VAT, last month {Euro(income[^2].Value)}", income, Money: true));

            var active = await CustomerData.FilterAccounts(Simulation.Real(_db.Accounts.AsNoTracking()), "active", null, today)
                .Select(a => a.StartsOn).ToListAsync();
            tiles.Add(new("/Admin/Invoices", "Active members", $"{active.Count}",
                $"{active.Count(s => s >= month)} new this month"));
        }

        if (May("/Admin/Orders"))
        {
            var (from, to) = (StartUtc(first), StartUtc(next));
            var orders = await _db.Orders.AsNoTracking().Where(o => o.CreatedAt >= from && o.CreatedAt < to)
                .Select(o => new { o.CreatedAt, o.IsPaid }).ToListAsync();
            var perMonth = new decimal[Months];
            foreach (var o in orders) perMonth[Index(first, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(o.CreatedAt, Brussels)))]++;
            var waiting = await _db.Orders.CountAsync(o => !o.IsPaid);
            tiles.Add(new("/Admin/Orders", "New orders this month", $"{perMonth[^1]:0}",
                $"{waiting} waiting for payment", Trend(first, perMonth)));
        }

        if (May("/Admin/Finance"))   // #97: one line for all mismatches; the list is on the page
        {
            var mismatches = await Finance.MismatchesAsync(_db);
            if (mismatches.Count > 0)
                attention.Add(new($"Stripe vs invoices: {mismatches.Count} thing(s) don't match", "/Admin/Finance", "mismatches"));
        }

        if (May("/Admin/Approvals"))
        {
            var (pending, _) = await _approvals.ListAsync(user);   // also expires old ones, like the inbox does; late first
            var late = pending.Count(p => Approvals.IsLate(p.CreatedAt, nowUtc));   // #134: what goes up to the Admin
            tiles.Add(new("/Admin/Approvals", "Approvals waiting", $"{pending.Count}",
                (user.IsInRole(StaffService.Admin) ? "for every department" : "for your department") + (late > 0 ? $", {late} late (over a day)" : "")));
            var names = await _approvals.NamesAsync(pending);
            foreach (var p in pending)
            {
                var what = Approvals.Catalogue.TryGetValue(p.Type, out var a) ? a.Title : p.Type;
                var wait = Approvals.IsLate(p.CreatedAt, nowUtc) ? $"Late, waiting {(int)(nowUtc - p.CreatedAt).TotalHours} h: approve" : "Approve";
                attention.Add(new($"{wait} or reject: {what} \"{names[p.Id]}\"", "/Admin/Approvals", $"prop-{p.Id}"));
            }
        }

        if (May("/Admin/Tickets"))   // #96
        {
            var open = await _db.Tickets.AsNoTracking().Include(t => t.Messages).Where(t => t.Status != TicketStatus.Closed).ToListAsync();
            var late = open.Where(t => t.Status == TicketStatus.New && nowUtc - t.WaitingSince > Tickets.Unanswered)
                .OrderBy(t => t.WaitingSince).ToList();
            tiles.Add(new("/Admin/Tickets", "Open tickets", $"{open.Count}",
                $"{open.Count(t => t.Status == TicketStatus.New)} waiting for us, {late.Count} longer than 24 h"));
            foreach (var t in late)
                attention.Add(new($"Unanswered for {(int)(nowUtc - t.WaitingSince).TotalHours} h: \"{t.Subject}\" ({t.Reference})", "/Admin/Tickets", $"ticket-{t.Id}"));
            // #98: refund questions go to Finance (Marieke: Admin, finance); a Finance-only login doesn't read tickets (#96)
            if (May("/Admin/Finance"))
                foreach (var t in open.Where(t => Agents.CustomerServiceAgent.Assess(t).Refund))
                    attention.Add(new($"Refund asked, Finance decides: \"{t.Subject}\" ({t.Reference})", "/Admin/Tickets", $"ticket-{t.Id}"));
        }

        if (May("/Admin/Courses"))
        {
            var bare = await CourseCatalogue.WithoutLessons(_db.Courses.AsNoTracking()).Select(c => c.Status).ToListAsync();
            tiles.Add(new("/Admin/Courses", "Courses without lessons", $"{bare.Count}",
                $"{bare.Count(s => s == "draft")} draft, {bare.Count(s => s == "live")} live", Filter: new { status = "bare" }));
        }

        if (May("/Admin/Agents"))
        {
            var agents = await _runner.StatusAsync(_db, nowUtc);
            var failing = agents.Where(a => a.State == "failing").ToList();
            var running = agents.Count(a => a.State == "running");
            tiles.Add(new("/Admin/Agents", "Automatic checks", $"{agents.Count}",
                failing.Count > 0 ? $"{failing.Count} failing" : running > 0 ? $"{running} running now" : "all fine"));
            foreach (var a in failing.Where(a => AgentRunner.MayManage(user, AgentRunner.Find(a.Key)!)))
                attention.Add(new($"{a.Name} failed on its last run", "/Admin/Agents", $"agent-{a.Key}"));
        }

        return new(tiles, attention);
    }

    /// The date in Brussels (the server's own clock may be UTC, like on Azure).
    public static DateOnly Today(DateTime nowUtc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Brussels));

    /// The UTC moment a Brussels day starts.
    public static DateTime StartUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Brussels);

    public static string Euro(decimal amount) => $"€{amount:0.00}";

    /// Sparkline points for an inline SVG of width × height (0,0 = top left). All zero = a flat line at the bottom.
    public static string Points(IReadOnlyList<Point> trend, int width, int height)
    {
        var max = trend.Max(p => p.Value);
        var step = trend.Count > 1 ? (double)width / (trend.Count - 1) : 0;
        return string.Join(" ", trend.Select((p, i) => FormattableString.Invariant(
            $"{i * step:0.#},{(max == 0 ? height : height - (double)(p.Value / max) * height):0.#}")));
    }
}
