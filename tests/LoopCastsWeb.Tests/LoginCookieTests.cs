using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace LoopCastsWeb.Tests;

/// #66: a login ends after 1 hour without activity, and activity renews it.
public class LoginCookieTests
{
    [Fact]
    public void Apply_SetsOneHourSlidingLogin()
    {
        var options = new CookieAuthenticationOptions();   // .NET default: 14 days

        LoginCookie.Apply(options);

        Assert.Equal(TimeSpan.FromHours(1), options.ExpireTimeSpan);
        Assert.True(options.SlidingExpiration);
    }
}
