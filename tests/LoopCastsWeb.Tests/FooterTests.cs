using LoopCastsWeb.Services;

namespace LoopCastsWeb.Tests;

/// #217: the footer helps a customer onward (courses by level, help, newsletter); admin pages keep only the quiet bar.
public class FooterTests : IDisposable
{
    private readonly AppHost _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task CustomerPage_HasLinksByLevel_Help_AndTheNewsletter()
    {
        var html = await _app.Browser().GetStringAsync("/Pricing");
        var footer = html[html.IndexOf("<footer", StringComparison.Ordinal)..];

        foreach (var link in new[] { "href=\"/Courses\"", "href=\"/Courses?level=Beginner\"", "href=\"/Courses?level=Intermediate\"",
                     "href=\"/Courses?level=Advanced\"", "href=\"/Pricing\"", "href=\"/Contact\"", "href=\"/My\"", "href=\"/Privacy\"" })
            Assert.Contains(link, footer);
        Assert.Contains("action=\"/Newsletter\"", footer);
        Assert.Contains("Learn automation. Stop doing boring work.", footer);
        Assert.Contains("footer-edge", footer);
        Assert.Contains($"&copy; {DateTime.UtcNow.Year} LoopCasts BV, Ghent", footer);
    }

    [Fact]
    public async Task AdminPage_KeepsOnlyTheBar()
    {
        var client = _app.Browser();
        await AppHost.LogInAsync(client, "boss@example.com", await _app.UserAsync("boss@example.com", StaffService.Admin));
        var html = await client.GetStringAsync("/Admin/Office");
        var footer = html[html.IndexOf("<footer class=\"footer\"", StringComparison.Ordinal)..];

        Assert.DoesNotContain("footer-main", footer);
        Assert.DoesNotContain("action=\"/Newsletter\"", footer);
        Assert.Contains("href=\"/Privacy\"", footer);
        Assert.Contains("Questions?", footer);
    }

    [Fact]   // the bar carries the company details once they are configured (EU e-commerce rules)
    public async Task Bar_ShowsAddressAndVat_WhenConfigured()
    {
        _app.Settings["Seller:Address"] = "Veldstraat 1, 9000 Gent";
        _app.Settings["Seller:VatNumber"] = "BE0123456789";
        var html = await _app.Browser().GetStringAsync("/Identity/Account/Login");
        var footer = html[html.IndexOf("<footer class=\"footer\"", StringComparison.Ordinal)..];

        Assert.Contains("Veldstraat 1, 9000 Gent", footer);
        Assert.Contains("VAT BE0123456789", footer);
        Assert.DoesNotContain("footer-main", footer);   // login: only the bar
    }
}

/// #218: which pages get the full footer and which only the bar.
public class FooterKindTests
{
    [Theory]
    [InlineData("/Index", null, false)]
    [InlineData("/Courses", null, false)]
    [InlineData("/Course", null, false)]
    [InlineData("/Pricing", null, false)]
    [InlineData("/Status", null, false)]     // a 404 helps onward
    [InlineData("/OrderThanks", null, false)]
    [InlineData("/Order", null, true)]       // checkout: no exits
    [InlineData("/Pay", null, true)]
    [InlineData("/Lesson", null, true)]      // watching: no noise
    [InlineData("/Invoice", null, true)]
    [InlineData("/Admin/Office", null, true)]
    [InlineData("/Account/Login", "Identity", true)]
    [InlineData("/Account/Manage/Index", "Identity", true)]
    public void IsCompact(string page, string? area, bool compact) => Assert.Equal(compact, LoopCastsWeb.Pages.Footer.IsCompact(page, area));
}
