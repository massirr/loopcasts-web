using LoopCastsWeb.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace LoopCastsWeb.Services;

/// <summary>
/// #101: wrong passwords count. Identity's lockout (5 wrong passwords in a row → locked for 5 minutes; the Lockout page
/// says so) was only on for two-factor codes, now for passwords too. The moment a login locks goes to the audit log
/// (the login id only, never the e-mail or a password), so the Security agent sees password guessing.
/// Like a WPF base class with one overridden method: everything else is Identity's own sign-in.
/// </summary>
public class LoopCastsSignInManager(UserManager<IdentityUser> users, IHttpContextAccessor context,
    IUserClaimsPrincipalFactory<IdentityUser> claims, IOptions<IdentityOptions> options, ILogger<SignInManager<IdentityUser>> logger,
    IAuthenticationSchemeProvider schemes, IUserConfirmation<IdentityUser> confirmation, AppDbContext db)
    : SignInManager<IdentityUser>(users, context, claims, options, logger, schemes, confirmation)
{
    public const string LockoutAction = "login.lockout";

    public override async Task<SignInResult> PasswordSignInAsync(IdentityUser user, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var lockedBefore = await UserManager.IsLockedOutAsync(user);   // an offboarded login is locked for good: no entry
        var result = await base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure: true);
        if (result.IsLockedOut && !lockedBefore)
        {
            try { await Audit.WriteAsync(db, "system", LockoutAction, user.Id, "Too many wrong passwords: locked for a few minutes."); }
            catch (Exception ex) { Logger.LogWarning(ex, "Could not audit a login lockout"); }   // never a 500 on the login page
        }
        return result;
    }
}
