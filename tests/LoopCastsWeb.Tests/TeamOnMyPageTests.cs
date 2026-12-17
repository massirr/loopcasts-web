using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #213: the team admin finds the seats right under the plans on /My (not below every lesson), with a link on the
/// team plan's card; a colleague on a seat sees neither. On the real app: it's about what the page shows, and where.
public class TeamOnMyPageTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static async Task<(AppHost App, int OrderId, string BossPassword, string ColleaguePassword)> TeamAsync()
    {
        var app = new AppHost();
        var boss = await app.UserAsync("boss@example.com", null);
        var colleague = await app.UserAsync("colleague@example.com", null);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var course = new Course { Title = "Zz team course", Status = "live" };
        db.Courses.Add(course);
        var order = new Order { Name = "Boss", Email = "boss@example.com", Country = "BE", PlanCode = "team", Price = 599m,
            IsCompany = true, Company = "Example BV", IsPaid = true, PaidAt = DateTime.UtcNow, AccessKey = "k" };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.Videos.Add(new Video { CourseId = course.Id, Title = "Intro", Position = 1, DurationSeconds = 60 });
        foreach (var email in new[] { "boss@example.com", "colleague@example.com" })
            db.Accounts.Add(new Account { OrderId = order.Id, Email = email, StartsOn = Today, EndsOn = Today.AddYears(1), IsActive = true });
        await db.SaveChangesAsync();
        return (app, order.Id, boss, colleague);
    }

    [Fact]   // criteria 1 + 2: team right after the plans (before the lessons); the plan card links to it with the seat count
    public async Task Buyer_TeamUnderPlans_WithManageLink()
    {
        var (app, orderId, password, _) = await TeamAsync();
        using var _ = app;
        var boss = app.Browser();
        await AppHost.LogInAsync(boss, "boss@example.com", password);

        var html = await boss.GetStringAsync("/My");

        var plans = html.IndexOf("id=\"subs-title\"", StringComparison.Ordinal);
        var team = html.IndexOf($"id=\"team-{orderId}\"", StringComparison.Ordinal);
        var lessons = html.IndexOf("id=\"lessons-title\"", StringComparison.Ordinal);
        Assert.True(plans >= 0 && team > plans && lessons > team, $"plans {plans}, team {team}, lessons {lessons}");
        Assert.Contains($"href=\"#team-{orderId}\">Manage your team</a>", html);
        Assert.Contains("2 of 5 seats used", html);
    }

    [Fact]   // criterion 3: a colleague on a seat doesn't manage the team
    public async Task Colleague_NoTeamSection_NoManageLink()
    {
        var (app, orderId, _, password) = await TeamAsync();
        using var _ = app;
        var colleague = app.Browser();
        await AppHost.LogInAsync(colleague, "colleague@example.com", password);

        var html = await colleague.GetStringAsync("/My");

        Assert.Contains("id=\"subs-title\"", html);      // they do see their plan
        Assert.DoesNotContain($"team-{orderId}", html);
        Assert.DoesNotContain("Manage your team", html);
    }
}
