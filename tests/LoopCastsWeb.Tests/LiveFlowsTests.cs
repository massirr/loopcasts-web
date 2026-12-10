using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LoopCastsWeb.Tests;

/// #163: the site's part of the two live flows. The refund's agent steps are in WorkBoardTests.RefundFlow_...; here
/// its one-click start, and the course flow's start, publish date and newsletter.
public class LiveFlowsTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private const string Marieke = "marieke@loopcasts.admin";
    private static DateOnly Today => Dashboard.Today(DateTime.UtcNow);

    private CourseModel CoursePage()
    {
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, Marieke)], "test")) };
        return new(Db) { PageContext = new() { HttpContext = http }, TempData = new TempDataDictionary(http, new NoTempData()) };
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private async Task<Course> CourseAsync(string status, DateOnly? publishedOn = null, bool lesson = true)
    {
        var course = new Course { Title = $"Course {Guid.NewGuid():N}"[..20], Status = status, Level = CourseLevel.Beginner, PublishedOn = publishedOn,
            Videos = lesson ? [new Video { Title = "Intro", Position = 1, DurationSeconds = 300, Status = VideoStatus.Live }] : [] };
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();
        return course;
    }

    private DateOnly? PublishedOn(int id) => Db.Courses.AsNoTracking().Single(c => c.Id == id).PublishedOn;

    [Fact]   // D5: the bug: a course published here had no date, so the newsletter never saw it
    public async Task GoLive_DatesTheCourse_BothWays_AndTheNewsletterTellsIt()
    {
        var old = new DateOnly(2024, 3, 1);
        var byPage = await CourseAsync("draft");
        var byAction = await CourseAsync("draft", publishedOn: old);   // a planned date from the old catalogue file
        var liveAlready = await CourseAsync("live", publishedOn: old);

        await CoursePage().OnPostDetailsAsync(byPage.Id, CourseLevel.Beginner, "live");
        Assert.Null((await _sp.GetRequiredService<Approvals>().RunNowAsync("course.publish", byAction.Id.ToString(), "", "mcp: agent-content")).Error);
        await CoursePage().OnPostDetailsAsync(liveAlready.Id, CourseLevel.Advanced, "live");   // only the level changes

        Assert.Equal((Today, Today, old), (PublishedOn(byPage.Id), PublishedOn(byAction.Id), PublishedOn(liveAlready.Id)));
        var (material, _) = await MarketingAgent.GatherAsync(Db, DateTime.UtcNow);
        Assert.Equal([byPage.Id, byAction.Id], material!.Courses.Select(c => c.Id).Order());
    }

    [Fact]   // D1: one click = a paid simulated order and the customer's refund ticket, a New case for the orchestrator
    public async Task RefundCustomer_PaidOrderAndATicketToTriage_RemoveTakesIt()
    {
        var sim = new Simulation(_sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<Simulation>.Instance);

        var step = await sim.RefundCustomerAsync(_sp, DateTime.UtcNow);

        var order = await Db.Orders.SingleAsync();
        var ticket = await Db.Tickets.Include(t => t.Messages).SingleAsync();
        Assert.True(order.IsPaid);
        Assert.True(Simulation.IsSimulated(order.Email));
        Assert.Null(order.PaymentId);   // D3: no Stripe payment, so an approved refund is marked only
        Assert.Equal(order.Email, ticket.Email);   // customer_account finds the order (ask_marieke checks it is theirs)
        Assert.Contains("money back", ticket.Messages.Single().Body);
        var c = await Db.Cases.SingleAsync();
        Assert.Equal(($"ticket {ticket.Id}", CaseStage.New), (c.About, c.Stage));
        Assert.True(step.Ticket);
        Assert.Equal(step.Line, sim.Recent.Single()[9..]);   // "HH:mm:ss " + the line

        await Simulation.RemoveAsync(Db, _sp.GetRequiredService<UserManager<IdentityUser>>());
        Assert.False((await Simulation.CountAsync(Db)).Any);
        Assert.Empty(await Db.Cases.ToListAsync());
    }

    [Fact]   // D6: half the new made-up customers take the newsletter, confirmed; Remove takes only them
    public async Task Simulation_Subscribers_Confirmed_RemoveTakesOnlyThem()
    {
        Db.NewsletterSubscribers.Add(new() { Email = "ann@example.com", Token = new string('a', 32), SubscribedAt = DateTime.UtcNow, ConfirmedAt = DateTime.UtcNow });
        await Db.SaveChangesAsync();
        var rnd = new Random(163);
        for (var i = 0; i < 30; i++) await Simulation.StepAsync(_sp, rnd, DateTime.UtcNow);

        var simulated = await Db.NewsletterSubscribers.Where(s => s.Email.EndsWith(Simulation.At)).ToListAsync();
        Assert.NotEmpty(simulated);
        Assert.All(simulated, s => Assert.NotNull(s.ConfirmedAt));
        Assert.Equal(simulated.Count + 1, (await Newsletter.RecipientsAsync(Db)).Count);
        Assert.Equal(simulated.Count, (await Simulation.CountAsync(Db)).Subscribers);

        var removed = await Simulation.RemoveAsync(Db, _sp.GetRequiredService<UserManager<IdentityUser>>());

        Assert.Equal(simulated.Count, removed.Subscribers);
        Assert.Equal("ann@example.com", (await Db.NewsletterSubscribers.SingleAsync()).Email);
    }

    [Fact]   // D4: Marieke picks the course: its outline case opens now for Content, once; audited
    public async Task AskContent_OpensTheOutlineCaseForContent_Once()
    {
        var course = await CourseAsync("draft", lesson: false);
        var withLessons = await CourseAsync("draft");

        var first = CoursePage();
        await first.OnPostAskContentAsync(course.Id);
        var second = CoursePage();
        await second.OnPostAskContentAsync(course.Id);
        var refused = CoursePage();
        await refused.OnPostAskContentAsync(withLessons.Id);

        var c = await Db.Cases.Include(x => x.Events).SingleAsync();
        Assert.Equal(($"course.lessons {course.Id}", StaffService.Content, CaseStage.WithDepartment), (c.About, c.Department, c.Stage));
        Assert.NotEmpty(CourseCatalogue.ParseDrafts(c.Suggestion)!);   // accept_suggestion adds this outline
        Assert.Equal(Marieke, c.Events.Single().Actor);   // the Office's feed: "Marieke De Smet created C-1"
        Assert.StartsWith("Asked.", first.Message);
        Assert.Equal("Not asked: Content is on it already.", second.Message);
        Assert.StartsWith("Not asked:", refused.Message);
        Assert.Single(await Db.AuditEntries.Where(a => a.Action == "course.asked").ToListAsync());
    }
}
