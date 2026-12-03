using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #87: subscribe in the footer (double opt-in), one-click unsubscribe, Yasmine sends a plain-text newsletter via n8n.
public class NewsletterTests
{
    private readonly FakeApi _n8n = new(HttpStatusCode.OK, "{}");
    private readonly ServiceProvider _sp;
    private static readonly DateTime Now = new(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
    private static readonly ClaimsPrincipal Yasmine = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "yasmine@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Marketing)], "test"));

    public NewsletterTests() => _sp = TestDb.Services(n8n: _n8n, config: new()
        { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x", ["App:BaseUrl"] = "https://loopcasts.test" });

    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private Newsletter Newsletter => _sp.GetRequiredService<Newsletter>();
    private List<JsonObject> Mails() => _n8n.Requests.Select(r => JsonNode.Parse(r.Body!)!.AsObject()).ToList();

    private async Task<NewsletterSubscriber> Add(string email, bool confirmed = true, bool unsubscribed = false)
    {
        var s = new NewsletterSubscriber { Email = email, Token = Guid.NewGuid().ToString("N"), SubscribedAt = Now.AddDays(-30),
            ConfirmedAt = confirmed ? Now.AddDays(-30) : null, UnsubscribedAt = unsubscribed ? Now.AddDays(-2) : null };
        Db.NewsletterSubscribers.Add(s);
        await Db.SaveChangesAsync();
        return s;
    }

    [Fact]   // criterion 1: a confirmation link by mail; only the click puts the address on the list
    public async Task Subscribe_MailsAConfirmLink_OnlyTheClickSubscribes()
    {
        Assert.True(await Newsletter.SubscribeAsync(" Ann@Example.com ", Now));

        var mail = Assert.Single(Mails());
        var s = Db.NewsletterSubscribers.AsNoTracking().Single();
        Assert.Equal(("newsletter.mail", "ann@example.com"), ((string)mail["event"]!, (string)mail["to"]!));
        Assert.Contains($"https://loopcasts.test/Newsletter/Confirm?token={s.Token}", (string)mail["text"]!);
        Assert.Equal(32, s.Token.Length);
        Assert.Empty(await Newsletter.RecipientsAsync());   // no click, no newsletter

        Assert.False(await Newsletter.ConfirmAsync("not-a-real-token-not-a-real-tok", Now));
        Assert.True(await Newsletter.ConfirmAsync(s.Token, Now.AddMinutes(5)));
        Assert.Equal("ann@example.com", Assert.Single(await Newsletter.RecipientsAsync()).Email);
    }

    [Fact]   // criteria 2, 7: one entry per address; at most one confirmation mail a day; on the list = no mail at all
    public async Task SubscribeAgain_OneEntry_OneMailADay()
    {
        await Newsletter.SubscribeAsync("ann@example.com", Now);
        Assert.False(await Newsletter.SubscribeAsync("ANN@example.com", Now.AddHours(3)));   // someone keeps trying
        Assert.Single(Mails());

        Assert.True(await Newsletter.SubscribeAsync("ann@example.com", Now.AddDays(1).AddMinutes(1)));   // the next day: again
        var s = Db.NewsletterSubscribers.AsNoTracking().Single();
        await Newsletter.ConfirmAsync(s.Token, Now.AddDays(2));
        Assert.False(await Newsletter.SubscribeAsync("ann@example.com", Now.AddDays(5)));   // already on the list: nothing
        Assert.Equal(2, Mails().Count);
        Assert.Single(Db.NewsletterSubscribers);
    }

    [Fact]   // criterion 2: the page answers the same for a new address and one that is on the list
    public async Task SubscribePage_SameAnswerForEveryAddress()
    {
        await Add("bob@example.com");
        async Task<(string?, string?)> Post(string email)
        {
            var http = new DefaultHttpContext();
            var page = new LoopCastsWeb.Pages.NewsletterModel(Newsletter)
            {
                Email = email, PageContext = new PageContext { HttpContext = http },
                TempData = new TempDataDictionary(http, new NoTempData()),
            };
            var result = await page.OnPostAsync();
            return ((result as RedirectToPageResult)?.PageName, page.Outcome);
        }

        Assert.Equal(await Post("new@example.com"), await Post("bob@example.com"));
        Assert.Equal((null, LoopCastsWeb.Pages.NewsletterModel.Sent), await Post("bob@example.com"));
    }

    [Fact]   // criteria 1, 3, 7: the mail's confirm link only shows a button (a scanner confirms nothing); unsubscribe = one click; POSTs rate-limited
    public async Task Pages_ConfirmNeedsTheButton_UnsubscribeIsOneClick_RateLimited()
    {
        var ann = await Add("ann@example.com", confirmed: false);
        LoopCastsWeb.Pages.NewsletterModel Page()
        {
            var http = new DefaultHttpContext();
            return new(Newsletter) { PageContext = new PageContext { HttpContext = http }, TempData = new TempDataDictionary(http, new NoTempData()) };
        }

        var opened = Page();
        opened.OnGetConfirm(ann.Token);   // a mail scanner opens the link
        Assert.Equal(ann.Token, opened.ConfirmToken);
        Assert.Empty(await Newsletter.RecipientsAsync());

        var clicked = Page();
        await clicked.OnPostConfirmAsync(ann.Token);
        Assert.Equal(LoopCastsWeb.Pages.NewsletterModel.Confirmed, clicked.Outcome);
        Assert.Single(await Newsletter.RecipientsAsync());

        var bad = Page();
        await bad.OnPostConfirmAsync("x");
        Assert.Equal(LoopCastsWeb.Pages.NewsletterModel.BadLink, bad.Outcome);

        var gone = Page();
        await gone.OnGetUnsubscribeAsync(ann.Token);
        Assert.Equal(LoopCastsWeb.Pages.NewsletterModel.Unsubscribed, gone.Outcome);
        Assert.Empty(await Newsletter.RecipientsAsync());

        var limit = typeof(LoopCastsWeb.Pages.NewsletterModel).GetCustomAttributes(typeof(Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute), false);
        Assert.Equal(Tickets.RateLimit, Assert.IsType<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>(Assert.Single(limit)).PolicyName);
    }

    [Fact]   // n8n down or slow: the key is saved first (a late mail's link works), and the visitor can try again at once
    public async Task Subscribe_N8nDown_KeySavedFirst_RetryAtOnce()
    {
        var n8n = new FakeApi(HttpStatusCode.InternalServerError, "{}");
        var sp = TestDb.Services(n8n: n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/x" });
        var newsletter = sp.GetRequiredService<Newsletter>();

        Assert.False(await newsletter.SubscribeAsync("ann@example.com", Now));
        Assert.False(await newsletter.SubscribeAsync("ann@example.com", Now.AddMinutes(1)));

        Assert.Equal(2, n8n.Requests.Count);   // the failed mail didn't count against the one-a-day limit
        var s = sp.GetRequiredService<AppDbContext>().NewsletterSubscribers.AsNoTracking().Single();
        Assert.Contains(s.Token, n8n.Requests[0].Body);   // the same key in every mail: whichever arrives, its link works
        Assert.True(await newsletter.ConfirmAsync(s.Token, Now.AddMinutes(2)));
    }

    [Fact]   // criterion 3: one click, no login, only the link's own address; an old confirm link can't undo it
    public async Task Unsubscribe_OneClick_OnlyThatAddress()
    {
        var ann = await Add("ann@example.com");
        await Add("bob@example.com");

        Assert.True(await Newsletter.UnsubscribeAsync(ann.Token, Now));
        Assert.True(await Newsletter.UnsubscribeAsync(ann.Token, Now.AddDays(1)));   // twice: still fine, the first date stays
        Assert.False(await Newsletter.UnsubscribeAsync("x", Now));
        Assert.False(await Newsletter.UnsubscribeAsync(null, Now));

        Assert.Equal(["bob@example.com"], (await Newsletter.RecipientsAsync()).Select(s => s.Email));
        Assert.Equal(Now, Db.NewsletterSubscribers.AsNoTracking().Single(s => s.Email == "ann@example.com").UnsubscribedAt);
        Assert.False(await Newsletter.ConfirmAsync(ann.Token, Now.AddDays(2)));

        Assert.True(await Newsletter.SubscribeAsync("ann@example.com", Now.AddDays(3)));   // changed her mind: opt in again
        Assert.DoesNotContain(await Newsletter.RecipientsAsync(), s => s.Email == "ann@example.com");
    }

    [Fact]   // criteria 3, 4, 5: only confirmed and not unsubscribed, never a disabled customer; own unsubscribe link; history
    public async Task Send_OnlyToConfirmed_EachWithItsOwnLink_KeptInTheHistory()
    {
        var ann = await Add("ann@example.com");
        await Add("carl@example.com", confirmed: false);
        await Add("dora@example.com", unsubscribed: true);
        await Add("eve@example.com");
        var eve = await _sp.GetRequiredService<MemberService>().EnsureMemberAsync("Eve@example.com");
        Db.UserClaims.Add(new IdentityUserClaim<string> { UserId = eve.Id, ClaimType = CustomerRemoval.DisabledClaim, ClaimValue = "" });
        await Db.SaveChangesAsync();

        var result = await Newsletter.SendAsync(" New: n8n error handling ", "Hi!\r\nA new course is live.", Yasmine, Now);

        Assert.Equal((null, "Sent to 1 subscriber."), (result.Error, result.Done));
        var mail = Assert.Single(Mails());
        Assert.Equal(("ann@example.com", "New: n8n error handling"), ((string)mail["to"]!, (string)mail["subject"]!));
        Assert.StartsWith("Hi!\nA new course is live.\n\n--\n", (string)mail["text"]!);
        Assert.EndsWith($"Unsubscribe with one click: https://loopcasts.test/Newsletter/Unsubscribe?token={ann.Token}", (string)mail["text"]!);

        var sent = Db.SentNewsletters.AsNoTracking().Single();
        Assert.Equal(("New: n8n error handling", "Hi!\nA new course is live.", "yasmine@loopcasts.example", 1, Now),
            (sent.Subject, sent.Text, sent.SentBy, sent.Recipients, sent.SentAt));
        Assert.Contains(Db.AuditEntries.AsNoTracking(), a => a.Action == "newsletter.send" && a.Result == "Sent to 1 subscriber.");
        Assert.Equal(new Newsletter.Counts(2, 1, 1), await Newsletter.CountsAsync());   // Eve counts, but gets nothing

        Assert.NotNull((await Newsletter.SendAsync("New: n8n error handling", "again", Yasmine, Now.AddMinutes(1))).Error);   // a double click
        Assert.NotNull((await Newsletter.SendAsync("", "text", Yasmine, Now)).Error);
        Assert.NotNull((await Newsletter.SendAsync("Subject", new string('x', Newsletter.TextMax + 1), Yasmine, Now)).Error);
        Assert.Single(Mails());
    }

    [Fact]   // criterion 4: n8n down = nothing sent, nothing in the history, and the page says so
    public async Task Send_N8nDown_NothingInTheHistory()
    {
        var sp = TestDb.Services(n8n: new FakeApi(HttpStatusCode.InternalServerError, "{}"), config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/x" });
        var db = sp.GetRequiredService<AppDbContext>();
        db.NewsletterSubscribers.Add(new() { Email = "ann@example.com", Token = new string('a', 32), SubscribedAt = Now, ConfirmedAt = Now });
        await db.SaveChangesAsync();

        var result = await sp.GetRequiredService<Newsletter>().SendAsync("Hello", "Text", Yasmine, Now);

        Assert.Equal("n8n isn't set up or didn't answer: nothing was sent.", result.Error);
        Assert.Empty(db.SentNewsletters);
    }

    [Fact]   // criteria 4, 6: Yasmine's page, the list keeps only the address and dates, Privacy says so, n8n mails it
    public void Rules_PageListPrivacyAndN8n()
    {
        var marketing = StaffService.Team.Single(t => t.Role == StaffService.Marketing);
        Assert.Equal([StaffService.Admin, StaffService.Marketing], StaffService.RolesFor("/Admin/Newsletter"));
        Assert.Contains(StaffService.Navigation, g => g.Group == "Marketing" && g.Links.Any(l => l.Page == "/Admin/Newsletter"));
        Assert.Equal("Yasmine El Amrani", marketing.Name);

        Assert.Equal(["Id", "Email", "Token", "SubscribedAt", "ConfirmedAt", "UnsubscribedAt"],
            typeof(NewsletterSubscriber).GetProperties().Select(p => p.Name));   // no name, no IP: add one = change this test

        var root = PublicApiTests.RepoRoot();
        Assert.Contains("newsletter", File.ReadAllText(Path.Combine(root, "Pages", "Privacy.cshtml")));
        Assert.Contains("asp-page=\"/Newsletter\"", File.ReadAllText(Path.Combine(root, "Pages", "Shared", "_Layout.cshtml")));
        var workflow = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "n8n", "workflows", "loopcasts-emails.json"))).RootElement;
        var route = workflow.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("name").GetString() == "Which event?");
        Assert.Contains("'newsletter.mail': 6", route.GetProperty("parameters").GetProperty("output").GetString());
        Assert.Equal("Newsletter e-mail", workflow.GetProperty("connections").GetProperty("Which event?").GetProperty("main")[6][0].GetProperty("node").GetString());
    }

    private class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
