using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #148: a course goes live only with a live lesson (Admin, the publish approval, MCP), and course changes are audited.
public class CourseGoLiveTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private const string Pieter = "pieter@loopcasts.example";

    private static Video Lesson(VideoStatus status = VideoStatus.Live) => new() { Title = "Intro", Position = 1, DurationSeconds = 300, Status = status };

    private async Task<Course> CourseAsync(string status, params Video[] lessons)
    {
        var course = new Course { Title = "MCP basics", Status = status, Level = CourseLevel.Beginner, Videos = [.. lessons] };
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();
        return course;
    }

    private static PageContext Context() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, Pieter)], "test")),
        },
    };

    private CourseModel CoursePage()
    {
        var context = Context();
        return new(Db) { PageContext = context, TempData = new TempDataDictionary(context.HttpContext, new NoTempData()) };
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private Task<List<AuditEntry>> AuditAsync(string action) =>
        Db.AuditEntries.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.Id).ToListAsync();

    [Theory]
    [InlineData("draft", null, "live", false)]                          // no lesson
    [InlineData("draft", VideoStatus.BeingGenerated, "live", false)]    // only a lesson still being made: empty for customers
    [InlineData("draft", VideoStatus.Live, "live", true)]
    [InlineData("live", null, "live", true)]                            // live already (imported without lessons): stays
    [InlineData("draft", null, "retired", true)]
    [InlineData("live", null, "draft", true)]
    public void CheckGoLive_OnlyTheStepToLiveNeedsALiveLesson(string from, VideoStatus? lesson, string to, bool allowed)
    {
        var course = new Course { Title = "MCP basics", Status = from, Videos = lesson is { } s ? [Lesson(s)] : [] };
        Assert.Equal(allowed, CourseCatalogue.CheckGoLive(course, to) is null);
    }

    [Fact]
    public async Task AdminCourse_LiveWithoutLesson_Refused_NothingSaved()
    {
        var course = await CourseAsync("draft");
        var page = CoursePage();

        Assert.IsType<PageResult>(await page.OnPostDetailsAsync(course.Id, CourseLevel.Beginner, "live"));

        Assert.Contains(CourseCatalogue.NeedsALesson, page.ModelState["Details"]!.Errors.Select(e => e.ErrorMessage));
        Assert.Equal("draft", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await AuditAsync("course.changed"));
    }

    [Fact]   // criterion 3: who, which course, what changed
    public async Task AdminCourse_Changes_Audited()
    {
        var course = await CourseAsync("draft", Lesson());

        Assert.IsType<RedirectToPageResult>(await CoursePage().OnPostDetailsAsync(course.Id, CourseLevel.Advanced, "live"));
        await CoursePage().OnPostDetailsAsync(course.Id, CourseLevel.Advanced, "live");   // Save without a change: no line
        await CoursePage().OnPostAddAsync(course.Id);   // the lesson form is empty: refused, so no line
        var page = CoursePage();
        page.Input = new() { Title = "Second", Position = 2, Duration = "02:00" };
        await page.OnPostAddAsync(course.Id);

        var lines = await AuditAsync("course.changed");
        Assert.Equal(["level Beginner → Advanced, status draft → live", "Lesson \"Second\" added."], lines.Select(a => a.Result));
        Assert.All(lines, a => Assert.Equal((Pieter, course.Id.ToString()), (a.Actor, a.Target)));
    }

    [Fact]   // criterion 5: an imported live course without lessons stays live when its level changes
    public async Task AdminCourse_LiveWithoutLesson_KeepsItsStatus()
    {
        var course = await CourseAsync("live");

        Assert.IsType<RedirectToPageResult>(await CoursePage().OnPostDetailsAsync(course.Id, CourseLevel.Advanced, "live"));
        Assert.Equal("live", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]   // the Add form has no status: a new course is a draft, and its line says so
    public async Task AdminCourses_Add_IsADraft_Audited()
    {
        var context = Context();
        var page = new CoursesModel(Db)
        {
            PageContext = context, TempData = new TempDataDictionary(context.HttpContext, new NoTempData()),
            Input = new() { Title = "New one", Level = CourseLevel.Beginner },
        };

        Assert.IsType<RedirectToPageResult>(await page.OnPostAddAsync());

        Assert.Equal("draft", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
        var line = Assert.Single(await AuditAsync("course.added"));
        Assert.Equal((Pieter, "\"New one\" (Beginner, draft)"), (line.Actor, line.Result));
    }

    [Theory]   // review: the rule the other way, so a live course can't become empty by deleting its last lesson
    [InlineData("live", 1, false)]
    [InlineData("live", 2, true)]
    [InlineData("draft", 1, true)]
    public async Task AdminCourse_DeleteLastLiveLessonOfLiveCourse_Refused(string status, int lessons, bool deleted)
    {
        var course = await CourseAsync(status, [.. Enumerable.Range(1, lessons).Select(i => new Video { Title = $"L{i}", Position = i, DurationSeconds = 60 })]);
        var page = CoursePage();

        var result = await page.OnPostDeleteAsync(course.Id, course.Videos[0].Id);

        Assert.Equal(deleted, result is RedirectToPageResult);
        Assert.Equal(lessons - (deleted ? 1 : 0), await Db.Videos.CountAsync());
        Assert.Equal(deleted ? 1 : 0, (await AuditAsync("course.changed")).Count);
        if (!deleted) Assert.Single(page.ModelState["Details"]!.Errors);   // only the reason, no lesson-form errors
    }

    [Fact]   // criterion 2: the publish proposal (agent or MCP) is refused, and re-checked when it is approved
    public async Task Publish_WithoutLiveLesson_RefusedAndRechecked()
    {
        var approvals = _sp.GetRequiredService<Approvals>();
        var empty = await CourseAsync("draft");
        var refused = await approvals.ProposeAsync("course.publish", empty.Id.ToString(), "", "Ready", "mcp: content");
        Assert.Equal(CourseCatalogue.NeedsALesson, refused.Error);

        var ready = new Course { Title = "Ready one", Status = "draft", Videos = [Lesson()] };
        Db.Courses.Add(ready);
        await Db.SaveChangesAsync();
        var proposal = (await approvals.ProposeAsync("course.publish", ready.Id.ToString(), "", "Ready", "agent: Content agent")).Proposal!;
        Db.Videos.RemoveRange(Db.Videos.Where(v => v.CourseId == ready.Id));   // its lesson is deleted before Pieter decides
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var outcome = await approvals.ApproveAsync(proposal.Id,
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, Pieter), new Claim(ClaimTypes.Role, StaffService.Content)], "test")));
        Assert.Equal(CourseCatalogue.NeedsALesson, outcome.Error);
        Assert.Equal("draft", (await Db.Courses.AsNoTracking().SingleAsync(c => c.Id == ready.Id)).Status);
    }

    [Fact]   // criterion 4: course 61 on live, once, audited; never another course
    public async Task RetireEmptyTestCourse_OnceAndOnlyThatOne()
    {
        Db.Courses.AddRange(
            new Course { Id = 61, Title = "jhbjhb", Status = "live" },
            new Course { Id = 62, Title = "Imported, no lessons yet", Status = "live" });
        await Db.SaveChangesAsync();

        Assert.True(await CourseCatalogue.RetireEmptyTestCourseAsync(Db));
        Assert.False(await CourseCatalogue.RetireEmptyTestCourseAsync(Db));   // idempotent: the next start does nothing

        var statuses = await Db.Courses.AsNoTracking().OrderBy(c => c.Id).Select(c => c.Status).ToListAsync();
        Assert.Equal(["retired", "live"], statuses);
        var line = Assert.Single(await AuditAsync("course.changed"));
        Assert.Equal(("system", "61"), (line.Actor, line.Target));
    }

    [Theory]   // anywhere else course 61 is not that test course: untouched
    [InlineData("A real course", 0)]
    [InlineData("jhbjhb", 1)]
    public async Task RetireEmptyTestCourse_OtherTitleOrLessons_Untouched(string title, int lessons)
    {
        Db.Courses.Add(new Course { Id = 61, Title = title, Status = "live", Videos = [.. Enumerable.Repeat(0, lessons).Select(_ => Lesson())] });
        await Db.SaveChangesAsync();

        Assert.False(await CourseCatalogue.RetireEmptyTestCourseAsync(Db));
        Assert.Equal("live", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
    }
}
