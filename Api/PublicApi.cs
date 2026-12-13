using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Api;

/// <summary>
/// Read-only public data for the chat assistant in n8n (#22): what anyone can already see on /Courses and /Pricing,
/// plus the public FAQ. No customer data, no login, GET only.
/// </summary>
public static class PublicApi
{
    public static void MapPublicApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/public");
        api.MapGet("/courses", Courses);
        api.MapGet("/plans", PlansList);
        api.MapGet("/faq", async (IWebHostEnvironment env, IConfiguration config, AppDbContext db) =>
            // #186: the chat sends the whole FAQ with every question: the newest 30 approved entries keep it under the
            // model's tokens per minute (ponytail: a cap, not a search; search the entries if they ever get many more)
            Faq(env.ContentRootPath, config, (await db.FaqEntries.AsNoTracking().OrderByDescending(f => f.Id).Take(Services.Faq.PublicMax)
                .ToListAsync()).OrderBy(f => f.Id).ToList()));
    }

    // Prices: the same two numbers the website shows (#67): incl. VAT for a private customer in Belgium
    // (VatCalculator.ConsumerPrice) and excl. VAT for companies. Other countries/companies: exact total on the order form.
    public record CourseInfo(string Title, string Level, int? Videos, string? Duration, decimal SinglePriceInclVat,
        decimal SinglePriceExclVat, string Url);
    public record PlanInfo(string Code, string Name, decimal PriceInclVat, decimal PriceExclVat, string Period,
        string Detail, int Seats, bool CompanyOnly, string OrderUrl);
    public record PlansInfo(string PricingUrl, List<PlanInfo> Plans);

    private static string Base(IConfiguration config) => (config["App:BaseUrl"] is { Length: > 0 } url ? url : "http://localhost:5180").TrimEnd('/');

    /// Live courses only (no drafts or retired ones), like /Courses.
    public static async Task<IResult> Courses(AppDbContext db, IConfiguration config)
    {
        var live = await db.Courses.Where(c => c.Status == "live").ToListAsync();
        var url = $"{Base(config)}/Courses";
        return Results.Ok(live.OrderBy(c => c.Level).ThenBy(c => c.Title)
            .Select(c => new CourseInfo(c.Title, c.Level.ToString(), c.VideoCount, c.DurationText,
                VatCalculator.ConsumerPrice(Plans.SingleCoursePrice(c.Level)), Plans.SingleCoursePrice(c.Level), url)).ToList());
    }

    /// The plans from Models/Plan.cs: the same prices the order form uses, plus the link to /Pricing.
    public static IResult PlansList(IConfiguration config) => Results.Ok(new PlansInfo($"{Base(config)}/Pricing", Plans.All.Select(p => new PlanInfo(
        p.Code, p.Name, VatCalculator.ConsumerPrice(p.Price), p.Price,
        p.AccessMonths switch { 1 => "per month", 12 => "per year", null => "once, lifetime access", var m => $"per {m} months" },
        p.Detail, p.Seats, p.CompanyOnly, $"{Base(config)}/Order?plan={p.Code}")).ToList()));

    /// n8n/knowledge/faq.md as markdown (edited in the repo), then the entries Marieke approved (#164, from the db).
    /// Site paths like /Pricing become full URLs, so every link the model sees is one a visitor can click (#29).
    public static IResult Faq(string contentRoot, IConfiguration config, IReadOnlyList<FaqEntry>? approved = null)
    {
        var path = Path.Combine(contentRoot, "n8n", "knowledge", "faq.md");
        if (!File.Exists(path)) return Results.NotFound();
        var text = Regex.Replace(File.ReadAllText(path) + Services.Faq.Markdown(approved ?? []), @"(?<=^|\s)/(?=[A-Z])", $"{Base(config)}/", RegexOptions.Multiline);
        return Results.Text(text, "text/markdown; charset=utf-8");
    }
}
