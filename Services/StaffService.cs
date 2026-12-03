using System.Security.Claims;
using LoopCastsWeb.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace LoopCastsWeb.Services;

/// <summary>
/// #90: staff logins with department roles, managed by an Admin in Admin › People.
/// Which admin page a department may open lives HERE, in one map: Program.cs applies it to every page in /Admin
/// (server-side); the admin nav, the header and the invoice/lesson pages only read it.
/// A page that is not in the map is Admin-only, so a new admin page is never open to every department by accident.
/// </summary>
public class StaffService
{
    public const string Admin = AdminSeeder.AdminRole, Finance = "Finance", Support = "Support", Content = "Content",
        Marketing = "Marketing", IT = "IT";
    public static readonly string[] Roles = [Admin, Finance, Support, Content, Marketing, IT];

    /// Admin page → the departments that may open it, besides Admin (handbook: Lotte orders + accounts,
    /// Marieke invoicing, Pieter the catalogue). Not listed (Import, People, …) = Admin only.
    public static readonly Dictionary<string, string[]> PageDepartments = new()
    {
        ["/Admin/Index"] = [Finance, Support, Content, Marketing, IT],    // #92: the dashboard; tiles follow the pages below
        ["/Admin/Orders"] = [Support, Finance],
        ["/Admin/Customers"] = [Support],   // #94: Lotte (support) disables / erases customers; Admin too
        ["/Admin/Customer"] = [Support],
        ["/Admin/Finance"] = [Finance],    // #97: Marieke's Stripe check and income over time
        ["/Admin/Tickets"] = [Support],    // #96: Lotte answers questions; Admin too
        ["/Admin/Ticket"] = [Support],
        ["/Admin/Invoices"] = [Finance, Support],
        ["/Admin/Courses"] = [Content],
        ["/Admin/Newsletter"] = [Marketing],   // #87: Yasmine sends the newsletter; Admin too
        ["/Admin/Course"] = [Content],
        ["/Admin/Approvals"] = [Finance, Support, Content, Marketing, IT],   // #91: each sees its own department's
        ["/Admin/Audit"] = [IT],                                             // #91: Tom (security) + Admin
        ["/Admin/Agents"] = [Finance, Support, Content, Marketing, IT],   // #104: all see the agents; who may act: AgentRunner.MayManage
        ["/Admin/Office"] = [Finance, Support, Content, Marketing, IT],   // #105: the whole office for everyone; links follow this map
    };

    public static string[] RolesFor(string page) => [Admin, .. PageDepartments.GetValueOrDefault(page, [])];
    public static bool MayOpen(ClaimsPrincipal user, string page) => RolesFor(page).Any(user.IsInRole);
    public static bool IsStaff(ClaimsPrincipal user) => Roles.Any(user.IsInRole);

    /// Where the header's "Admin" link goes: the dashboard (#92) for every staff member, null for a customer.
    public static string? Home(ClaimsPrincipal user) => MayOpen(user, "/Admin/Index") ? "/Admin/Index" : null;

    /// #92: the admin side nav, grouped by department. Each person sees only the links they may open (MayOpen) and
    /// only the groups that keep a link. A new admin page = one line here + its departments in PageDepartments.
    public record NavLink(string Page, string Text);
    public static readonly (string Group, NavLink[] Links)[] Navigation =
    [
        ("Overview", [new("/Admin/Index", "Dashboard"), new("/Admin/Approvals", "Approvals"), new("/Admin/Agents", "Agents"), new("/Admin/Office", "Office")]),
        ("Finance", [new("/Admin/Finance", "Income and Stripe"), new("/Admin/Invoices", "Invoices & accounts")]),
        ("Customers and support", [new("/Admin/Tickets", "Tickets"), new("/Admin/Orders", "Orders"), new("/Admin/Customers", "Customers"), new("/Admin/Import", "Import old data")]),
        ("Content", [new("/Admin/Courses", "Courses")]),
        ("Marketing", [new("/Admin/Newsletter", "Newsletter")]),
        ("People and security", [new("/Admin/People", "People"), new("/Admin/Audit", "Audit log")]),
    ];

