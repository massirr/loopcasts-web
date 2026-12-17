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
}
