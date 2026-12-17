using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #63: lessons in Admin → Courses: duration and chapter rules, totals from lessons, validation, import keeps totals.
public class AdminCoursesTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();

    [Theory]
    [InlineData("05:30", 330)]
    [InlineData("5:30", 330)]
    [InlineData("1:02:03", 3723)]
    [InlineData(" 00:45 ", 45)]
    [InlineData("99:59:59", 359999)]
    [InlineData("999999:00:00", null)]          // would overflow int: refused, not saved negative
    [InlineData("99999999999:00:00", null)]
    [InlineData("5:60", null)]
    [InlineData("1:60:00", null)]
    [InlineData("530", null)]
    [InlineData("", null)]
    public void ParseDuration(string text, int? seconds) => Assert.Equal(seconds, CourseCatalogue.ParseDuration(text));

    [Fact]
    public void CheckChapters_GoodLines_NoErrors() =>
        Assert.Empty(CourseCatalogue.CheckChapters("00:00 Hello\r\n\r\n02:10 Setup\n04:59 Wrap-up", 300));

    [Theory]
    [InlineData("Setup at two", "start each line with a time")]
    [InlineData("02:10 Setup\n01:00 Back", "time order")]
    [InlineData("05:00 Too late", "after the end")]
    [InlineData("02:99 Bad seconds", "start each line with a time")]
    public void CheckChapters_BadLines_SayWhatToFix(string text, string expected) =>
        Assert.Contains(CourseCatalogue.CheckChapters(text, 300), e => e.Contains(expected));

    [Fact]
    public void Recalculate_TotalsFromLessons_NoLessonsUnknown()
    {
        var course = new Course { VideoCount = 12, DurationMinutes = 80 };
        course.Videos = [new Video { DurationSeconds = 330 }, new Video { DurationSeconds = 100 }];   // 7 min 10 s
        CourseCatalogue.Recalculate(course);
        Assert.Equal((2, 7), (course.VideoCount, course.DurationMinutes));

        course.Videos.Clear();
        CourseCatalogue.Recalculate(course);
        Assert.Equal((null, null), (course.VideoCount, course.DurationMinutes));
    }

    [Fact]
    public async Task DeleteLastLesson_TotalsNoLongerStale()
    {
        var course = await NewCourse("draft");   // #148: a live course keeps its last live lesson
        await Page(new() { Title = "Intro", Position = 1, Duration = "05:30" }).OnPostAddAsync(course.Id);

        await Page(new()).OnPostDeleteAsync(course.Id, (await Db.Videos.SingleAsync()).Id);

        var saved = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal((null, null), (saved.VideoCount, saved.DurationMinutes));
    }

    // Criterion 6: the admin pages live in Pages/Admin; every page there gets its roles from StaffService (#90):
    // the course pages are for Admin + Content only
    [Fact]
    public void AdminCoursePages_AreInTheLockedAdminFolder()
    {
        Assert.Equal("LoopCastsWeb.Pages.Admin", typeof(CoursesModel).Namespace);
        Assert.Equal("LoopCastsWeb.Pages.Admin", typeof(CourseModel).Namespace);
        var program = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Program.cs"));
        Assert.Contains("AddFolderApplicationModelConvention(\"/Admin\"", program);
        Assert.Contains(".RequireRole(StaffService.RolesFor(page.ViewEnginePath))", program);
        Assert.Equal([StaffService.Admin, StaffService.Content], StaffService.RolesFor("/Admin/Course"));
    }

    private CourseModel Page(CourseModel.NewLesson input)
    {
        var http = new DefaultHttpContext();
        return new CourseModel(Db)
        {
            Input = input,
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, new FakeTempData()),
        };
    }

    private class FakeTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private async Task<Course> NewCourse(string status = "live")
    {
        var course = new Course { Title = "n8n basics", Status = status, VideoCount = 12, DurationMinutes = 80 };
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();
        return course;
    }

    [Fact]
    public async Task AddLesson_Valid_SavedAndTotalsRecalculated()
    {
        var course = await NewCourse();

        var result = await Page(new() { Title = "Intro", Position = 1, Duration = "05:30", Chapters = "00:00 Hello\n02:10 Setup" }).OnPostAddAsync(course.Id);

        Assert.IsType<RedirectToPageResult>(result);
        var saved = await Db.Courses.Include(c => c.Videos).AsNoTracking().SingleAsync();
        Assert.Equal((1, 6), (saved.VideoCount, saved.DurationMinutes));   // 5:30 → 6 min, the CSV 12 videos/80 min replaced
        Assert.Equal("00:00 Hello\n02:10 Setup", saved.Videos.Single().Chapters);
    }

    [Theory]
    [InlineData("", 2, "05:30", null)]                  // empty title
    [InlineData("Intro", 1, "05:30", null)]             // position 1 already used
    [InlineData("Intro", 2, "five minutes", null)]      // bad duration
    [InlineData("Intro", 2, "05:30", "Setup at two")]   // bad chapter line
    public async Task AddLesson_Invalid_NothingSaved(string title, int position, string duration, string? chapters)
    {
        var course = await NewCourse();
        await Page(new() { Title = "First", Position = 1, Duration = "01:00" }).OnPostAddAsync(course.Id);

        var page = Page(new() { Title = title, Position = position, Duration = duration, Chapters = chapters });
        if (title == "") page.ModelState.AddModelError("Input.Title", "Give the lesson a title.");   // what [Required] does during binding
        var result = await page.OnPostAddAsync(course.Id);

        Assert.IsType<PageResult>(result);
        Assert.Equal(1, await Db.Videos.CountAsync());
    }

    [Fact]   // #84 review: the shared rules must not collapse several chapter errors into one
    public async Task AddLesson_TwoBadChapterLines_BothShown()
    {
        var course = await NewCourse();
        var page = Page(new() { Title = "Intro", Position = 1, Duration = "05:30", Chapters = "Setup\n09:00 Late" });

        await page.OnPostAddAsync(course.Id);

        Assert.Equal(2, page.ModelState["Input.Chapters"]!.Errors.Count);
    }

    [Fact]
    public async Task DeleteLesson_OtherCoursesLesson_NotFound()
    {
        var course = await NewCourse();
        var other = new Course { Title = "Other", Status = "live" };
        Db.Courses.Add(other);
        await Db.SaveChangesAsync();
        await Page(new() { Title = "Intro", Position = 1, Duration = "05:30" }).OnPostAddAsync(other.Id);
        var otherLesson = await Db.Videos.SingleAsync();

        var result = await Page(new()).OnPostDeleteAsync(course.Id, otherLesson.Id);

        Assert.IsType<NotFoundResult>(result);
        Assert.Equal(1, await Db.Videos.CountAsync());
    }

    [Fact]
    public async Task CatalogueImport_CourseWithLessons_KeepsLessonTotals()
    {
        var course = await NewCourse();
        await Page(new() { Title = "Intro", Position = 1, Duration = "05:30" }).OnPostAddAsync(course.Id);
        var csv = Path.GetTempFileName();
        File.WriteAllLines(csv, ["title;level;videos;total_duration;status;published;single_price", "n8n basics;beginner;12;1h20;live;14/03/2023;39"]);

        await CourseCsvImporter.SeedAsync(Db, csv, NullLogger.Instance);

        var saved = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal((1, 6), (saved.VideoCount, saved.DurationMinutes));
    }

    // #78: publish / retire from Admin → Course; the catalogue import no longer overwrites an admin change
    [Theory]
    [InlineData("live", true)]
    [InlineData("draft", false)]
    [InlineData("retired", false)]
    public async Task Details_Status_ShowsOrHidesOnCoursesPage(string status, bool shown)
    {
        var course = new Course { Title = "New in admin", Status = "draft", Level = CourseLevel.Beginner, Videos = [new() { Title = "Intro", Position = 1, DurationSeconds = 300 }] };   // #148
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();

        var result = await Page(new()).OnPostDetailsAsync(course.Id, CourseLevel.Advanced, status);

        Assert.IsType<RedirectToPageResult>(result);
        var courses = new LoopCastsWeb.Pages.CoursesModel(Db, _sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>())
        {
            PageContext = new PageContext { ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) },
        };
        await courses.OnGetAsync();
        Assert.Equal(shown, courses.Courses.Any(c => c.Title == "New in admin"));
        var saved = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal((CourseLevel.Advanced, status, true), (saved.Level, saved.Status, saved.EditedInAdmin));
    }

    [Theory]
    [InlineData("published", CourseLevel.Advanced)]
    [InlineData(null, CourseLevel.Advanced)]
    [InlineData("retired", null)]                  // level missing or garbage → null, not "Beginner"
    [InlineData("retired", (CourseLevel)99)]
    public async Task Details_UnknownStatusOrLevel_Refused(string? status, CourseLevel? level)
    {
        var course = await NewCourse();

        var result = await Page(new()).OnPostDetailsAsync(course.Id, level, status);

        Assert.IsType<PageResult>(result);
        Assert.Equal(("live", false), await Db.Courses.Select(c => ValueTuple.Create(c.Status, c.EditedInAdmin)).SingleAsync());
    }

    [Fact]
    public async Task CatalogueImport_CourseChangedInAdmin_LeftAlone()
    {
        var course = await NewCourse();   // "n8n basics", live, from the catalogue
        await Page(new()).OnPostDetailsAsync(course.Id, CourseLevel.Advanced, "retired");
        var csv = Path.GetTempFileName();
        File.WriteAllLines(csv, ["title;level;videos;total_duration;status;published;single_price", "n8n basics;beginner;12;1h20;live;14/03/2023;39"]);

        await CourseCsvImporter.SeedAsync(Db, csv, NullLogger.Instance);

        var saved = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal((CourseLevel.Advanced, "retired"), (saved.Level, saved.Status));
    }

    [Fact]
    public async Task RetiredCourse_StaysOnTheBuyersMyCourses()
    {
        var course = await NewCourse();
        var order = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "single", CourseId = course.Id, Price = 29m, AccessKey = "k" };
        Db.Orders.Add(order);
        await Db.SaveChangesAsync();
        Db.Accounts.Add(new Account { Email = "ann@example.com", OrderId = order.Id, StartsOn = new DateOnly(2026, 11, 1) });
        await Db.SaveChangesAsync();

        await Page(new()).OnPostDetailsAsync(course.Id, CourseLevel.Beginner, "retired");

        var mine = await CustomerData.SubscriptionsAsync(Db, "ann@example.com");
        Assert.Contains("n8n basics", Assert.Single(mine).PlanName);
    }
}
