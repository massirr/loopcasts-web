using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #94: remove a customer in one action (Admin › Customers, or an approved proposal "customer.disable").
///   Disable  = login blocked (lockout without end + new security stamp: open sessions end within a minute) and every
///              account of theirs off, so access and renewal reminders stop. Seats they bought for teammates stay
///              (decision in #94): the teammates keep what was paid, staff see the flag.
///   Enable   = undoes exactly that: only the accounts Disable switched off come back (a seat the buyer removed doesn't).
///   Erase    = GDPR request: login deleted, personal data on their orders and accounts anonymised, Stripe customer
///              deleted. Invoices stay unchanged (Belgian law: 7 years). Cannot be undone; never an agent action.
/// The audit log names the login id (like an approved proposal's target), never the e-mail: the log is append-only, and
/// an erased e-mail must not stay in it.
/// Staff logins are managed in Admin › People (#90), never here.
/// </summary>
public class CustomerRemoval
{
    /// On a disabled login: the account ids Disable switched off ("12,15"), so Enable switches back only those.
    /// A claim in Identity's own table (like the account name, #88): no extra column.
    public const string DisabledClaim = "customer_disabled";
    public const int MaxSearch = 50;

    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;
    private readonly N8nNotifier _n8n;
    private readonly StripeService _stripe;

    public CustomerRemoval(AppDbContext db, UserManager<IdentityUser> users, N8nNotifier n8n, StripeService stripe) =>
        (_db, _users, _n8n, _stripe) = (db, users, n8n, stripe);

    public record Row(string Id, string Email, string Name, bool Disabled);
    /// Teammates = seats on team orders this customer bought, held by other people (they keep access when the buyer is disabled).
    public record Customer(IdentityUser User, string Name, bool Disabled, List<Order> Orders, List<Account> Accounts, List<Account> Teammates);
    public record Result(string? Error, string? Done = null);

