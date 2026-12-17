using System.Net;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #212: an empty error status on a page shows a LoopCasts page (status kept); JSON endpoints and pages with their own
/// error body are left alone. On the real app, because the status-code middleware lives in Program.cs.
public class NotFoundPageTests
{
    [Theory]   // criterion 1: an unknown page and a course id that doesn't exist both get the not-found page, still 404
    [InlineData("/this-page-does-not-exist")]
    [InlineData("/Courses/999999")]
    public async Task UnknownPage_Or_Course_FriendlyNotFound(string path)
    {
        using var app = new AppHost();

        var response = await app.Browser().GetAsync(path);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("We can't find that page", html);
        Assert.Contains("href=\"/Courses\"", html);
        Assert.Contains("href=\"/\"", html);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\" />", html);   // review: never indexed as a page
    }

    [Theory]   // review: a missing file (asset or a bot probing for /wp-login.php) stays a bare 404: no full page on F1
    [InlineData("/css/missing.css")]
    [InlineData("/wp-login.php")]
    public async Task MissingFile_BareNotFound(string path)
    {
        using var app = new AppHost();

        var response = await app.Browser().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("We can't find that page", await response.Content.ReadAsStringAsync());
    }

    [Fact]   // criterion 2: another empty status (400 from a missing antiforgery token) keeps its code and gets a page
    public async Task OtherEmptyStatus_KeepsCode_GetsPage()
    {
        using var app = new AppHost();

        var response = await app.Browser().PostAsync("/Contact", new FormUrlEncodedContent([]));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("That didn't work", html);
        Assert.Contains("Error <span class=\"num\">400</span>", html);
    }

    [Theory]   // criterion 3: JSON clients get no HTML page added to their 404/401
    [InlineData("/api/public/nope")]
    [InlineData("/api/automation/nope")]
    [InlineData("/webhooks/nope")]
    [InlineData("/mcp")]
    public async Task JsonEndpoints_NoHtmlAdded(string path)
    {
        using var app = new AppHost();

        var response = await app.Browser().GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        Assert.True((int)response.StatusCode >= 400, $"{path}: {(int)response.StatusCode}");
        Assert.DoesNotContain("<html", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]   // criterion 4: the lesson page writes its own 403 "no access" body: unchanged
    public async Task OwnErrorBody_Unchanged()
    {
        using var app = new AppHost();
        var password = await app.UserAsync("eve@example.com", null);
        int id;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var course = new Course { Title = "Zz locked course", Status = "live" };
            db.Courses.Add(course);
            await db.SaveChangesAsync();
            id = course.Id;
        }
        var eve = app.Browser();
        await AppHost.LogInAsync(eve, "eve@example.com", password);

        var response = await eve.GetAsync($"/Lesson/{id}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Zz locked course", html);
        Assert.DoesNotContain("That didn't work", html);
    }

    [Fact]   // opened directly, the page still answers with a real error status (never "200 not found")
    public async Task OpenedDirectly_RealStatus()
    {
        using var app = new AppHost();

        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser().GetAsync("/Status/404")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Browser().GetAsync("/Status/200")).StatusCode);
    }
}
