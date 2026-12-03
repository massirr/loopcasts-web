using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #102: Yasmine's agent drafts the monthly newsletter (new courses, a lesson, real prices); she approves or edits it;
/// a week after one went out she gets its numbers and one suggestion.
public class MarketingAgentTests
{
    /// The first Monday of December 2026, 09:30 in Brussels (the agent's time).
    private static readonly DateTime Monday = new(2026, 12, 7, 8, 30, 0, DateTimeKind.Utc);
    private static readonly ClaimsPrincipal Yasmine = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "yasmine@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Marketing)], "test"));

    /// Courses around `today`: two new and live (one with lessons), one old, one planned for later, one draft;
    /// two confirmed subscribers and one who never clicked the link; Yasmine in Marketing (she gets the reports).
    private static async Task<(IServiceProvider Sp, AppDbContext Db, FakeApi N8n)> SeedAsync(DateOnly today, HttpMessageHandler? claude = null,
        HttpStatusCode n8nStatus = HttpStatusCode.OK)
    {
        var n8n = new FakeApi(n8nStatus, "{}");
        var config = new Dictionary<string, string?> { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x", ["App:BaseUrl"] = "https://loopcasts.test" };
        if (claude is not null) config["Anthropic:ApiKey"] = "test-key-not-real";
        var sp = TestDb.Services(n8n: n8n, config: config, claude: claude);
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        await sp.GetRequiredService<StaffService>().InviteAsync("Yasmine El Amrani", "yasmine@loopcasts.example", [StaffService.Marketing], "seed");

        var db = sp.GetRequiredService<AppDbContext>();
        db.Courses.AddRange(
            new Course { Title = "n8n basics", Level = CourseLevel.Beginner, Status = "live", PublishedOn = today.AddDays(-17), VideoCount = 2, DurationMinutes = 12,
                Videos = [new() { Title = "Your first workflow", Position = 1, DurationSeconds = 330, Status = VideoStatus.Live },
                          new() { Title = "Triggers", Position = 2, DurationSeconds = 390, Status = VideoStatus.Live }] },
            new Course { Title = "AI agents", Level = CourseLevel.Advanced, Status = "live", PublishedOn = today.AddDays(-6) },
            new Course { Title = "Old course", Level = CourseLevel.Beginner, Status = "live", PublishedOn = today.AddDays(-67) },
            new Course { Title = "Planned course", Level = CourseLevel.Beginner, Status = "live", PublishedOn = today.AddDays(13) },
            new Course { Title = "Draft course", Level = CourseLevel.Beginner, Status = "draft" });
        db.NewsletterSubscribers.AddRange(
            new NewsletterSubscriber { Email = "ann@example.com", Token = new string('a', 32), SubscribedAt = Monday.AddDays(-60), ConfirmedAt = Monday.AddDays(-60) },
            new NewsletterSubscriber { Email = "bob@example.com", Token = new string('b', 32), SubscribedAt = Monday.AddDays(-60), ConfirmedAt = Monday.AddDays(-60) },
            new NewsletterSubscriber { Email = "cas@example.com", Token = new string('c', 32), SubscribedAt = Monday.AddDays(-60) });
        await db.SaveChangesAsync();
        n8n.Requests.Clear();   // the invitation mail
        return (sp, db, n8n);
    }

    private static AgentContext Context(IServiceProvider sp, DateTime nowUtc, bool dryRun, string trigger) =>
        new(MarketingAgent.Definition, MarketingAgent.Definition.Instructions, sp.GetRequiredService<AppDbContext>(),
            sp.GetRequiredService<Approvals>(), sp.GetRequiredService<TextPolish>(), sp.GetRequiredService<McpReader>(),
            sp.GetRequiredService<N8nNotifier>(), nowUtc) { DryRun = dryRun, Trigger = trigger };

    private static async Task<AgentContext> RunAsync(IServiceProvider sp, DateTime nowUtc, bool dryRun = false, string trigger = "schedule")
    {
        var ctx = Context(sp, nowUtc, dryRun, trigger);
        await MarketingAgent.Definition.Run(ctx);
        return ctx;
    }

    private static List<JsonObject> Sent(FakeApi n8n, string evt) =>
        n8n.Requests.Select(r => JsonNode.Parse(r.Body!)!.AsObject()).Where(m => (string?)m["event"] == evt).ToList();

    /// Admin › Newsletter as Yasmine sees it (a page model with her login, like a request would build it).
    private static NewsletterModel Page(IServiceProvider sp)
    {
        var http = new DefaultHttpContext { User = Yasmine };
        return new(sp.GetRequiredService<Newsletter>(), sp.GetRequiredService<AppDbContext>())
            { PageContext = new PageContext { HttpContext = http }, TempData = new TempDataDictionary(http, new NoTempData()) };
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private static string Euro(string plan) => $"€{VatCalculator.ConsumerPrice(Plans.Find(plan)!.Price):0.00}";

    [Theory]
    [InlineData("2026-12-03", "2026-12-07")]
    [InlineData("2026-06-01", "2026-06-01")]   // the 1st is a Monday
    [InlineData("2026-11-15", "2026-11-02")]   // already past it
    [InlineData("2027-01-01", "2027-01-04")]
    public void FirstMonday_OfTheMonth(string day, string monday) =>
        Assert.Equal(DateOnly.Parse(monday), MarketingAgent.FirstMonday(DateOnly.Parse(day)));

    [Fact]   // criterion 1: not before the first Monday; the log says when
    public async Task Run_BeforeTheFirstMonday_NoDraft()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));

