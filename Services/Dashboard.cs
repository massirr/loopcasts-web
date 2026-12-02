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
    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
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

    public async Task<View> LoadAsync(ClaimsPrincipal user, DateTime nowUtc)
    {
        var today = Today(nowUtc);
        var month = new DateOnly(today.Year, today.Month, 1);
        var first = month.AddMonths(-(Months - 1));
        var next = month.AddMonths(1);   // upper bound: a future-dated row (typo in an import) is never counted
        int Index(DateOnly d) => (d.Year - first.Year) * 12 + d.Month - first.Month;   // 0 = oldest, 5 = this month
        List<Point> Trend(decimal[] values) =>
            values.Select((v, i) => new Point(first.AddMonths(i).ToString("MMM yyyy", CultureInfo.InvariantCulture), v)).ToList();

        var tiles = new List<Tile>();
        var attention = new List<Item>();
        bool May(string page) => StaffService.MayOpen(user, page);

        if (May("/Admin/Invoices"))
        {
            // ponytail: invoices of 6 months summed in C# (SQLite can't SUM decimals); fine for thousands of rows
            var invoices = await _db.Invoices.AsNoTracking().Where(i => i.IssuedOn >= first && i.IssuedOn < next)
                .Select(i => new { i.IssuedOn, i.AmountExclVat }).ToListAsync();
            var income = new decimal[Months];
            foreach (var i in invoices) income[Index(i.IssuedOn)] += i.AmountExclVat;
            tiles.Add(new("/Admin/Invoices", "Income this month", Euro(income[^1]),
                $"excl. VAT, last month {Euro(income[^2])}", Trend(income), Money: true));

            var active = await _db.Accounts.AsNoTracking()
                .Where(a => a.IsActive && (a.EndsOn == null || a.EndsOn >= today))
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
            foreach (var o in orders) perMonth[Index(DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(o.CreatedAt, Brussels)))]++;
            var waiting = await _db.Orders.CountAsync(o => !o.IsPaid);
            tiles.Add(new("/Admin/Orders", "New orders this month", $"{perMonth[^1]:0}",
                $"{waiting} waiting for payment", Trend(perMonth)));
        }

        if (May("/Admin/Approvals"))
        {
            var (pending, _) = await _approvals.ListAsync(user);   // also expires old ones, like the inbox does
            tiles.Add(new("/Admin/Approvals", "Approvals waiting", $"{pending.Count}",
                user.IsInRole(StaffService.Admin) ? "for every department" : "for your department"));
            var names = await _approvals.NamesAsync(pending);
            foreach (var p in pending)
            {
                var what = Approvals.Catalogue.TryGetValue(p.Type, out var a) ? a.Title : p.Type;
                attention.Add(new($"Approve or reject: {what} \"{names[p.Id]}\"", "/Admin/Approvals", $"prop-{p.Id}"));
            }
        }

        if (May("/Admin/Courses"))
        {
            var bare = await _db.Courses.AsNoTracking().Where(c => c.Status != "retired" && !c.Videos.Any())
                .Select(c => c.Status).ToListAsync();
            tiles.Add(new("/Admin/Courses", "Courses without lessons", $"{bare.Count}",
                $"{bare.Count(s => s == "draft")} draft, {bare.Count(s => s == "live")} live", Filter: new { status = "bare" }));
        }

        if (May("/Admin/Agents"))
        {
            var agents = await _runner.StatusAsync(_db, nowUtc);
            var failing = agents.Where(a => a.State == "failing").ToList();
            var running = agents.Count(a => a.State == "running");
            tiles.Add(new("/Admin/Agents", "Agents", $"{agents.Count}",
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
