using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #136: agents react within seconds when their work appears. The pages get no runner here (null), so no agent runs
/// in the background of a test; the event runs below are started by the test itself, with the event's trigger.
public class AgentsRealTimeTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private AgentRunner Runner => _sp.GetRequiredService<AgentRunner>();
    private static string Event(string name) => $"event {name}";

    [Fact]   // criterion 1: Mark live; the last lesson of a draft → the content agent asks to publish it
    public async Task MarkLive_LastLessonOfADraft_TheAgentAsksToPublish()
    {
        var course = new Course { Title = "Webhooks", Status = "draft", Videos =
        [
            new Video { Title = "Intro", Position = 1, DurationSeconds = 60 },
            new Video { Title = "Setup", Position = 2, DurationSeconds = 90, Status = VideoStatus.BeingGenerated },
        ] };
        var other = new Course { Title = "Other", Status = "live", Videos = [new Video { Title = "X", Position = 1, DurationSeconds = 60 }] };
        Db.Courses.AddRange(course, other);
        await Db.SaveChangesAsync();
        var setup = course.Videos.Single(v => v.Title == "Setup");

        Assert.IsType<NotFoundResult>(await Page().OnPostLiveAsync(course.Id, other.Videos[0].Id));   // not a lesson of this course
        var page = Page();
        Assert.IsType<RedirectToPageResult>(await page.OnPostLiveAsync(course.Id, setup.Id));
        Assert.Contains("checks if the course can be published", page.Message);
        Assert.Equal(VideoStatus.Live, (await Db.Videos.AsNoTracking().SingleAsync(v => v.Id == setup.Id)).Status);
        Assert.Contains("was live already", (await LiveAgain(course.Id, setup.Id)).Message);

        await Runner.RunOnceAsync(ContentAgent.Definition, Event(ContentAgent.CourseChanged));   // what the page raised
        var c = await Db.Cases.AsNoTracking().SingleAsync();   // #159: on the board for Content
        Assert.Equal(($"course.publish {course.Id}", CaseStage.WithDepartment), (c.About, c.Stage));
    }

    [Fact]   // criterion 2: events and the morning run share the day's cases; #159: at most MaxOpen open, also for Run now
    public async Task EventRuns_ShareTheDaysOutlines()
    {
        Db.Courses.AddRange(Enumerable.Range(1, 7).Select(i => new Course { Title = $"Empty {i}", Status = "live" }));
        await Db.SaveChangesAsync();

        Assert.Equal(ContentAgent.MaxOpen, (await Runner.RunOnceAsync(ContentAgent.Definition, Event(ContentAgent.CourseChanged)))!.Proposals);
        var second = (await Runner.RunOnceAsync(ContentAgent.Definition, Event(ContentAgent.CourseChanged)))!;
        Assert.Equal(0, second.Proposals);
        Assert.Contains("5 more course(s) without lessons wait", second.Log);
        Assert.Equal(0, (await Runner.RunOnceAsync(ContentAgent.Definition, "schedule"))!.Proposals);   // the morning run shares it too
        Assert.Equal(0, (await Runner.RunOnceAsync(ContentAgent.Definition, "run now: pieter@loopcasts.example"))!.Proposals);
    }

    [Fact]   // criteria 2-4: who listens to what, and where the site raises it (only pages of logged-in staff, and the sync)
    public void Agents_ListenWhereTheirWorkAppears()
    {
        Assert.True(ContentAgent.Definition.Trigger.Listens(ContentAgent.CourseChanged));
        Assert.True(SecurityAgent.Definition.Trigger.Listens(SecurityAgent.StaffChanged));
        Assert.True(FinanceAgent.Definition.Trigger.Listens(FinanceAgent.StripeSynced));
        Assert.DoesNotContain(AgentRunner.All, a => a.Key == "customer-service");   // #159: a ticket is a case; no drafts
        Assert.Null(MarketingAgent.Definition.Trigger.OnEvents);   // one newsletter a month: the daily check is enough
        Assert.All(new[] { ContentAgent.Definition, SecurityAgent.Definition, FinanceAgent.Definition },
            a => Assert.NotNull(a.Trigger.DailyAt));   // the daily run still catches what no event told

        static string Source(params string[] path) => File.ReadAllText(Path.Combine([PublicApiTests.RepoRoot(), .. path]));
        foreach (var file in new[] { Source("Pages", "Admin", "Course.cshtml.cs"), Source("Pages", "Admin", "Courses.cshtml.cs") })
            Assert.Contains("Raise(ContentAgent.CourseChanged)", file);
        Assert.Equal(4, Source("Api", "McpTools.cs").Split("Raise(ContentAgent.CourseChanged)").Length - 1);   // add_course, add_video, publish_course, accept_suggestion
        Assert.Equal(2, Source("Pages", "Admin", "People.cshtml.cs").Split("Raise(SecurityAgent.StaffChanged)").Length - 1);
        Assert.Contains("Raise(FinanceAgent.StripeSynced)", Source("Pages", "Admin", "Finance.cshtml.cs"));
        Assert.Contains("FinanceAgent.StripeSynced", Source("Services", "Finance.cs"));   // the background sync
    }

    private CourseModel Page()
    {
        var http = new DefaultHttpContext();
        return new CourseModel(Db) { PageContext = new PageContext { HttpContext = http }, TempData = new TempDataDictionary(http, new NoTempData()) };
    }

    private async Task<CourseModel> LiveAgain(int course, int video)
    {
        var page = Page();
        await page.OnPostLiveAsync(course, video);
        return page;
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
