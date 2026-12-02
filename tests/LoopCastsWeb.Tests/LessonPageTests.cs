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
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #62: who may watch a lesson (checked on the server), and the chapters the fake progress bar runs through.
public class LessonPageTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<(Course A, Course B)> Courses()
    {
        var a = new Course { Title = "n8n basics", Status = "live" };
        var b = new Course { Title = "Make for teams", Status = "live" };
        Db.Courses.AddRange(a, b);
        await Db.SaveChangesAsync();
        Db.Videos.AddRange(
            new Video { CourseId = a.Id, Title = "Intro", Position = 1, DurationSeconds = 330, Chapters = "00:00 Hello\n02:10 Setup" },
            new Video { CourseId = a.Id, Title = "Next", Position = 2, DurationSeconds = 60, Status = VideoStatus.BeingGenerated });
        await Db.SaveChangesAsync();
        return (a, b);
    }

    private async Task Account(string email, string plan, int? courseId = null, DateOnly? endsOn = null, bool active = true)
    {
        var order = new Order { Name = email, Email = email, Country = "BE", PlanCode = plan, CourseId = courseId, IsPaid = true, AccessKey = "k" };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        Db.Accounts.Add(new Account { OrderId = order.Id, Email = email, StartsOn = Today.AddMonths(-1), EndsOn = endsOn, IsActive = active });
        await Db.SaveChangesAsync();
    }

    [Fact]
    public async Task NoAccount_CannotWatch()
    {
        var (a, _) = await Courses();

        Assert.False(await CustomerData.CanWatchAsync(Db, "nobody@example.com", a.Id));
        Assert.False(await CustomerData.CanWatchAsync(Db, null, a.Id));
    }

    [Fact]
    public async Task SingleCourse_OpensOnlyThatCourse()
    {
        var (a, b) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);

        Assert.True(await CustomerData.CanWatchAsync(Db, "Ann@Example.com", a.Id));
        Assert.False(await CustomerData.CanWatchAsync(Db, "ann@example.com", b.Id));
    }

    [Fact]
    public async Task Subscription_OpensEveryCourse()
    {
        var (a, b) = await Courses();
        await Account("bob@example.com", "yearly", endsOn: Today.AddMonths(11));

        Assert.True(await CustomerData.CanWatchAsync(Db, "bob@example.com", a.Id));
        Assert.True(await CustomerData.CanWatchAsync(Db, "bob@example.com", b.Id));
    }

    [Fact]
    public async Task Expired_OrDeactivated_CannotWatch()
    {
        var (a, _) = await Courses();
        await Account("old@example.com", "monthly", endsOn: Today.AddDays(-1));         // the nightly job did not run yet
        await Account("off@example.com", "yearly", endsOn: Today.AddMonths(3), active: false);

        Assert.False(await CustomerData.CanWatchAsync(Db, "old@example.com", a.Id));
        Assert.False(await CustomerData.CanWatchAsync(Db, "off@example.com", a.Id));
    }

    [Fact]
    public async Task Page_OtherCourse_NoAccess403_NoLessonsLoaded()
    {
        var (a, b) = await Courses();
        await Account("ann@example.com", "single", courseId: b.Id);
        var page = await Page("ann@example.com");

        var result = await page.OnGetAsync(a.Id);

        Assert.IsType<PageResult>(result);
        Assert.True(page.NoAccess);
        Assert.Equal(403, page.Response.StatusCode);
        Assert.Empty(page.Lessons);
    }

    [Fact]
    public async Task Page_Owner_SeesLessonXofY_WithChapters()
    {
        var (a, _) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);
        var page = await Page("ann@example.com");

        await page.OnGetAsync(a.Id, 2);

        Assert.False(page.NoAccess);
        Assert.Equal((2, 2), (page.Number, page.Lessons.Count));
        Assert.Equal(VideoStatus.BeingGenerated, page.Lesson.Status);
        Assert.IsType<NotFoundResult>(await (await Page("ann@example.com")).OnGetAsync(a.Id, 3));
    }

    [Fact]
    public async Task Page_DraftCourse_NotFoundForMembers_AdminMayView()
    {
        var draft = new Course { Title = "Coming soon", Status = "draft" };
        Db.Courses.Add(draft);
        await Db.SaveChangesAsync();
        Db.Videos.Add(new Video { CourseId = draft.Id, Title = "Intro", Position = 1, DurationSeconds = 60 });
        await Db.SaveChangesAsync();
        await Account("bob@example.com", "yearly", endsOn: Today.AddMonths(11));

        Assert.IsType<NotFoundResult>(await (await Page("bob@example.com")).OnGetAsync(draft.Id));
        Assert.IsType<PageResult>(await (await Page("staff@loopcasts.be", admin: true)).OnGetAsync(draft.Id));
    }

    // #89: what a plan card on /My offers, built from the same Opens rule as this page
    private async Task<CustomerData.LessonLink> Card(string email)
    {
        var subs = await CustomerData.SubscriptionsAsync(Db, email);
        return subs.Single().LessonsOn(await CustomerData.WatchableAsync(Db, subs, Today), Today);
    }

    [Fact]   // #89 criteria 1 + 6
    public async Task Card_SingleCourseWithLessons_LinksToIt_AndThePageOpens()
    {
        var (a, _) = await Courses();
        await Account("ann@example.com", "single", courseId: a.Id);

        Assert.Equal(CustomerData.LessonLink.OneCourse, await Card("ann@example.com"));
        var page = await Page("ann@example.com");
        Assert.IsType<PageResult>(await page.OnGetAsync(a.Id));
        Assert.False(page.NoAccess);
    }

    [Fact]   // #89 criterion 2 (also: a draft course's lessons are not for members yet)
    public async Task Card_SingleCourseWithoutLessons_ComingSoon()
    {
        var (_, b) = await Courses();
        var draft = new Course { Title = "Draft", Status = "draft" };
        Db.Courses.Add(draft);
        await Db.SaveChangesAsync();
        Db.Videos.Add(new Video { CourseId = draft.Id, Title = "Intro", Position = 1, DurationSeconds = 60 });
        await Db.SaveChangesAsync();
        await Account("ann@example.com", "single", courseId: b.Id);
        await Account("cas@example.com", "single", courseId: draft.Id);

        Assert.Equal(CustomerData.LessonLink.ComingSoon, await Card("ann@example.com"));
        Assert.Equal(CustomerData.LessonLink.ComingSoon, await Card("cas@example.com"));
    }

    [Fact]   // #89 criterion 3: an all-courses plan points to the Lessons list, which holds every course with lessons
    public async Task Card_AllCoursesPlan_ListsEveryCourseWithLessons()
    {
        var (a, _) = await Courses();
        await Account("bob@example.com", "team", endsOn: Today.AddMonths(11));
        var subs = await CustomerData.SubscriptionsAsync(Db, "bob@example.com");

        Assert.Equal(CustomerData.LessonLink.AllCourses, await Card("bob@example.com"));
        Assert.Equal([a.Id], (await CustomerData.WatchableAsync(Db, subs, Today)).Select(c => c.Id));
    }

    [Fact]   // nothing has lessons yet: say so instead of a link to an empty list
    public async Task Card_AllCoursesPlan_NoLessonsAnywhere_ComingSoon()
    {
        await Account("bob@example.com", "yearly", endsOn: Today.AddMonths(11));
        Assert.Equal(CustomerData.LessonLink.ComingSoon, await Card("bob@example.com"));
    }

    [Fact]   // #89 criterion 4
    public async Task Card_EndedPlan_NoLink()
    {
        var (a, _) = await Courses();
        await Account("old@example.com", "single", courseId: a.Id, endsOn: Today.AddDays(-1));
        await Account("off@example.com", "monthly", endsOn: Today.AddMonths(1), active: false);

        Assert.Equal(CustomerData.LessonLink.None, await Card("old@example.com"));
        Assert.Equal(CustomerData.LessonLink.None, await Card("off@example.com"));
    }

    // Criterion 2: not logged in → ASP.NET sends you to login before OnGetAsync runs
    [Fact]
    public void Page_NeedsLogin() =>
        Assert.True(Attribute.IsDefined(typeof(LessonModel), typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute)));

    [Fact]
    public void ParseChapters_SecondsAndTitles_SkipsBadLines()
    {
        var chapters = CourseCatalogue.ParseChapters("00:00 Hello\r\nnot a chapter\n\n02:10 Setup and run\n1:02:03 Wrap up");

        Assert.Equal([(0, "Hello"), (130, "Setup and run"), (3723, "Wrap up")], chapters);
        Assert.Empty(CourseCatalogue.ParseChapters(null));
    }

    private async Task<LessonModel> Page(string email, bool admin = false)
    {
        var user = await Users.FindByEmailAsync(email);
        if (user is null) await Users.CreateAsync(user = new IdentityUser { UserName = email, Email = email });
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user.Id) };
        if (admin) claims.Add(new Claim(ClaimTypes.Role, AdminSeeder.AdminRole));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new LessonModel(Db, Users)
        {
            PageContext = new PageContext(new ActionContext(http, new RouteData(), new CompiledPageActionDescriptor())),
        };
    }
}