        var ctx = await RunAsync(sp, Monday.AddDays(-4));

        Assert.Empty(db.Proposals);
        Assert.Contains("from the first Monday of the month (07/12/2026)", ctx.LogText);

        await RunAsync(sp, Monday.AddDays(-4), trigger: "run now: yasmine@loopcasts.example");   // a person asks: that day
        Assert.Equal("2026-12", db.Proposals.Single().Target);
    }

    [Fact]   // criteria 1, 6: the courses published since, one lesson of them, prices from Plans incl. VAT; no address
    public async Task Run_DraftsNewCoursesALessonAndRealPrices()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));

        var ctx = await RunAsync(sp, Monday);

        var p = Assert.Single(db.Proposals);
        Assert.Equal((MarketingAgent.SendAction, "2026-12", StaffService.Marketing, ProposalStatus.Pending), (p.Type, p.Target, p.Department, p.Status));
        Assert.Equal("2 course(s) published since 06/11/2026.", p.Reason);   // the first time: the last 31 days
        var draft = Newsletter.ParseDraft(p.Payload)!;
        Assert.Equal("New at LoopCasts: n8n basics and 1 more", draft.Subject);
        Assert.StartsWith(MarketingAgent.Opening, draft.Text);
        Assert.Contains("- n8n basics (Beginner, 2 videos, 12 min)", draft.Text);
        Assert.Contains("- AI agents (Advanced)", draft.Text);
        foreach (var other in new[] { "Old course", "Planned course", "Draft course", "@", "token" }) Assert.DoesNotContain(other, draft.Text);
        Assert.Contains("Try “Your first workflow”, lesson 1 of n8n basics (6 min).", draft.Text);
        foreach (var plan in new[] { "monthly", "yearly", "team" }) Assert.Contains(Euro(plan), draft.Text);
        Assert.Contains("Prices incl. 21% VAT.", draft.Text);
        Assert.Contains("https://loopcasts.test/Pricing", draft.Text);
        Assert.Contains("https://loopcasts.test/Courses", draft.Text);
        Assert.Equal("The newsletter of December 2026", await MarketingAgent.DescribeSendAsync(db, p.Target));
        Assert.Equal($"/Admin/Newsletter?draft={p.Id}", MarketingAgent.EditPage(p));
        Assert.Equal(1, ctx.Proposals);
    }

    [Fact]   // criterion 1: once a month: not while a draft waits or after a "no", nor when one went out this month;
             // an expired draft is drafted again
    public async Task Run_OnceAMonth()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);

        var again = await RunAsync(sp, Monday.AddDays(3));

        var p = Assert.Single(db.Proposals);
        Assert.Contains("The newsletter of December 2026 was drafted already", again.LogText);
        p.Status = ProposalStatus.Rejected;
        await db.SaveChangesAsync();
        await RunAsync(sp, Monday.AddDays(4));
        Assert.Single(db.Proposals);
        p.Status = ProposalStatus.Expired;
        await db.SaveChangesAsync();
        await RunAsync(sp, Monday.AddDays(5));
        Assert.Equal([ProposalStatus.Expired, ProposalStatus.Pending], db.Proposals.OrderBy(x => x.Id).Select(x => x.Status));

        var (sp2, db2, _) = await SeedAsync(DateOnly.FromDateTime(Monday));
        db2.SentNewsletters.Add(new SentNewsletter { Subject = "Hello", Text = "Hi", SentAt = Monday.AddDays(-5), SentBy = "yasmine@loopcasts.example", Recipients = 2 });
        await db2.SaveChangesAsync();
        Assert.Contains("A newsletter went out in December 2026 already", (await RunAsync(sp2, Monday)).LogText);
        Assert.Empty(db2.Proposals);
    }

    [Fact]   // criterion 2: nothing published since the last newsletter → no draft, and the log says why
    public async Task Run_NothingNew_NoDraft_LogSaysWhy()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await db.Courses.Where(c => c.PublishedOn > DateOnly.FromDateTime(Monday).AddDays(-31)).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, "draft"));

        var ctx = await RunAsync(sp, Monday);

        Assert.Empty(db.Proposals);
        Assert.Contains("No course published since 06/11/2026: nothing new to tell, no draft.", ctx.LogText);
    }

    [Fact]   // criterion 2: "since the last newsletter" counts in Brussels days
    public async Task Gather_SinceTheLastNewsletter_BrusselsDay()
    {
        var (_, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));
        // 30/11 23:30 UTC = 1 December in Brussels: "since" is that day; the course of 1 December isn't newer than it
        db.SentNewsletters.Add(new SentNewsletter { Subject = "Hello", Text = "Hi", SentAt = new DateTime(2026, 11, 30, 23, 30, 0, DateTimeKind.Utc),
            SentBy = "yasmine@loopcasts.example", Recipients = 2 });
        await db.SaveChangesAsync();

        var (material, why) = await MarketingAgent.GatherAsync(db, Monday);

        Assert.Null(material);
        Assert.Equal("No course published since 01/12/2026 (the last newsletter): nothing new to tell, no draft.", why);
        var (january, _) = await MarketingAgent.GatherAsync(db, new DateTime(2027, 1, 4, 8, 30, 0, DateTimeKind.Utc));
        Assert.Equal(["Planned course"], january!.Courses.Select(c => c.Title));   // published on 20/12 since
    }

    [Fact]   // criterion 3: Marketing approves → only the confirmed subscribers get it, each with their own unsubscribe link
    public async Task Approve_SendsToConfirmedSubscribersOnly()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);
        var p = db.Proposals.Single();

        var outcome = await sp.GetRequiredService<Approvals>().ApproveAsync(p.Id, Yasmine);

        Assert.Null(outcome.Error);
        var mails = Sent(n8n, "newsletter.mail");
        Assert.Equal(["ann@example.com", "bob@example.com"], mails.Select(m => (string)m["to"]!));
        Assert.Contains($"/Newsletter/Unsubscribe?token={new string('a', 32)}", (string)mails[0]["text"]!);
        Assert.Contains($"/Newsletter/Unsubscribe?token={new string('b', 32)}", (string)mails[1]["text"]!);
        var sent = db.SentNewsletters.AsNoTracking().Single();
        Assert.Equal(("New at LoopCasts: n8n basics and 1 more", "yasmine@loopcasts.example", 2), (sent.Subject, sent.SentBy, sent.Recipients));
        Assert.Equal(ProposalStatus.Approved, db.Proposals.AsNoTracking().Single().Status);
    }

    [Fact]   // criterion 3: nobody to send it to → the approval fails and says why; nothing sent
    public async Task Approve_NobodyToSendTo_Fails()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await db.NewsletterSubscribers.ExecuteUpdateAsync(s => s.SetProperty(x => x.UnsubscribedAt, Monday));
        await RunAsync(sp, Monday);   // drafted all the same: Yasmine may want it ready

        var outcome = await sp.GetRequiredService<Approvals>().ApproveAsync(db.Proposals.Single().Id, Yasmine);

        Assert.Equal("Nobody to send it to yet: no confirmed subscribers.", outcome.Error);
        Assert.Equal(ProposalStatus.Failed, db.Proposals.AsNoTracking().Single().Status);
        Assert.Empty(Sent(n8n, "newsletter.mail"));
        Assert.Empty(db.SentNewsletters);
    }

    [Fact]   // criteria 1, 3: a newsletter sent by hand while the draft waited → approving the draft fails: no second one
    public async Task Approve_AfterOneWentOutByHand_Fails()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);
        Assert.Null((await sp.GetRequiredService<Newsletter>().SendAsync("December news", "Hi all", "yasmine@loopcasts.example", DateTime.UtcNow)).Error);

        var outcome = await sp.GetRequiredService<Approvals>().ApproveAsync(db.Proposals.Single().Id, Yasmine);

        Assert.Equal("A newsletter went out after this draft was made: it isn't sent a second time.", outcome.Error);
        Assert.Equal(2, Sent(n8n, "newsletter.mail").Count);   // the one by hand only
    }

    [Fact]   // criterion 3: approved but n8n doesn't take it → in the audit log, and the next run drafts it again;
             // Send on the page with n8n down → the draft waits in Approvals again
    public async Task N8nDown_NotSent_DraftedAgain()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday), n8nStatus: HttpStatusCode.InternalServerError);
        await RunAsync(sp, Monday);

        Assert.Null((await sp.GetRequiredService<Approvals>().ApproveAsync(db.Proposals.Single().Id, Yasmine)).Error);

        Assert.Empty(db.SentNewsletters);
        Assert.Contains(db.AuditEntries, a => a.Action == "proposal.failed" && a.Result.StartsWith("Approved, but not sent: n8n"));
        await RunAsync(sp, Monday.AddDays(1));
        var again = db.Proposals.AsNoTracking().Single(p => p.Status == ProposalStatus.Pending);
        Assert.Equal("2026-12", again.Target);

        var page = Page(sp);
        await page.OnGetAsync(again.Id);
        Assert.IsType<PageResult>(await page.OnPostAsync());
        Assert.StartsWith("n8n isn't set up or didn't answer", page.Error);
        Assert.Equal(ProposalStatus.Pending, db.Proposals.AsNoTracking().Single(p => p.Id == again.Id).Status);
        Assert.Contains(db.AuditEntries, a => a.Action == "proposal.reopened" && a.Target == $"proposal {again.Id}");
        Assert.Empty(db.SentNewsletters);
    }

    [Fact]   // criterion 3: "Change it first" opens Admin › Newsletter filled with the draft; Send there settles the proposal
    public async Task EditPage_FilledWithTheDraft_SendSettlesIt()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);
        var p = db.Proposals.Single();

        var page = Page(sp);
        await page.OnGetAsync(p.Id);
        var other = Page(sp);
        await other.OnGetAsync(p.Id + 99);

        var draft = Newsletter.ParseDraft(p.Payload)!;
        Assert.Equal((draft.Subject, draft.Text, p.Id, "December 2026"), (page.Subject, page.Text, page.DraftId, page.DraftMonth));
        Assert.Equal(((string?)null, (int?)null), (other.Subject, other.DraftId));   // an unknown draft: an empty form

        page.Text += "\nSee you next month!";   // the form posts back the edited text and the hidden DraftId
        Assert.IsType<RedirectToPageResult>(await page.OnPostAsync());

        Assert.Equal("Sent to 2 subscribers.", page.Message);
        Assert.Equal(2, Sent(n8n, "newsletter.mail").Count);
        var settled = db.Proposals.AsNoTracking().Single();
        Assert.Equal((ProposalStatus.Approved, "yasmine@loopcasts.example"), (settled.Status, settled.DecidedBy));
        Assert.StartsWith("Sent from Admin › Newsletter", settled.Note);
        Assert.EndsWith("See you next month!", db.SentNewsletters.AsNoTracking().Single().Text);
        Assert.Equal("This proposal is already approved.", (await sp.GetRequiredService<Approvals>().ApproveAsync(p.Id, Yasmine)).Error);
        Assert.Equal(2, Sent(n8n, "newsletter.mail").Count);   // never twice
    }

    [Fact]   // criterion 3: Send on the page and Approve at the same moment (two requests): only one of them sends
    public async Task EditPage_AndApproveAtTheSameMoment_OneSends()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);
        var id = db.Proposals.Single().Id;
        using var pageRequest = sp.CreateScope();
        using var approveRequest = sp.CreateScope();
        await pageRequest.ServiceProvider.GetRequiredService<AppDbContext>().Proposals.FindAsync(id);   // the page read it: waiting

        Assert.Null((await approveRequest.ServiceProvider.GetRequiredService<Approvals>().ApproveAsync(id, Yasmine)).Error);   // it goes out
        var result = await pageRequest.ServiceProvider.GetRequiredService<Newsletter>()
            .SendAsync("Another subject", "Hi", "yasmine@loopcasts.example", DateTime.UtcNow, id);

        Assert.StartsWith("Someone decided this draft in Admin › Approvals just now: nothing was sent.", result.Error);
        Assert.Equal(2, Sent(n8n, "newsletter.mail").Count);
        Assert.Single(db.SentNewsletters.AsNoTracking());
    }

    [Fact]   // criterion 3: the page was opened, then the draft was approved (it went out): Send doesn't send it again
    public async Task EditPage_DraftApprovedMeanwhile_NothingSentAgain()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        await RunAsync(sp, Monday);
        var p = db.Proposals.Single();
        var page = Page(sp);
        await page.OnGetAsync(p.Id);

        Assert.Null((await sp.GetRequiredService<Approvals>().ApproveAsync(p.Id, Yasmine)).Error);   // e.g. an Admin, meanwhile
        page.Subject = "Another subject";
        Assert.IsType<PageResult>(await page.OnPostAsync());

        Assert.StartsWith("This draft was decided in Admin › Approvals in the meantime: nothing was sent.", page.Error);
        Assert.Equal(2, Sent(n8n, "newsletter.mail").Count);
        Assert.Single(db.SentNewsletters);
    }

    [Fact]   // criterion 4: a week after it went out: one report with the numbers and one suggestion; once per newsletter
    public async Task Report_AWeekLater_Once()
    {
        var (sp, db, n8n) = await SeedAsync(DateOnly.FromDateTime(Monday));
        db.SentNewsletters.AddRange(
            new SentNewsletter { Subject = "November news", Text = "Hi", SentAt = Monday.AddDays(-8), SentBy = "yasmine@loopcasts.example", Recipients = 40 },
            new SentNewsletter { Subject = "Too recent", Text = "Hi", SentAt = Monday.AddDays(-3), SentBy = "yasmine@loopcasts.example", Recipients = 40 });
        db.NewsletterSubscribers.AddRange(
            new NewsletterSubscriber { Email = "dan@example.com", Token = new string('d', 32), SubscribedAt = Monday.AddDays(-60), UnsubscribedAt = Monday.AddDays(-6) },
            new NewsletterSubscriber { Email = "eve@example.com", Token = new string('e', 32), SubscribedAt = Monday.AddDays(-60), UnsubscribedAt = Monday.AddDays(-30) });
        await db.SaveChangesAsync();

        await RunAsync(sp, Monday);
        await RunAsync(sp, Monday.AddDays(1));

        var report = Assert.Single(Sent(n8n, "agent.report"));
        Assert.Equal($"Newsletter results: November news ({Monday.AddDays(-8):dd/MM/yyyy})", (string)report["subject"]!);
        Assert.Equal("yasmine@loopcasts.example", (string)report["to"]!);
        var text = (string)report["text"]!;
        Assert.Contains("Sent to 40 subscriber(s)", text);
        Assert.Contains("1 unsubscribed in the week after.", text);   // dan; eve left before it
        Assert.Contains(MarketingAgent.Suggestion(40, 1), text);
        Assert.DoesNotContain("@example.com", text);
    }

    [Theory]   // criterion 4: one suggestion by rules, the first that fits
    [InlineData(100, 5, "5% or more")]
    [InlineData(5, 1, "5% or more")]
    [InlineData(5, 0, "Few subscribers")]
    [InlineData(50, 0, "Nobody unsubscribed")]
    [InlineData(100, 4, "names the course")]
    public void Suggestion_ByRules(int sent, int unsubscribed, string expected) =>
        Assert.Contains(expected, MarketingAgent.Suggestion(sent, unsubscribed));

    [Theory]   // criterion 6: the AI polish only sees and rewrites the opening; a number in it → the template's opening
    [InlineData("Hello friends, here is what we made for you this month.", "Hello friends, here is what we made")]
    [InlineData("Hello friends, 50% off everything!", MarketingAgent.Opening)]
    public async Task Polish_OnlyTheOpening_NeverANumber(string polished, string start)
    {
        var claude = new FakeApi(HttpStatusCode.OK, $$"""{"stop_reason":"end_turn","content":[{"type":"text","text":"{{polished}}"}]}""");
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday), claude);

        await RunAsync(sp, Monday);

        var request = Assert.Single(claude.Requests).Body!;
        Assert.DoesNotContain("n8n basics", request);
        Assert.DoesNotContain("€", request);
        var text = Newsletter.ParseDraft(db.Proposals.Single().Payload)!.Text;
        Assert.StartsWith(start, text);
        Assert.DoesNotContain("50%", text);
        Assert.Contains("- n8n basics (Beginner", text);
        Assert.Contains(Euro("monthly"), text);
    }

    [Fact]   // criterion 7: a dry run shows the draft it would propose and proposes nothing
    public async Task DryRun_ProposesNothing()
    {
        var (sp, db, _) = await SeedAsync(DateOnly.FromDateTime(Monday));

        var ctx = await RunAsync(sp, Monday.AddDays(-4), dryRun: true, trigger: $"{AgentRunner.DryRunTrigger}: yasmine@loopcasts.example");

        Assert.Empty(db.Proposals);
        Assert.Contains("Dry run, would propose newsletter.send 2026-12", ctx.LogText);
        Assert.Contains("Courses: n8n basics, AI agents. Try “Your first workflow”", ctx.LogText);
        Assert.Contains(MarketingAgent.Definition, AgentRunner.All);
        Assert.Equal(StaffService.Marketing, Approvals.Catalogue[MarketingAgent.SendAction].Department);
    }

    [Fact]   // criterion 5: the marketing MCP client drafts the same newsletter (once a month) and reads the numbers
    public async Task Mcp_ProposesTheSameDraft_AndReadsStats()
    {
        var now = DateTime.UtcNow;
        var (sp, db, _) = await SeedAsync(Schedule.Today(now));
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = McpScopes.Principal("marketing") } };
        Task<string> Propose() => McpTools.ProposeNewsletter(db, sp.GetRequiredService<Approvals>(), sp.GetRequiredService<N8nNotifier>(), http, "Two new courses");

        var first = await Propose();
        var second = await Propose();

        var p = db.Proposals.Single();
        Assert.Contains($"Proposal {p.Id}", first);
        Assert.StartsWith("Not proposed: The newsletter of", second);
        Assert.Equal((Schedule.Today(now).ToString("yyyy-MM"), "mcp: marketing"), (p.Target, p.ProposedBy));
        Assert.Equal("New at LoopCasts: n8n basics and 1 more", Newsletter.ParseDraft(p.Payload)!.Subject);
        Assert.Contains("propose_newsletter", McpScopes.Tools["marketing"]);

        Assert.Equal("No newsletter was sent yet.", await McpTools.NewsletterStats(db));
        db.SentNewsletters.Add(new SentNewsletter { Subject = "Hello", Text = "Hi", SentAt = now.AddDays(-1), SentBy = "yasmine@loopcasts.example", Recipients = 2 });
        await db.SaveChangesAsync();
        var stats = await McpTools.NewsletterStats(db);
        Assert.Contains("\"Hello\": sent to 2, 0 unsubscribed in the week after", stats);
        Assert.DoesNotContain("@", stats);
    }
}