    public static List<(string Group, NavLink[] Links)> NavigationFor(ClaimsPrincipal user) =>
        Navigation.Select(g => (g.Group, g.Links.Where(l => MayOpen(user, l.Page)).ToArray()))
            .Where(g => g.Item2.Length > 0).ToList();

    /// The handbook team, seeded once (AdminSeeder). Fictional e-mails on the reserved .example domain.
    public static readonly (string Name, string Email, string Role)[] Team =
    [
        ("Marieke De Smet", "marieke@loopcasts.example", Admin),
        ("Lotte Janssens", "lotte@loopcasts.example", Support),
        ("Pieter Claes", "pieter@loopcasts.example", Content),
        ("Yasmine El Amrani", "yasmine@loopcasts.example", Marketing),
        ("Tom Verhaeghe", "tom@loopcasts.example", IT),
    ];

    public const string LastLoginClaim = "last_login";

    private readonly UserManager<IdentityUser> _users;
    private readonly MemberService _members;
    private readonly AppDbContext _db;

    public StaffService(UserManager<IdentityUser> users, MemberService members, AppDbContext db)
    {
        _users = users;
        _members = members;
        _db = db;
    }

    public record Person(IdentityUser User, string Name, List<string> Roles, DateTime? LastLogin, bool AccessOff, bool HasPassword);
    public record Result(string? Error, string? SetupCode = null);

