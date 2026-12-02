using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// Admin › Audit (#91): read-only list of what people and agents did. Admin + IT (StaffService.PageDepartments).
// No edit or delete anywhere (AppDbContext refuses it too). Filters come in as GET query (?who=&action=&from=&to=).
public class AuditModel : PageModel
{
    private readonly AppDbContext _db;

    public AuditModel(AppDbContext db) => _db = db;

    public const int Max = 200;
    [BindProperty(SupportsGet = true)] public string? Who { get; set; }
    [BindProperty(SupportsGet = true)] public string? Action { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }

    public List<AuditEntry> Entries { get; set; } = [];
    public List<string> Actors { get; set; } = [];
    public List<string> Actions { get; set; } = [];

    public async Task OnGetAsync()
    {
        Actors = await _db.AuditEntries.Select(a => a.Actor).Distinct().OrderBy(a => a).ToListAsync();
        Actions = await _db.AuditEntries.Select(a => a.Action).Distinct().OrderBy(a => a).ToListAsync();

        var q = _db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrEmpty(Who)) q = q.Where(a => a.Actor == Who);
        if (!string.IsNullOrEmpty(Action)) q = q.Where(a => a.Action == Action);
        if (From is { } from) { var start = StartUtc(from); q = q.Where(a => a.At >= start); }
        if (To is { } to) { var end = StartUtc(to.AddDays(1)); q = q.Where(a => a.At < end); }
        Entries = await q.OrderByDescending(a => a.Id).Take(Max).ToListAsync();   // ponytail: newest 200, paging when needed
    }

    // The table shows Brussels time, so a day in the filter is a Brussels day too (stored times are UTC)
    public static DateTime StartUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels"));
}
