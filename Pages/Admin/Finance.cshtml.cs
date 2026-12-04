using System.Globalization;
using System.Text;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Finance (#97): Stripe vs invoices, income per month, month vs month, this year vs last year (the old site),
// and a CSV of one month for the accountant. Finance + Admin. The numbers come from Services/Finance (unit-tested).
public class FinanceModel : PageModel
{
    private readonly Finance _finance;
    private readonly AgentRunner? _agents;   // #136: null in a unit test
    public FinanceModel(Finance finance, AgentRunner? agents = null) => (_finance, _agents) = (finance, agents);

    public Finance.View View { get; set; } = null!;
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync() => View = await _finance.LoadAsync(DateTime.UtcNow);

    public async Task<IActionResult> OnPostSyncAsync()
    {
        Message = await _finance.SyncAsync(Audit.Who(User));
        if (Finance.Synced(Message)) _ = _agents?.Raise(FinanceAgent.StripeSynced);   // #136: explain what it found, now
        return RedirectToPage();
    }

    /// ?handler=Csv&month=2026-11 → the invoices of that month.
    public async Task<IActionResult> OnGetCsvAsync(string? month)
    {
        if (!DateOnly.TryParseExact($"{month}-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first)
            || first.Year is < 2000 or > 2100)
            return BadRequest("month: like 2026-11");
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(await _finance.CsvAsync(first))).ToArray();   // BOM: Excel reads € and accents
        return File(bytes, "text/csv", $"loopcasts-invoices-{first:yyyy-MM}.csv");
    }

    /// Bar heights for an inline SVG chart (0..height), the largest value = full height.
    public static double[] Bars(IReadOnlyList<decimal> values, double height)
    {
        var max = values.Count == 0 ? 0 : values.Max();
        return values.Select(v => max <= 0 || v <= 0 ? 0 : (double)(v / max) * height).ToArray();
    }
}
