using System.Net;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #167: the staff sign-up page answered 200 to anyone (Identity UI's [AllowAnonymous] beat the AdminOnly convention).
/// These go through the real app, so they fail if the page ever opens up again, whatever the cause.
public class RegisterPageTests : IClassFixture<AppHost>
{
    private readonly AppHost _app;
    public RegisterPageTests(AppHost app) => _app = app;

    [Fact]
    public async Task LoggedOut_GetAndPost_GoToTheLogin()
    {
        var client = _app.Browser();
        var get = await client.GetAsync("/Identity/Account/Register");
        var post = await client.PostAsync("/Identity/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = "intruder@example.com", ["Input.Password"] = "Intruder-1!", ["Input.ConfirmPassword"] = "Intruder-1!",
        }));

        foreach (var answer in new[] { get, post })
        {
            Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
            Assert.StartsWith("/Identity/Account/Login", answer.Headers.Location!.PathAndQuery);
        }
    }

    [Theory]
    [InlineData(MemberService.MemberRole)]
    [InlineData("Support")]
    [InlineData(null)]
    public async Task NonAdmin_IsRefused(string? role)
    {
        var email = $"{role ?? "norole"}-{Guid.NewGuid():N}@loopcasts.test";
        var client = _app.Browser();
        await AppHost.LogInAsync(client, email, await _app.UserAsync(email, role));

        var get = await client.GetAsync("/Identity/Account/Register");

        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.StartsWith("/Identity/Account/AccessDenied", get.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Admin_IsSentToPeopleInvite()
    {
        var email = $"admin-{Guid.NewGuid():N}@loopcasts.test";
        var client = _app.Browser();
        await AppHost.LogInAsync(client, email, await _app.UserAsync(email, AdminSeeder.AdminRole));

        var get = await client.GetAsync("/Identity/Account/Register");

        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.Equal("/Admin/People", get.Headers.Location!.OriginalString);
    }
}

/// #167: the start-up count of logins the open page could have made (no role, not locked).
public class RolelessLoginsTests
{
    [Fact]
    public async Task CountsUnlockedLoginsWithoutAnyRole()
    {
        using var sp = TestDb.Services();
        var db = sp.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        await roles.CreateAsync(new IdentityRole(MemberService.MemberRole));
        var now = DateTimeOffset.UtcNow;
        async Task<IdentityUser> Add(string email)
        {
            var u = new IdentityUser { UserName = email, Email = email };
            await users.CreateAsync(u);
            return u;
        }
        await Add("signed-up@example.com");                                       // counts
        await users.AddToRoleAsync(await Add("member@example.com"), MemberService.MemberRole);
        var leaver = await Add("leaver@loopcasts.test");                            // offboarded: locked, no role
        leaver.LockoutEnd = now.AddYears(100);
        await users.UpdateAsync(leaver);
        var expired = await Add("lock-over@example.com");                           // lock ran out: counts again
        expired.LockoutEnd = now.AddMinutes(-1);
        await users.UpdateAsync(expired);

        Assert.Equal(2, await StaffService.UnlockedWithoutRoleAsync(db, now));
    }
}
