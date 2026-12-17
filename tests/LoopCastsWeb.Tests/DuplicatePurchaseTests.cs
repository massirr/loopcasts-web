using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #210 duplicate purchases (spec docs/specs/done/210-duplicate-purchases.md): a course you can already watch shows "Watch lessons"
/// instead of Buy, and the server refuses a second single-course order for it, with a text that names no owner.
public class DuplicatePurchaseTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    /// A: live with a lesson · B: live, no lessons yet.
    private async Task<(Course A, Course B)> Courses()
    {
        var a = new Course { Title = "n8n basics", Status = "live" };
        var b = new Course { Title = "Make for teams", Status = "live" };
        Db.Courses.AddRange(a, b);
        await Db.SaveChangesAsync();
        Db.Videos.Add(new Video { CourseId = a.Id, Title = "Intro", Position = 1, DurationSeconds = 60 });
        await Db.SaveChangesAsync();
        return (a, b);
    }

    private async Task Account(string email, string plan, int? courseId = null, DateOnly? endsOn = null, bool active = true, string? buyer = null)
    {
        var order = new Order { Name = email, Email = buyer ?? email, Country = "BE", PlanCode = plan, CourseId = courseId, IsPaid = true, AccessKey = "k" };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        Db.Accounts.Add(new Account { OrderId = order.Id, Email = email, StartsOn = Today.AddMonths(-1), EndsOn = endsOn, IsActive = active });
        await Db.SaveChangesAsync();
    }

    private async Task<IdentityUser> Login(string email)
    {
        var user = new IdentityUser { UserName = email, Email = email };
        await Users.CreateAsync(user);
        return user;
    }

    private static PageContext Context(IdentityUser? user) => new(new ActionContext(
        new DefaultHttpContext { User = user is null ? new ClaimsPrincipal(new ClaimsIdentity())
            : new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], "test")) },
        new RouteData(), new CompiledPageActionDescriptor()));

    private OrderModel OrderPage(IdentityUser? user, Order order) =>
        new(Db, new ViesClient(new HttpClient(), NullLogger<ViesClient>.Instance), Users) { Order = order, PageContext = Context(user) };

    private static Order Single(int courseId, string email = "") =>
        new() { Name = "Ann", Email = email, Country = "BE", PlanCode = "single", CourseId = courseId };

    // ---- criteria 1 + 2 + 5: which courses are open (the rule behind Watch vs Buy) ----

    [Fact]   // criterion 1: own single course → open, with lessons; the other course stays closed (Buy)
    public async Task OpenCourses_SingleCourse_OnlyThatOne()
    {
        var (a, b) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);

        var open = await CustomerData.OpenCoursesAsync(Db, "Ann@Example.com", [a.Id, b.Id]);

        Assert.Equal(new Dictionary<int, bool> { [a.Id] = true }, open);
    }

    [Fact]   // criterion 1: a subscription (or a team seat: same rule) opens every course; B has no lessons yet
    public async Task OpenCourses_Subscription_All_WithLessonFlag()
    {
        var (a, b) = await Courses();
        await Account("bob@example.com", "yearly", endsOn: Today.AddMonths(11));

        var open = await CustomerData.OpenCoursesAsync(Db, "bob@example.com", [a.Id, b.Id]);

        Assert.Equal(new Dictionary<int, bool> { [a.Id] = true, [b.Id] = false }, open);
    }

    [Fact]   // criterion 1: a team seat opens every course for the seat's own e-mail, not only for the buyer
    public async Task OpenCourses_TeamSeat_All()
    {
        var (a, b) = await Courses();
        await Account("colleague@example.com", "team", endsOn: Today.AddMonths(11), buyer: "boss@example.com");

        var open = await CustomerData.OpenCoursesAsync(Db, "colleague@example.com", [a.Id, b.Id]);

        Assert.Equal([a.Id, b.Id], open.Keys.Order());
    }

    [Fact]   // criteria 2 + 5: a visitor, an expired plan and a refunded (deactivated) order open nothing → Buy
    public async Task OpenCourses_VisitorExpiredRefunded_None()
    {
        var (a, b) = await Courses();
        await Account("old@example.com", "monthly", endsOn: Today.AddDays(-1));
        await Account("refunded@example.com", "single", courseId: a.Id, endsOn: Today, active: false);

        Assert.Empty(await CustomerData.OpenCoursesAsync(Db, null, [a.Id, b.Id]));
        Assert.Empty(await CustomerData.OpenCoursesAsync(Db, "old@example.com", [a.Id, b.Id]));
        Assert.Empty(await CustomerData.OpenCoursesAsync(Db, "refunded@example.com", [a.Id, b.Id]));
    }

    [Fact]   // criteria 1 + 2 on /Courses/{id}: the owner gets Open, a visitor gets Buy (null)
    public async Task CoursePage_OpenOnlyForOwner()
    {
        var (a, _) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);
        var ann = await Login("ann@example.com");

        var owner = new CourseModel(Db, Users) { PageContext = Context(ann) };
        await owner.OnGetAsync(a.Id);
        var visitor = new CourseModel(Db, Users) { PageContext = Context(null) };
        await visitor.OnGetAsync(a.Id);

        Assert.True(owner.Open);
        Assert.Null(visitor.Open);
    }

    // ---- criteria 3 + 4: the server refuses a second order ----

    [Fact]   // criterion 3: a guest typing an e-mail that can already watch the course → refused, no order saved
    public async Task Order_Guest_EmailWithAccess_Refused()
    {
        var (a, _) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);
        var before = await Db.Orders.CountAsync();

        var page = OrderPage(null, Single(a.Id, " ANN@example.com "));
        var result = await page.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(OrderModel.DuplicateMessage, Assert.Single(page.ModelState["Order.CourseId"]!.Errors).ErrorMessage);
        Assert.Equal(before, await Db.Orders.CountAsync());   // no order → no Pay page, so no payment and no invoice
        Assert.Empty(await Db.Invoices.ToListAsync());
    }

    [Fact]   // criterion 3: logged in with a subscription → a single course is already open, so refused too
    public async Task Order_LoggedIn_Subscriber_Refused()
    {
        var (_, b) = await Courses();
        await Account("bob@example.com", "yearly", endsOn: Today.AddMonths(11));
        var bob = await Login("bob@example.com");
        var before = await Db.Orders.CountAsync();

        var page = OrderPage(bob, Single(b.Id, "someone-else@example.com"));   // the form's e-mail is ignored when logged in

        Assert.IsType<PageResult>(await page.OnPostAsync());
        Assert.Equal(before, await Db.Orders.CountAsync());
        // logged in: the text may say it's yours (only your own access), and doesn't send you to a login you already have
        Assert.Equal(OrderModel.AlreadyYoursMessage, Assert.Single(page.ModelState["Order.CourseId"]!.Errors).ErrorMessage);
    }

    [Fact]   // criteria 3 + 5: a team seat holder is refused; an expired subscriber may buy the course again
    public async Task Order_TeamSeatRefused_ExpiredAllowed()
    {
        var (a, _) = await Courses();
        await Account("colleague@example.com", "team", endsOn: Today.AddMonths(11), buyer: "boss@example.com");
        await Account("old@example.com", "monthly", endsOn: Today.AddDays(-1));

        Assert.IsType<PageResult>(await OrderPage(null, Single(a.Id, "colleague@example.com")).OnPostAsync());
        Assert.IsType<RedirectToPageResult>(await OrderPage(null, Single(a.Id, "old@example.com")).OnPostAsync());
    }

    [Fact]   // criteria 3 + 5: the other course, or the same course after a refund, can still be ordered
    public async Task Order_OtherCourse_OrAfterRefund_Allowed()
    {
        var (a, b) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);
        await Account("ref@example.com", "single", courseId: a.Id, endsOn: Today, active: false);

        Assert.IsType<RedirectToPageResult>(await OrderPage(null, Single(b.Id, "ann@example.com")).OnPostAsync());
        Assert.IsType<RedirectToPageResult>(await OrderPage(null, Single(a.Id, "ref@example.com")).OnPostAsync());
    }

    [Fact]   // criterion 4: the refusal names no e-mail and no course, so a stranger learns nothing about an owner
    public void DuplicateMessage_IsNeutral()
    {
        Assert.DoesNotContain("@", OrderModel.DuplicateMessage);
        Assert.DoesNotContain("already", OrderModel.DuplicateMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Log in", OrderModel.DuplicateMessage);
    }

    // ---- criteria 1 + 2 in the real app: what the browser sees ----

    [Fact]
    public async Task RealApp_CoursesShowWatchForOwner_BuyForVisitor()
    {
        using var app = new AppHost();
        var password = await app.UserAsync("cara@example.com", null);
        int owned, other;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var a = new Course { Title = "Zz owned course", Status = "live", PublishedOn = Today.AddYears(1) };   // newest: on the home page too
            var b = new Course { Title = "Zz other course", Status = "live" };
            db.Courses.AddRange(a, b);
            await db.SaveChangesAsync();
            db.Videos.Add(new Video { CourseId = a.Id, Title = "Intro", Position = 1, DurationSeconds = 60 });
            var order = new Order { Name = "Cara", Email = "cara@example.com", Country = "BE", PlanCode = "single", CourseId = a.Id, IsPaid = true, AccessKey = "k" };
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            db.Accounts.Add(new Account { OrderId = order.Id, Email = "cara@example.com", StartsOn = Today, IsActive = true });
            await db.SaveChangesAsync();
            (owned, other) = (a.Id, b.Id);
        }

        var visitor = app.Browser();
        var asVisitor = await visitor.GetStringAsync("/Courses?q=Zz");
        Assert.DoesNotContain("Watch lessons", asVisitor);
        Assert.Contains($"course={owned}", asVisitor);

        var cara = app.Browser();
        await AppHost.LogInAsync(cara, "cara@example.com", password);
        var list = await cara.GetStringAsync("/Courses?q=Zz");
        Assert.Contains($"href=\"/Lesson/{owned}\"", list);
        Assert.DoesNotContain($"course={owned}\"", list);          // no Buy link for the owned course
        Assert.Contains($"course={other}", list);                  // Buy stays for the other one

        var page = await cara.GetStringAsync($"/Courses/{owned}");
        Assert.Contains("Watch lessons", page);
        Assert.DoesNotContain("/Order", page);

        var home = await cara.GetStringAsync("/");                  // the six newest courses use the same card
        Assert.Contains($"href=\"/Lesson/{owned}\"", home);
        Assert.DoesNotContain($"course={owned}\"", home);
    }

    [Fact]   // criterion 1 without lessons yet: no Watch link (it would end on 404) and no Buy, but a short line
    public async Task RealApp_OwnedCourseWithoutLessons_ComingSoon()
    {
        using var app = new AppHost();
        var password = await app.UserAsync("dan@example.com", null);
        int id;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var c = new Course { Title = "Zz empty course", Status = "live" };
            db.Courses.Add(c);
            await db.SaveChangesAsync();
            var order = new Order { Name = "Dan", Email = "dan@example.com", Country = "BE", PlanCode = "single", CourseId = c.Id, IsPaid = true, AccessKey = "k" };
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            db.Accounts.Add(new Account { OrderId = order.Id, Email = "dan@example.com", StartsOn = Today, IsActive = true });
            await db.SaveChangesAsync();
            id = c.Id;
        }
        var dan = app.Browser();
        await AppHost.LogInAsync(dan, "dan@example.com", password);

        foreach (var html in new[] { await dan.GetStringAsync("/Courses?q=Zz"), await dan.GetStringAsync($"/Courses/{id}") })
        {
            Assert.Contains("In your courses. Lessons coming soon.", html);
            Assert.DoesNotContain($"/Lesson/{id}", html);
            Assert.DoesNotContain($"course={id}\"", html);
        }
    }
}
