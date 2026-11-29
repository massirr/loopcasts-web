namespace LoopCastsWeb.Models;

/// <summary>
/// One product LoopCasts sells. Prices are excl. VAT (from the old pricing.html).
/// Kept in code (not in the database) because it rarely changes; the Order form
/// will use Plans.Find(code) to check that the chosen product really exists.
/// AccessMonths: how long the account stays active (null = lifetime, handbook ch. 1).
/// CompanyOnly: the team licence is sold to companies only, so company details are always required.
/// Seats: how many people may use it (team licence: the buyer + 4 colleagues).
/// </summary>
public record Plan(string Code, string Name, decimal Price, string Detail, int? AccessMonths, bool CompanyOnly = false, int Seats = 1);

public static class Plans
{
    public static readonly IReadOnlyList<Plan> All =
    [
        new("monthly", "Monthly subscription", 15m,  "All courses, billed every month", AccessMonths: 1),
        new("yearly",  "Yearly subscription",  149m, "All courses for 12 months", AccessMonths: 12),
        new("team",    "Team licence",         599m, "5 seats, you add and remove your own team members", AccessMonths: 12, CompanyOnly: true, Seats: 5),
        new("single",  "Single course",        29m,  "One course of your choice, lifetime access. €29 beginner, €39 intermediate, €49 advanced (excl. VAT)", AccessMonths: null),   // 29 = "from", see SingleCoursePrice
    ];

    /// #68: a single course costs more when it is more advanced (excl. VAT). By level, not the old catalogue's
    /// single_price column: that one was inconsistent (beginner courses at €49, advanced at €39).
    public static decimal SingleCoursePrice(CourseLevel level) => level switch
    {
        CourseLevel.Beginner => 29m,
        CourseLevel.Intermediate => 39m,
        CourseLevel.Advanced => 49m,
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    public static Plan? Find(string? code) => All.FirstOrDefault(p => p.Code == code);

    /// What the customer bought, as shown everywhere (#56): "Single course: <title>" or the plan name.
    public static string Describe(string planCode, string? courseTitle) =>
        (Find(planCode)?.Name ?? planCode) + (courseTitle is null ? "" : $": {courseTitle}");
}
