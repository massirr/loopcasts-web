using System.Collections.Concurrent;
using System.Security.Claims;
using LoopCastsWeb.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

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
        ["/Admin/Agents"] = [Finance, Support, Content, Marketing, IT],   // #104: all see the automatic checks; who may act: AgentRunner.MayManage
        // #199 (ADR 0010 C): a person watches their department's agent and cases; the pages check "Admin or that
        // department" per agent and per case (Cases.MaySpeak): opening the page is not enough
        ["/Admin/Agent"] = [Finance, Support, Content, Marketing, IT],
        ["/Admin/Case"] = [Finance, Support, Content, Marketing, IT],
    };

    public static string[] RolesFor(string page) => [Admin, .. PageDepartments.GetValueOrDefault(page, [])];
    public static bool MayOpen(ClaimsPrincipal user, string page) => RolesFor(page).Any(user.IsInRole);
    public static bool IsStaff(ClaimsPrincipal user) => Roles.Any(user.IsInRole);

    /// Where the header's "Admin" link goes: #162 the Office for Marieke (an Admin: what waits for her, what the agents
    /// did, every case), the dashboard (#92) for other staff, null for a customer.
    public static string? Home(ClaimsPrincipal user) =>
        MayOpen(user, "/Admin/Office") ? "/Admin/Office" : MayOpen(user, "/Admin/Index") ? "/Admin/Index" : null;

    /// #92: the admin side nav, grouped by department. Each person sees only the links they may open (MayOpen) and
    /// only the groups that keep a link. A new admin page = one line here + its departments in PageDepartments.
    public record NavLink(string Page, string Text, string? Scope = null);   // Scope: an agent page (#199)
    public static readonly (string Group, NavLink[] Links)[] Navigation =
    [
        // #162: the Office (Admin only) is Marieke's home; the agents are under People (#160), Admin › Agents (the site's
        // own checks) is reached from the dashboard
        ("Overview", [new("/Admin/Office", "Office"), new("/Admin/Index", "Dashboard"), new("/Admin/Approvals", "Approvals"),
            new("/Admin/Simulation", "Simulation")]),   // #147: Admin only (not in PageDepartments)
        ("Finance", [new("/Admin/Finance", "Income and Stripe"), new("/Admin/Invoices", "Invoices & accounts")]),
        ("Customers and support", [new("/Admin/Tickets", "Tickets"), new("/Admin/Orders", "Orders"), new("/Admin/Customers", "Customers"), new("/Admin/Import", "Import old data")]),
        ("Content", [new("/Admin/Courses", "Course editor")]),   // #165: the top bar's "Courses" is the public catalogue
        ("Marketing", [new("/Admin/Newsletter", "Newsletter")]),
        ("People and security", [new("/Admin/People", "People"), new("/Admin/Connections", "Connections"),   // #198: Admin only
            new("/Admin/Audit", "Audit log")]),
    ];

    /// #199: a department person also gets "Your agent" first: their department's AI agent and its cases. Marieke
    /// (Admin) reaches every agent from the Office and People.
    public static List<(string Group, NavLink[] Links)> NavigationFor(ClaimsPrincipal user)
    {
        var groups = Navigation.Select(g => (g.Group, g.Links.Where(l => MayOpen(user, l.Page)).ToArray()))
            .Where(g => g.Item2.Length > 0).ToList();
        var mine = user.IsInRole(Admin) ? [] : Cases.Agents.Where(a => a.Department is { } d && user.IsInRole(d))
            .Select(a => new NavLink("/Admin/Agent", a.Name, a.Scope)).ToArray();
        if (mine.Length > 0) groups.Insert(0, ("Your agent", mine));
        return groups;
    }

    /// The handbook team, seeded once (AdminSeeder). #157: one address per person, <firstname>@loopcasts.admin (was
    /// @loopcasts.example); older logins of the same person are merged and renamed at start-up (TidyTeamAsync).
    public static readonly (string Name, string Email, string Role)[] Team =
    [
        ("Marieke De Smet", "marieke@loopcasts.admin", Admin),
        ("Lotte Janssens", "lotte@loopcasts.admin", Support),
        ("Pieter Claes", "pieter@loopcasts.admin", Content),
        ("Yasmine El Amrani", "yasmine@loopcasts.admin", Marketing),
        ("Tom Verhaeghe", "tom@loopcasts.admin", IT),
    ];

    /// #141: the handbook person a login belongs to: the same mailbox name at a loopcasts domain
    /// (marieke@loopcasts.test, @loopcasts.example or @loopcasts.admin = Marieke). Any other address: null.
    public static (string Name, string Email, string Role)? HandbookPerson(string email)
    {
        var at = email.IndexOf('@');
        if (at < 1 || !email[(at + 1)..].StartsWith("loopcasts.", StringComparison.OrdinalIgnoreCase)) return null;
        var i = Array.FindIndex(Team, p => p.Email.StartsWith(email[..(at + 1)], StringComparison.OrdinalIgnoreCase));
        return i < 0 ? null : Team[i];
    }

    public const string LastLoginClaim = "last_login";

    /// #146: "last seen" for Admin › Office: any staff request, written at most once a minute per person; seen in the
    /// last 5 minutes = online now.
    public const string LastSeenClaim = "last_seen";
    public static readonly TimeSpan SeenEvery = TimeSpan.FromMinutes(1), OnlineFor = TimeSpan.FromMinutes(5);
    public static bool IsOnline(DateTime? lastSeen, DateTime nowUtc) => lastSeen is { } at && nowUtc - at < OnlineFor;
    // ponytail: per app instance (F1 = one); scaled out, each instance writes once a minute, still bounded
    private static readonly ConcurrentDictionary<string, DateTime> SeenWritten = new();

    /// #167: logins that can sign in but have no role at all (no department, not a customer). The open sign-up page made
    /// such logins; offboarded staff have no role either but are locked, so they don't count. Logged at every start.
    public static async Task<int> UnlockedWithoutRoleAsync(AppDbContext db, DateTimeOffset now)
    {
        var lockouts = await db.Users.Where(u => !db.UserRoles.Any(r => r.UserId == u.Id)).Select(u => u.LockoutEnd).ToListAsync();
        return lockouts.Count(end => end is null || end <= now);   // client side: SQLite can't compare DateTimeOffset
    }

    /// Stores "seen now" unless this person was stored less than a minute ago. Only the request that wins the
    /// dictionary update writes, so two requests at once never add two rows.
    public static async Task SeenAsync(AppDbContext db, string userId, DateTime nowUtc)
    {
        var mine = SeenWritten.TryGetValue(userId, out var last)
            ? nowUtc - last >= SeenEvery && SeenWritten.TryUpdate(userId, nowUtc, last)
            : SeenWritten.TryAdd(userId, nowUtc);
        if (!mine) return;
        var at = nowUtc.ToString("O");
        if (await db.UserClaims.Where(c => c.UserId == userId && c.ClaimType == LastSeenClaim)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.ClaimValue, at)) > 0) return;
        var claim = db.UserClaims.Add(new IdentityUserClaim<string> { UserId = userId, ClaimType = LastSeenClaim, ClaimValue = at });
        try { await db.SaveChangesAsync(); }
        finally { claim.State = EntityState.Detached; }   // the request's own context: a failed insert never rides along with the page's save
    }

    private readonly UserManager<IdentityUser> _users;
    private readonly MemberService _members;
    private readonly AppDbContext _db;

    public StaffService(UserManager<IdentityUser> users, MemberService members, AppDbContext db)
    {
        _users = users;
        _members = members;
        _db = db;
    }

    public record Person(IdentityUser User, string Name, List<string> Roles, DateTime? LastLogin, bool AccessOff, bool HasPassword,
        DateTime? LastSeen = null);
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
            var claims = await _users.GetClaimsAsync(u);
            DateTime? When(string type) => DateTime.TryParse(claims.FirstOrDefault(c => c.Type == type)?.Value, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;
            people.Add(new(u, await CustomerData.NameAsync(_db, u.Email ?? ""), roles, When(LastLoginClaim),
                IsLockedOut(u), await _users.HasPasswordAsync(u), When(LastSeenClaim)));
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

    /// #141: one login per person. The handbook login (`from`, seeded by #90 without password) goes into the seeded
    /// login that can sign in (`into`): its departments, name, later last login and every row that names it move over,
    /// then it is deleted. The audit keeps the old entries (append-only) plus one staff.merged line naming both.
    /// A switched-off (offboarded) twin switches `into` off too, except for the handbook Admin: `into` is then the
    /// configured admin login, which is never locked out. Admin also stays when no other active Admin exists.
    /// All in one transaction: a failure leaves both logins as they were (the seeder logs it and the site starts).
    public async Task MergeAsync(IdentityUser from, IdentityUser into, string handbookRole)
    {
        try { await MergeInTransactionAsync(from, into, handbookRole); }
        catch
        {
            _db.ChangeTracker.Clear();   // rolled back: no half-done change may be saved later by another call
            throw;
        }
    }

    private async Task MergeInTransactionAsync(IdentityUser from, IdentityUser into, string handbookRole)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();   // UserManager saves through this same context
        var roles = (await _users.GetRolesAsync(from)).Where(Roles.Contains).ToList();
        var current = (await _users.GetRolesAsync(into)).Where(Roles.Contains).ToList();
        var otherAdmins = (await _users.GetUsersInRoleAsync(Admin)).Any(u => u.Id != from.Id && u.Id != into.Id && !IsLockedOut(u));
        if (handbookRole == Admin || (current.Contains(Admin) && !otherAdmins)) roles = roles.Union([Admin]).ToList();
        Check(await _users.RemoveFromRolesAsync(into, current.Except(roles)));
        Check(await _users.AddToRolesAsync(into, roles.Except(current)));
        if (IsLockedOut(from) && !roles.Contains(Admin))
        {
            Check(await _users.SetLockoutEnabledAsync(into, true));
            Check(await _users.SetLockoutEndDateAsync(into, from.LockoutEnd));
        }

        var claims = await _users.GetClaimsAsync(from);
        if (claims.FirstOrDefault(c => c.Type == MemberService.NameClaim)?.Value is { } name)
            await _members.SetNameAsync(into, name);
        var last = claims.FirstOrDefault(c => c.Type == LastLoginClaim)?.Value;
        var mine = (await _users.GetClaimsAsync(into)).FirstOrDefault(c => c.Type == LastLoginClaim)?.Value;
        if (last is not null && string.CompareOrdinal(last, mine) > 0)   // ISO "O" strings sort like the times
            await MemberService.SetClaimAsync(_users, into, LastLoginClaim, last);

        string old = from.Email!, now = into.Email!;
        await _db.Proposals.Where(p => p.Type == "staff.offboard" && p.Target == from.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Target, into.Id));
        await _db.StaffChanges.Where(c => c.UserId == from.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.UserId, into.Id));
        await MoveNamedRowsAsync(into.Id, old, now);

        Check(await _users.DeleteAsync(from));
        await Audit.WriteAsync(_db, "seed", "staff.merged", $"{old} → {now}", "same person, one login (#141)");
        await tx.CommitAsync();
    }

    /// Rows that name a staff member by e-mail follow them to their new address (the audit log keeps the old one).
    private async Task MoveNamedRowsAsync(string userId, string old, string now)
    {
        await _db.Proposals.Where(p => p.DecidedBy == old).ExecuteUpdateAsync(s => s.SetProperty(p => p.DecidedBy, now));
        await _db.StaffChanges.Where(c => c.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Email, now));
        await _db.StaffChanges.Where(c => c.By == old).ExecuteUpdateAsync(s => s.SetProperty(c => c.By, now));
        await _db.SentNewsletters.Where(n => n.SentBy == old).ExecuteUpdateAsync(s => s.SetProperty(n => n.SentBy, now));
        await CustomerData.MoveToEmailAsync(_db, old, now);   // orders, accounts, tickets (none expected for staff)
    }

    /// #157: each handbook person has ONE login, at their team address. Older logins of the same person (the #90 seed
    /// at @loopcasts.example, a user-secrets login at @loopcasts.test) go into the one with a password (MergeAsync: it
    /// takes the handbook department), and that login gets the team address. Every start; once tidy it changes nothing.
    /// Access stays as an Admin set it (a switched-off person stays off). A person whose tidy fails is logged and retried
    /// at the next start (each merge/rename is its own transaction).
    /// Only these domains are ever staff logins (#90 seed, user-secrets, #157); a customer at another loopcasts.*
    /// address is never merged.
    private static readonly string[] StaffDomains = ["@loopcasts.example", "@loopcasts.test", "@loopcasts.admin"];

    public async Task TidyTeamAsync(ILogger logger)
    {
        foreach (var person in Team)
        {
            try
            {
                var mailbox = person.Email[..(person.Email.IndexOf('@') + 1)].ToUpperInvariant();   // "MARIEKE@"
                var logins = (await _db.Users.Where(u => u.NormalizedEmail!.StartsWith(mailbox)).ToListAsync())
                    .Where(u => StaffDomains.Any(d => u.Email!.EndsWith(d, StringComparison.OrdinalIgnoreCase))).ToList();
                if (logins.Count == 0) continue;
                var keeper = logins.OrderByDescending(u => u.PasswordHash is not null)
                    .ThenByDescending(u => string.Equals(u.Email, person.Email, StringComparison.OrdinalIgnoreCase)).First();
                foreach (var other in logins.Where(u => u.Id != keeper.Id))
                {
                    await MergeAsync(other, keeper, person.Role);
                    logger.LogInformation("Merged the login {Old} into {Keeper} (#157)", other.Email, keeper.Email);
                }
                if (!string.Equals(keeper.Email, person.Email, StringComparison.OrdinalIgnoreCase))
                {
                    var old = keeper.Email;
                    await RenameAsync(keeper, person.Email);
                    logger.LogInformation("Renamed the login {Old} to {New} (#157)", old, person.Email);
                }
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Could not tidy the login of {Name} (#157); the next start retries", person.Name);
            }
        }
    }

    private async Task RenameAsync(IdentityUser user, string email)
    {
        var old = user.Email!;
        await using var tx = await _db.Database.BeginTransactionAsync();
        Check(await _users.SetUserNameAsync(user, email));
        Check(await _users.SetEmailAsync(user, email));   // new security stamp: an open session logs in again
        user.EmailConfirmed = true;
        Check(await _users.UpdateAsync(user));
        await MoveNamedRowsAsync(user.Id, old, email);
        await Audit.WriteAsync(_db, "seed", "staff.renamed", $"{old} → {email}", "one address per person (#157)");
        await tx.CommitAsync();
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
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