    /// Customer logins (role Member, not staff), by part of the e-mail, their account name or a name on their orders.
    /// Name shown like CustomerData.StoredNameAsync: their own account name (#88), else the newest order's name.
    /// ponytail: loads every member login (~2000 locally) and filters in C#; a database search when there are many more.
    public async Task<(List<Row> Rows, int Total)> SearchAsync(string? q)
    {
        var staff = await StaffIdsAsync();
        var members = (await _users.GetUsersInRoleAsync(MemberService.MemberRole)).Where(u => !staff.Contains(u.Id)).ToList();
        var orders = (await _db.Orders.AsNoTracking().OrderBy(o => o.Id).Select(o => new { o.Email, o.Name, o.Company }).ToListAsync())
            .GroupBy(o => o.Email.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => (Name: g.Last().Name, All: string.Join(" ", g.Select(o => $"{o.Name} {o.Company}"))));
        var claims = await _db.UserClaims.AsNoTracking().Where(c => c.ClaimType == DisabledClaim || c.ClaimType == MemberService.NameClaim)
            .Select(c => new { c.UserId, c.ClaimType, c.ClaimValue }).ToListAsync();
        var disabled = claims.Where(c => c.ClaimType == DisabledClaim).Select(c => c.UserId).ToHashSet();
        var own = claims.Where(c => c.ClaimType == MemberService.NameClaim && !string.IsNullOrWhiteSpace(c.ClaimValue))
            .DistinctBy(c => c.UserId).ToDictionary(c => c.UserId, c => c.ClaimValue!.Trim());

        var rows = members
            .Select(u => (User: u, Name: own.GetValueOrDefault(u.Id), Order: orders.GetValueOrDefault(u.Email!.ToLowerInvariant())))
            .Where(x => q is null || $"{x.User.Email} {x.Name} {x.Order.All}".Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(x => new Row(x.User.Id, x.User.Email!, x.Name ?? x.Order.Name ?? "", disabled.Contains(x.User.Id)))
            .OrderBy(r => r.Email).ToList();
        return (rows.Take(MaxSearch).ToList(), rows.Count);
    }

    /// One customer with everything that belongs to them, or null (unknown, or a staff login).
    public async Task<Customer?> FindAsync(string? userId)
    {
        var user = string.IsNullOrEmpty(userId) ? null : await _users.FindByIdAsync(userId);
        if (user?.Email is null || await IsStaffAsync(_db, user.Id)) return null;
        var e = user.Email.ToLower();
        var orders = await _db.Orders.Where(o => o.Email.ToLower() == e).OrderByDescending(o => o.Id).ToListAsync();
        var orderIds = orders.Where(o => o.IsPaid).Select(o => (int?)o.Id).ToList();
        var accounts = await _db.Accounts.Where(a => a.Email.ToLower() == e).OrderByDescending(a => a.StartsOn).ToListAsync();
        var teammates = await _db.Accounts.Where(a => orderIds.Contains(a.OrderId) && a.Email.ToLower() != e).ToListAsync();
        return new(user, await CustomerData.NameAsync(_db, user.Email), await IsDisabledAsync(_db, user.Id),
            orders, accounts, teammates);
    }

    public async Task<Result> DisableAsync(string userId, ClaimsPrincipal actor)
    {
        if (await FindAsync(userId) is not { } c) return new("This customer no longer exists.");
        if (c.Disabled) return new("This customer is already disabled.");
        var done = await ApplyDisableAsync(_db, c.User);
        Audit.Add(_db, Audit.Who(actor), "customer.disable", userId, done);
        await _db.SaveChangesAsync();
        await _n8n.CustomerDisabledAsync(c.User.Email!, c.Name);   // after the save: the mail only informs (ADR 0001)
        return new(null, done);
    }

    public async Task<Result> EnableAsync(string userId, ClaimsPrincipal actor)
    {
        if (await FindAsync(userId) is not { } c) return new("This customer no longer exists.");
        var claim = await _db.UserClaims.FirstOrDefaultAsync(x => x.UserId == userId && x.ClaimType == DisabledClaim);
        if (claim is null) return new("This customer is not disabled.");

        var ids = (claim.ClaimValue ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);   // the app's business date (UTC), like AccountExpiry
        var back = await _db.Accounts.Where(a => ids.Contains(a.Id) && (a.EndsOn == null || a.EndsOn >= today)).ToListAsync();
        foreach (var a in back) a.IsActive = true;
        c.User.LockoutEnd = null;
        c.User.AccessFailedCount = 0;
        _db.UserClaims.Remove(claim);
        var done = $"Enabled again: login works, {Accounts(back.Count)} on again.";
        Audit.Add(_db, Audit.Who(actor), "customer.enable", userId, done);
        await _db.SaveChangesAsync();
        return new(null, done);
    }

    /// GDPR erase. confirmEmail = the e-mail typed by the staff member: proof they mean this customer.
    public async Task<Result> EraseAsync(string userId, string? confirmEmail, ClaimsPrincipal actor)
    {
        if (await FindAsync(userId) is not { } c) return new("This customer no longer exists.");
        var email = c.User.Email!;
        if (!string.Equals(confirmEmail?.Trim(), email, StringComparison.OrdinalIgnoreCase))
            return new("Type the customer's e-mail address exactly to confirm. Nothing was erased.");

        // Stripe's e-mail filter is case-sensitive: try every spelling this customer used
        int? stripe = 0;   // int? + null = null: one failed call → "check the Stripe dashboard"
        foreach (var spelling in c.Orders.Select(o => o.Email).Append(email).Distinct())
            stripe += await _stripe.DeleteCustomersAsync(spelling);
        foreach (var o in c.Orders)
        {
            (o.Name, o.Email, o.Company, o.VatNumber, o.Address, o.VatCheckName) =
                ("Erased customer", Erased("order", o.Id), o.IsCompany ? "Erased" : null, null, null, null);
        }
        foreach (var a in c.Accounts) (a.Email, a.IsActive) = (Erased("account", a.Id), false);
        // a proposal's reason and reject note are free text ("Ann Peeters asked to cancel"): they go too
        foreach (var p in await _db.Proposals.Where(p => p.Target == userId).ToListAsync())
            (p.Reason, p.Note) = ("(erased)", p.Status == ProposalStatus.Rejected ? "(erased)" : p.Note);
        var tickets = await Tickets.RemoveForAsync(_db, email);   // #96: their questions and our replies
        await Cases.ClearAsync(_db, [], c.Orders.Select(o => o.Id));   // #159: a Finance case about their order
        await Newsletter.RemoveForAsync(_db, email);               // #87: off the newsletter list
        _db.Users.Remove(c.User);   // its claims and roles go with it (Identity's cascade)
        var done = $"Erased: login deleted, {c.Orders.Count} order(s) and {Accounts(c.Accounts.Count)} anonymised, " +
            $"{tickets} ticket(s) deleted, invoices kept. " +
            (stripe is { } n ? $"Stripe: {n} customer record(s) deleted." : "Stripe: nothing deleted (off or failed): check the Stripe dashboard.");
        Audit.Add(_db, Audit.Who(actor), "customer.erase", userId, done);
        await _db.SaveChangesAsync();
        await _n8n.CustomerErasedAsync(email, c.Name);   // the last mail to this address; the site keeps nothing of it
        return new(null, done);
    }

    /// The Disable changes on tracked entities, NOT saved: the admin button saves them with its audit entry, an approved
    /// proposal saves them with the proposal's new status (one save, so it runs at most once, #91).
    public static async Task<string> ApplyDisableAsync(AppDbContext db, IdentityUser user)
    {
        var e = user.Email!.ToLower();
        var accounts = await db.Accounts.Where(a => a.Email.ToLower() == e && a.IsActive).ToListAsync();
        foreach (var a in accounts) a.IsActive = false;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        user.SecurityStamp = Guid.NewGuid().ToString();   // the 1-minute stamp check (Program.cs) ends open sessions
        db.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = user.Id, ClaimType = DisabledClaim, ClaimValue = string.Join(",", accounts.Select(a => a.Id)),
        });
        return $"Disabled: login blocked, {Accounts(accounts.Count)} off.";
    }

    public static Task<bool> IsDisabledAsync(AppDbContext db, string userId) =>
        db.UserClaims.AnyAsync(c => c.UserId == userId && c.ClaimType == DisabledClaim);

    public static async Task<bool> IsStaffAsync(AppDbContext db, string userId) =>
        await db.UserRoles.Where(ur => ur.UserId == userId)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
            .AnyAsync(name => StaffService.Roles.Contains(name!));

    private async Task<HashSet<string>> StaffIdsAsync()
    {
        var ids = new HashSet<string>();
        foreach (var role in StaffService.Roles) ids.UnionWith((await _users.GetUsersInRoleAsync(role)).Select(u => u.Id));
        return ids;
    }

    // .invalid is a reserved domain: this address can never receive mail or be registered again
    private const string ErasedDomain = "@erased.invalid";
    private static string Erased(string what, int id) => $"erased-{what}-{id}{ErasedDomain}";
    public static bool IsErased(string email) => email.EndsWith(ErasedDomain, StringComparison.OrdinalIgnoreCase);

    private static string Accounts(int n) => n == 1 ? "1 account" : $"{n} accounts";
}
