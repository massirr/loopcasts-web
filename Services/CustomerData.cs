using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// "Which rows belong to this customer?" in ONE place, so /My and /Invoice can never show someone else's data.
/// E-mails are compared case-insensitively (Identity does that too: "Lotte@x.be" = "lotte@x.be").
/// </summary>
public static class CustomerData
{
    /// #92/#93: the account filters of Admin › Invoices & accounts and of the MCP tool list_members, in one place.
    /// active = on and not past its end; ending = active, ends within 30 days; ended = switched off or past its end.
    /// Unknown filter = all. search = part of the e-mail (already cleaned with Input.Search).
    public static readonly string[] AccountFilters = ["active", "ending", "ended"];
    public const int EndingDays = 30;

    /// #188: when the order behind each of these invoices was refunded (orderId → refund time, UTC). The invoice stays
    /// (an invoice number is never deleted); every list shows it as Refunded. #214: not while Stripe refused the refund
    /// (RefundFailedAt): the money hasn't gone back, so no invoice says "Refunded" yet.
    public static async Task<Dictionary<int, DateTime>> RefundsAsync(AppDbContext db, IEnumerable<Invoice> invoices)
    {
        var ids = invoices.Select(i => i.OrderId).Distinct().ToList();
        return await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id) && o.RefundedAt != null && o.RefundFailedAt == null)
            .ToDictionaryAsync(o => o.Id, o => o.RefundedAt!.Value);
    }

    public static IQueryable<Account> FilterAccounts(IQueryable<Account> accounts, string? filter, string? search, DateOnly today)
    {
        var soon = today.AddDays(EndingDays);
        accounts = filter switch
        {
            "active" => accounts.Where(a => a.IsActive && (a.EndsOn == null || a.EndsOn >= today)),
            "ending" => accounts.Where(a => a.IsActive && a.EndsOn >= today && a.EndsOn <= soon),
            "ended" => accounts.Where(a => !a.IsActive || a.EndsOn < today),
            _ => accounts,
        };
        return search is null ? accounts : accounts.Where(a => EF.Functions.Like(a.Email, $"%{search}%"));
    }

    /// PlanCode + CourseId say what the account opens (#62): a single course opens only its course, every other plan
    /// (monthly, yearly, team) opens all courses. An unknown plan code opens nothing.
    public record Subscription(Account Account, string PlanName, string PlanCode = "", int? CourseId = null)
    {
        public bool IsActiveOn(DateOnly today) => Account.IsActive && (Account.EndsOn is null || Account.EndsOn >= today);

        public bool Covers(int courseId) => Plans.Find(PlanCode)?.Code switch
        {
            null => false,
            "single" => CourseId == courseId,
            _ => true,
        };

        public bool Opens(int courseId, DateOnly today) => IsActiveOn(today) && Covers(courseId);

        /// #89: what this plan's card on /My offers. `watchable` = courses the member may open today (WatchableAsync,
        /// the same Opens rule as /Lesson), so a link never ends on "no access". Ended or unknown plan → nothing.
        public LessonLink LessonsOn(IReadOnlyCollection<Course> watchable, DateOnly today) =>
            !IsActiveOn(today) ? LessonLink.None : Plans.Find(PlanCode)?.Code switch
            {
                null => LessonLink.None,
                "single" when CourseId is null => LessonLink.None,   // imported single plan without a course: nothing to promise
                "single" => watchable.Any(c => c.Id == CourseId) ? LessonLink.OneCourse : LessonLink.ComingSoon,
                _ => watchable.Count > 0 ? LessonLink.AllCourses : LessonLink.ComingSoon,
            };
    }

    public enum LessonLink { None, ComingSoon, OneCourse, AllCourses }

    /// #62/#89: courses with lessons that these subscriptions open today. Drafts are not for members yet.
    public static async Task<List<Course>> WatchableAsync(AppDbContext db, List<Subscription> subscriptions, DateOnly today)
    {
        var withLessons = await db.Courses.AsNoTracking()
            .Where(c => c.Status != "draft" && c.Videos.Any())
            .OrderBy(c => c.Title).ToListAsync();
        return withLessons.Where(c => subscriptions.Any(s => s.Opens(c.Id, today))).ToList();
    }

    /// Accounts by the account e-mail (a team member sees their own seat, not the buyer's).
    /// The plan comes from the order, or from the account itself for members imported from the old site (no order).
    public static async Task<List<Subscription>> SubscriptionsAsync(AppDbContext db, string email)
    {
        var e = email.ToLower();
        var rows = await db.Accounts
            .Where(a => a.Email.ToLower() == e)
            .Select(a => new
            {
                a,
                PlanCode = a.PlanCode ?? db.Orders.Where(o => o.Id == a.OrderId).Select(o => o.PlanCode).FirstOrDefault() ?? "",
                Course = db.Orders.Where(o => o.Id == a.OrderId).Select(o => o.Course!.Title).FirstOrDefault(),   // single course (#56)
                CourseId = db.Orders.Where(o => o.Id == a.OrderId).Select(o => o.CourseId).FirstOrDefault(),
            })
            .OrderByDescending(x => x.a.StartsOn)
            .ToListAsync();
        return rows.Select(x => new Subscription(x.a, Plans.Describe(x.PlanCode, x.Course), x.PlanCode, x.CourseId)).ToList();
    }

    /// #62: may this e-mail watch the lessons of this course? Only with an account that is active today and covers it.
    public static async Task<bool> CanWatchAsync(AppDbContext db, string? email, int courseId)
    {
        if (string.IsNullOrEmpty(email)) return false;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return (await SubscriptionsAsync(db, email)).Any(s => s.Opens(courseId, today));
    }

    /// Duplicate purchases: of these courses, the ones this e-mail may watch today (the same Opens rule as /Lesson and
    /// CanWatchAsync), each with whether it has lessons yet (a Watch link would end on 404 without one). Read by
    /// _CourseCard: an open course shows "Watch lessons" instead of Buy. No e-mail → empty.
    public static async Task<Dictionary<int, bool>> OpenCoursesAsync(AppDbContext db, string? email, IEnumerable<int> courseIds)
    {
        if (string.IsNullOrEmpty(email)) return [];
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var subscriptions = await SubscriptionsAsync(db, email);
        var open = courseIds.Distinct().Where(id => subscriptions.Any(s => s.Opens(id, today))).ToList();
        if (open.Count == 0) return [];
        var withLessons = await db.Videos.Where(v => open.Contains(v.CourseId)).Select(v => v.CourseId).Distinct().ToListAsync();
        return open.ToDictionary(id => id, withLessons.Contains);
    }

    /// The e-mail of the logged-in user, or null for a visitor.
    public static async Task<string?> LoginEmailAsync(ClaimsPrincipal? user, UserManager<IdentityUser> users) =>
        user?.Identity?.IsAuthenticated == true ? (await users.GetUserAsync(user))?.Email : null;

    /// Invoices by the e-mail of the order that was paid (the buyer).
    public static Task<List<Invoice>> InvoicesAsync(AppDbContext db, string email)
    {
        var e = email.ToLower();
        return db.Invoices
            .Where(i => db.Orders.Any(o => o.Id == i.OrderId && o.Email.ToLower() == e))
            .OrderByDescending(i => i.Number)
            .ToListAsync();
    }

    /// #88: the account's own name (Account settings, or its first paid order: MemberService.NameClaim), else, for
    /// logins from before #88, the name on the newest PAID order (an unpaid one could be typed by anyone, #57). Null = none.
    public static async Task<string?> StoredNameAsync(AppDbContext db, string email)
    {
        var upper = email.ToUpperInvariant();   // Identity keeps NormalizedEmail in upper case
        var own = await db.UserClaims
            .Where(c => c.ClaimType == MemberService.NameClaim && db.Users.Any(u => u.Id == c.UserId && u.NormalizedEmail == upper))
            .Select(c => c.ClaimValue).FirstOrDefaultAsync();
        if (!string.IsNullOrWhiteSpace(own)) return own.Trim();

        var e = email.ToLower();
        var paid = await db.Orders.Where(o => o.Email.ToLower() == e && o.IsPaid)
            .OrderByDescending(o => o.Id).Select(o => o.Name).FirstOrDefaultAsync();
        return string.IsNullOrWhiteSpace(paid) ? null : paid.Trim();
    }

    /// The name for the account button: StoredNameAsync, else the e-mail before the @ ("ann.peeters" → "Ann"),
    /// e.g. a colleague on a team seat who never ordered.
    public static async Task<string> NameAsync(AppDbContext db, string email)
    {
        if (await StoredNameAsync(db, email) is { } name) return name;
        var part = email.Split('@')[0].Split('.', '_', '-', '+')[0];
        return part.Length == 0 ? email : char.ToUpperInvariant(part[0]) + part[1..];
    }

    /// After a confirmed login e-mail change: orders and seats follow the customer, so /My keeps showing them.
    /// Invoices keep their Billing* snapshot (the e-mail is not on the invoice).
    public static async Task MoveToEmailAsync(AppDbContext db, string oldEmail, string newEmail)
    {
        var e = oldEmail.ToLower();
        await db.Orders.Where(o => o.Email.ToLower() == e).ExecuteUpdateAsync(s => s.SetProperty(o => o.Email, newEmail));
        await db.Accounts.Where(a => a.Email.ToLower() == e).ExecuteUpdateAsync(s => s.SetProperty(a => a.Email, newEmail));
        await db.Tickets.Where(t => t.Email.ToLower() == e).ExecuteUpdateAsync(s => s.SetProperty(t => t.Email, newEmail));   // #96
    }

    /// One invoice, only if it belongs to this e-mail (or the caller is staff).
    public static async Task<Invoice?> InvoiceAsync(AppDbContext db, string number, string? email, bool isAdmin)
    {
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Number == number);
        if (invoice is null || isAdmin) return invoice;

        var e = email?.ToLower();
        var owns = e is not null && await db.Orders.AnyAsync(o => o.Id == invoice.OrderId && o.Email.ToLower() == e);
        return owns ? invoice : null;
    }
}
