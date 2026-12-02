using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace LoopCastsWeb.Services;

/// <summary>
/// Customer logins ("Members"). Replaces "insert a row in phpMyAdmin + MD5 password" (handbook ch. 3):
/// the login is created without a password and the customer chooses one via a password-setup link.
/// </summary>
public class MemberService
{
    public const string MemberRole = "Member";

    private readonly UserManager<IdentityUser> _users;
    private readonly RoleManager<IdentityRole> _roles;

    public MemberService(UserManager<IdentityUser> users, RoleManager<IdentityRole> roles)
    {
        _users = users;
        _roles = roles;
    }

    /// Finds or creates the login for this e-mail. Safe to call many times (returning customer, webhook retry).
    public async Task<IdentityUser> EnsureMemberAsync(string email) => (await EnsureMemberCreatedAsync(email)).User;

    /// Same, and tells whether the login was created just now (only then may someone else see a setup link).
    public async Task<(IdentityUser User, bool Created)> EnsureMemberCreatedAsync(string email)
    {
        if (!await _roles.RoleExistsAsync(MemberRole))
            await _roles.CreateAsync(new IdentityRole(MemberRole));

        var user = await _users.FindByEmailAsync(email);
        var created = user is null;
        if (user is null)
        {
            // EmailConfirmed: they paid with this address; the setup link proves it again once it is e-mailed (#5)
            user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
            var result = await _users.CreateAsync(user);   // no password on purpose
            if (!result.Succeeded)
                throw new InvalidOperationException("Could not create member: " +
                    string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        if (!await _users.IsInRoleAsync(user, MemberRole))
            await _users.AddToRoleAsync(user, MemberRole);
        return (user, created);
    }

    /// #88: the account's own name (display name), separate from the billing name typed on an order. Stored as a
    /// claim in Identity's AspNetUserClaims table, so no extra table. "name", NOT ClaimTypes.Name: that is the login e-mail.
    public const string NameClaim = "name";

    /// Same checks as the order form's name (required, trimmed, max 100). Returns the problem, or null when saved.
    public async Task<string?> SetNameAsync(IdentityUser user, string? name)
    {
        if (NameProblem(name) is { } problem) return problem;
        var result = await SetClaimAsync(_users, user, NameClaim, name!.Trim());
        return result.Succeeded ? null : "Your name could not be saved. Try again.";
    }

    public static string? NameProblem(string? name) => name?.Trim().Length switch
    {
        null or 0 => "Enter your name.",
        > 100 => "Keep your name under 100 characters.",
        _ => null,
    };

    /// One value per claim type on a login: add it, or replace the old one (also used for "last login", #90).
    public static async Task<IdentityResult> SetClaimAsync(UserManager<IdentityUser> users, IdentityUser user, string type, string value)
    {
        var old = (await users.GetClaimsAsync(user)).FirstOrDefault(c => c.Type == type);
        return old is null
            ? await users.AddClaimAsync(user, new Claim(type, value))
            : await users.ReplaceClaimAsync(user, old, new Claim(type, value));
    }

    /// A login without a name gets this one, once (PaymentService picks it). Later orders with another billing name
    /// (a colleague, "test") no longer rename the account.
    public async Task NameIfMissingAsync(IdentityUser user, string? name)
    {
        if ((await _users.GetClaimsAsync(user)).All(c => c.Type != NameClaim))
            await SetNameAsync(user, name);
    }

    /// Setup code only for a login without password (a customer who already chose one gets no reset link).
    public async Task<string?> SetupCodeIfNoPasswordAsync(IdentityUser user) =>
        await _users.HasPasswordAsync(user) ? null : await PasswordSetupCodeAsync(user);

    /// The "code" for /Identity/Account/ResetPassword (that page expects the token base64url-encoded).
    public async Task<string> PasswordSetupCodeAsync(IdentityUser user)
    {
        var token = await _users.GeneratePasswordResetTokenAsync(user);
        return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
    }
}
