using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages.Admin;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #165: the rules behind the UI pass: public course search + "what's inside", capped admin lists, no chat on admin pages.
public class UiPassTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();

    [Fact]   // criterion 5: search by title and a level filter, both GET parameters checked on the server
    public async Task Courses_SearchAndLevel_OnlyLiveCourses()
    {
        Db.Courses.AddRange(new Course { Title = "n8n basics", Level = CourseLevel.Beginner, Status = "live" },
            new Course { Title = "n8n error handling", Level = CourseLevel.Intermediate, Status = "live" },
            new Course { Title = "Webhooks from zero", Level = CourseLevel.Beginner, Status = "live" },
            new Course { Title = "n8n secret draft", Level = CourseLevel.Beginner, Status = "draft" });
        await Db.SaveChangesAsync();

        async Task<(List<string> Titles, int Live)> Load(string? q, string? level)
        {
            var page = new LoopCastsWeb.Pages.CoursesModel(Db, _sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>()) { Q = q, Level = level,
                PageContext = new PageContext { ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) } };
            await page.OnGetAsync();
            return (page.Courses.Select(c => c.Title).ToList(), page.Live);
        }
        Assert.Equal(["n8n basics", "n8n error handling"], (await Load("N8N", null)).Titles);
        Assert.Equal(["n8n basics"], (await Load("n8n", "beginner")).Titles);
        Assert.Equal(["n8n basics", "n8n error handling"], (await Load("n8n", "Expert")).Titles);   // unknown level = all
        Assert.Equal(3, (await Load("nothing like this", null)).Live);        // the header still counts every live course
    }

    [Fact]   // criterion 5: a course shows its live lessons before buying; a draft course is not public
    public async Task CoursePage_LiveCourseAndLiveLessonsOnly()
    {
        var live = new Course { Title = "n8n basics", Status = "live" };
        var draft = new Course { Title = "MCP basics", Status = "draft" };
        Db.Courses.AddRange(live, draft);
        await Db.SaveChangesAsync();
        Db.Videos.AddRange(new Video { CourseId = live.Id, Title = "Your first workflow", Position = 2, DurationSeconds = 300 },
            new Video { CourseId = live.Id, Title = "Welcome", Position = 1, DurationSeconds = 60 },
            new Video { CourseId = live.Id, Title = "Still being made", Position = 3, Status = VideoStatus.BeingGenerated });
        await Db.SaveChangesAsync();

        var page = new LoopCastsWeb.Pages.CourseModel(Db, _sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>());
        Assert.IsType<PageResult>(await page.OnGetAsync(live.Id));
        Assert.Equal(["Welcome", "Your first workflow"], page.Lessons.Select(v => v.Title));
        Assert.IsType<NotFoundResult>(await new LoopCastsWeb.Pages.CourseModel(Db, _sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>()).OnGetAsync(draft.Id));
    }

    [Fact]   // criterion 3: Invoices & accounts shows the first 50 of each list and says how many there are
    public async Task Invoices_FirstFiftyOfEachList_ActiveAccountsFirst()
    {
        var today = Dashboard.Today(DateTime.UtcNow);
        for (var i = 1; i <= 55; i++)
        {
            Db.Invoices.Add(new Invoice { OrderId = i, Number = $"2026-{i:0000}", IssuedOn = today, BillingName = "Ann Peeters",
                BillingCountry = "BE", AmountExclVat = 10m, Total = 10m });
            Db.Accounts.Add(new Account { Email = $"a{i}@example.com", StartsOn = today.AddYears(-2), EndsOn = today.AddDays(i - 50), IsActive = i > 50 });
        }
        await Db.SaveChangesAsync();

        var page = new InvoicesModel(Db);
        await page.OnGetAsync();
        Assert.Equal((50, 55), (page.Invoices.Count, page.InvoiceTotal));
        Assert.Equal("2026-0055", page.Invoices[0].Number);   // newest first
        Assert.Equal((50, 55), (page.Accounts.Count, page.AccountTotal));
        Assert.All(page.Accounts.Take(5), a => Assert.True(a.IsActive));   // the five active ones lead
    }

    [Fact]   // criterion 4: the chat's round button is for visitors; on admin pages it covered controls
    public async Task Chat_OnPublicPages_NotOnAdminPages()
    {
        using var app = new AppHost();
        app.Settings["Chat:Url"] = "https://n8n.test/webhook/chat";
        var client = app.Browser();
        await AppHost.LogInAsync(client, "marieke@example.com", await app.UserAsync("marieke@example.com", AdminSeeder.AdminRole));
        Assert.Contains("n8n.test/webhook/chat", await client.GetStringAsync("/Courses"));
        Assert.DoesNotContain("n8n.test/webhook/chat", await client.GetStringAsync("/Admin/People"));
    }
}