    /// Everyone with a staff role, Admins first. ponytail: a few queries per person; fine for a team of ~10.
    public async Task<List<Person>> ListAsync()
    {
        var users = new Dictionary<string, IdentityUser>();
        foreach (var role in Roles)
            foreach (var u in await _users.GetUsersInRoleAsync(role)) users.TryAdd(u.Id, u);

        var people = new List<Person>();
        foreach (var u in users.Values)
        {
            var roles = (await _users.GetRolesAsync(u)).Where(Roles.Contains).OrderBy(r => Array.IndexOf(Roles, r)).ToList();
            var last = (await _users.GetClaimsAsync(u)).FirstOrDefault(c => c.Type == LastLoginClaim)?.Value;
            people.Add(new(u, await CustomerData.NameAsync(_db, u.Email ?? ""), roles,
                DateTime.TryParse(last, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null,
                IsLockedOut(u), await _users.HasPasswordAsync(u)));
        }
        return people.OrderBy(p => p.Roles.Contains(Admin) ? 0 : 1).ThenBy(p => p.Name).ToList();
    }

    /// New employee: a login WITHOUT password (they choose one via the setup link, shown once to the Admin), the name
    /// and the departments. An existing customer login just gets the roles (no setup link: it has its own password).
    public async Task<Result> InviteAsync(string? name, string? email, IEnumerable<string>? roles, string actor)
    {
        if (!Input.IsEmail(email)) return new("Enter a valid e-mail address.");
        if (MemberService.NameProblem(name) is { } nameProblem) return new(nameProblem);
        var picked = Clean(roles);
        if (picked.Count == 0) return new("Choose at least one department.");

        email = email.Trim();
        var user = await _users.FindByEmailAsync(email);
        if (user is not null && (await _users.GetRolesAsync(user)).Any(Roles.Contains))
            return new($"{email} already works here. Change their departments below.");

        var created = user is null;
        if (user is null)
        {
            user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
            if (!(await _users.CreateAsync(user)).Succeeded) return new("This login could not be created. Try again.");
            await _members.SetNameAsync(user, name);
        }
        else
        {
            await _members.NameIfMissingAsync(user, name);
        }
        await _users.AddToRolesAsync(user, picked);
        await Audit.WriteAsync(_db, actor, "staff.invite", email, string.Join(", ", picked));   // #91
        return new(null, created ? await _members.PasswordSetupCodeAsync(user) : null);
    }

    /// Departments of one person. Open sessions pick the change up within a minute (security stamp check, Program.cs).
    public async Task<Result> SetRolesAsync(string userId, IEnumerable<string>? roles, ClaimsPrincipal actor)
    {
        var user = await _users.FindByIdAsync(userId);
        var current = user is null ? [] : (await _users.GetRolesAsync(user)).Where(Roles.Contains).ToList();
        if (user is null || current.Count == 0) return new("This person no longer exists.");   // staff only, never a customer
        var picked = Clean(roles);
        if (picked.Count == 0) return new("Choose at least one department. To stop someone's work here, switch their access off.");

        if (current.Contains(Admin) && !picked.Contains(Admin))
        {
            if (user.Id == _users.GetUserId(actor)) return new("You can't remove your own Admin role.");
            if (await ActiveAdminsAsync() <= 1) return new("LoopCasts needs at least one Admin.");
        }

        await _users.RemoveFromRolesAsync(user, current.Except(picked));
        await _users.AddToRolesAsync(user, picked.Except(current));
        await Audit.WriteAsync(_db, Audit.Who(actor), "staff.roles", user.Email!, $"{string.Join(", ", current)} → {string.Join(", ", picked)}");
        return new(null);
    }

    /// Access off = the login can't sign in (Identity lockout without end) and its open session ends (new security
    /// stamp). The person and their departments stay, so access on gives everything back.
    public async Task<Result> SetAccessAsync(string userId, bool on, ClaimsPrincipal actor)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !(await _users.GetRolesAsync(user)).Any(Roles.Contains))
            return new("This person no longer exists.");   // staff only: People never locks out a customer
        if (!on)
        {
            if (user.Id == _users.GetUserId(actor)) return new("You can't switch off your own access.");
            if (await _users.IsInRoleAsync(user, Admin) && !IsLockedOut(user) && await ActiveAdminsAsync() <= 1)
                return new("LoopCasts needs at least one Admin.");
            await _users.SetLockoutEnabledAsync(user, true);
            await _users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            await _users.UpdateSecurityStampAsync(user);
        }
        else
        {
            await _users.SetLockoutEndDateAsync(user, null);
            await _users.ResetAccessFailedCountAsync(user);
        }
        await Audit.WriteAsync(_db, Audit.Who(actor), on ? "staff.access-on" : "staff.access-off", user.Email!);
        return new(null);
    }

    /// A new set-password link for a staff login that has no password yet (seeded team, lost invite).
    public async Task<Result> SetupCodeAsync(string userId, ClaimsPrincipal actor)
    {
        var user = await _users.FindByIdAsync(userId);
        if (user is null || !(await _users.GetRolesAsync(user)).Any(Roles.Contains)) return new("This person no longer exists.");
        if (await _users.HasPasswordAsync(user)) return new("They already chose a password. They can use \"Forgot password\".");
        await Audit.WriteAsync(_db, Audit.Who(actor), "staff.setup-link", user.Email!);   // never the code itself
        return new(null, await _members.PasswordSetupCodeAsync(user));
    }

    /// Cookie event after a successful login: staff get "last login" stored for Admin › People. Customers: nothing.
    /// Never fails the login itself (a busy database only costs the timestamp).
    public static async Task RecordLoginAsync(CookieSignedInContext context)
    {
        if (context.Principal is not { } principal || !IsStaff(principal)) return;
        var services = context.HttpContext.RequestServices;
        try
        {
            var users = services.GetRequiredService<UserManager<IdentityUser>>();
            if (await users.GetUserAsync(principal) is { } user)
                await MemberService.SetClaimAsync(users, user, LastLoginClaim, DateTime.UtcNow.ToString("O"));
        }
        catch (Exception ex)
        {
            services.GetRequiredService<ILogger<StaffService>>().LogWarning(ex, "Could not store the last login");
        }
    }

    private static List<string> Clean(IEnumerable<string>? roles) =>   // never trust the form: only known roles
        roles?.Where(Roles.Contains).Distinct().ToList() ?? [];

    private static bool IsLockedOut(IdentityUser u) => u.LockoutEnd is { } end && end > DateTimeOffset.UtcNow;

    private async Task<int> ActiveAdminsAsync() => (await _users.GetUsersInRoleAsync(Admin)).Count(u => !IsLockedOut(u));
}
