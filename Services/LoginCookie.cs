using Microsoft.AspNetCore.Authentication.Cookies;

namespace LoopCastsWeb.Services;

/// #66: how long a login lasts. Without this .NET keeps you logged in for 14 days.
/// Sliding: activity renews the hour, so only *doing nothing* logs you out. .NET renews only after half the
/// window, so the real idle logout lands between 30 and 60 minutes (never later than 1 hour).
/// "Keep me logged in" gets the same limit (Koze, 29/11): it only survives a browser restart within that hour.
public static class LoginCookie
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromHours(1);

    public static void Apply(CookieAuthenticationOptions options)
    {
        options.ExpireTimeSpan = IdleLimit;
        options.SlidingExpiration = true;
        options.Events.OnSignedIn = StaffService.RecordLoginAsync;   // #90: "last login" on Admin › People
    }
}
