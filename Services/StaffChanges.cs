using System.Security.Claims;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #95: an employee leaves or joins with ONE action in Admin › People, and Marieke reads one report (StaffChange)
/// instead of a checklist. The site does its own part at once (code, ADR 0001 rule 3: security); n8n does the
/// outside part (its own users, through the n8n API) and reports each step back (AutomationApi).
///   Offboard = login switched off (lockout + new security stamp: open sessions end within a minute), every staff
///              role removed, the MCP keys their departments could know refused (McpScopes.Department).
///              The login stays, switched off, so the audit history keeps pointing to it.
///   Onboard  = StaffService.InviteAsync (login without password + departments + set-password link) + an n8n invite.
/// "Azure" = the site's own login database on the App Service (ASP.NET Identity, not Entra ID; decision in #95).
/// Offboarding can also be proposed (`staff.offboard`, MCP `propose_offboard_staff`): only an Admin approves.
/// </summary>
public class StaffChanges
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;
    private readonly IConfiguration _config;
    private readonly N8nNotifier _n8n;
    private readonly StaffService _staff;

    public StaffChanges(AppDbContext db, UserManager<IdentityUser> users, IConfiguration config, N8nNotifier n8n, StaffService staff) =>
        (_db, _users, _config, _n8n, _staff) = (db, users, config, n8n, staff);

    public record Result(string? Error, int? ChangeId = null, string? SetupCode = null);

    /// What a person still does by hand (the report lists it; nothing here can do it).
    public static readonly Dictionary<string, string[]> Leftovers = new()
    {
        [StaffChange.Offboard] =
        [
            "Shared passwords: change the ones they knew, and move paswoorden.xlsx into a password manager.",
            "Accounts outside the site (Stripe, Mailtrap, GitHub, Tailscale): remove them there.",
            "Laptop and keys back; forward their mailbox.",
        ],
        [StaffChange.Onboard] =
        [
            "Password manager: give them the shared vault (never paswoorden.xlsx).",
            "Accounts outside the site their department needs (Stripe, GitHub, …).",
            "Laptop and a work e-mail address.",
        ],
    };

    private const string Azure = "Azure";
    private const string AzureText = "Their login lives in the site's own database on the App Service (ASP.NET Identity, " +
        "not Entra ID): ";

    // ---- offboard ----

    public async Task<Result> OffboardAsync(string userId, ClaimsPrincipal actor)
    {
        if (userId == _users.GetUserId(actor)) return new("You can't offboard yourself.");
        if (await ProblemAsync(_db, userId) is { } problem) return new(problem);

        var (change, summary) = await ApplyOffboardAsync(_db, _config, (await _db.Users.FindAsync(userId))!, Audit.Who(actor));
        Audit.Add(_db, Audit.Who(actor), "staff.offboard", userId, summary);
        await _db.SaveChangesAsync();
        await NotifyAsync(change);
        return new(null, change.Id);
    }

    /// The proposal's check, again when it's approved: still staff, and never the last Admin.
    public static Task<string?> CheckOffboardAsync(AppDbContext db, Proposal p) => ProblemAsync(db, p.Target);

    private static async Task<string?> ProblemAsync(AppDbContext db, string userId)
    {
        var roles = await StaffRolesAsync(db, userId);
        if (roles.Count == 0) return "This person doesn't work here (any more).";
        if (roles.Any(r => r.Name == StaffService.Admin) && await ActiveAdminsAsync(db) <= 1) return "LoopCasts needs at least one Admin.";
        return null;
    }

    /// The site's part, on tracked entities, NOT saved: the People button saves it with its audit entry, an approved
    /// proposal with its new status (one save, so it runs at most once, #91).
    public static async Task<(StaffChange Change, string Summary)> ApplyOffboardAsync(AppDbContext db, IConfiguration config,
        IdentityUser user, string by)
    {
        var now = DateTime.UtcNow;
        var roles = await StaffRolesAsync(db, user.Id);
        var departments = roles.Select(r => r.Name).ToList();
        db.UserRoles.RemoveRange(roles.Select(r => r.Row));
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        user.SecurityStamp = Guid.NewGuid().ToString();   // the 1-minute stamp check (Program.cs) ends open sessions

        // MCP keys they could know: refused by fingerprint until someone sets a new value (the site can't change settings)
        var scopes = McpScopes.ScopesKnownTo(departments);
        var revoked = new List<string>();
        foreach (var scope in scopes)
        {
            foreach (var fingerprint in McpScopes.ConfiguredKeys(scope, config).Select(McpScopes.Fingerprint).Distinct())
            {
                if (!db.RevokedMcpKeys.Local.Any(k => k.Fingerprint == fingerprint) && !await db.RevokedMcpKeys.AnyAsync(k => k.Fingerprint == fingerprint))
                    db.RevokedMcpKeys.Add(new RevokedMcpKey { Scope = scope, Fingerprint = fingerprint, At = now, Reason = $"offboarding of {user.Email}" });
                if (!revoked.Contains(scope)) revoked.Add(scope);
            }
        }
        // #198: keys made on Admin › Connections for those scopes stop at once too
        foreach (var made in await db.McpKeys.Where(k => scopes.Contains(k.Scope) && k.RevokedAt == null).ToListAsync())
        {
            (made.RevokedAt, made.RevokedBy) = (now, $"offboarding of {user.Email}");
            if (!revoked.Contains(made.Scope)) revoked.Add(made.Scope);
        }
        var keys = revoked.Count > 0
            ? $"Refused from now on: {string.Join(", ", revoked)}. Whoever still uses them gets a new key (docs/mcp.md)."
            : scopes.Count > 0 ? $"No key set for {string.Join(", ", scopes)}: nothing to revoke." : "Their departments use no MCP client.";

        var change = new StaffChange
        {
            Kind = StaffChange.Offboard, UserId = user.Id, Email = user.Email!, Name = await CustomerData.NameAsync(db, user.Email!),
            By = by, At = now,
            Steps =
            [
                Step(1, "Site login", StepStatus.Done, "Switched off: they can't log in, an open session ends within a minute."),
                Step(2, "Departments", StepStatus.Done, $"Removed: {string.Join(", ", departments)}."),
                Step(3, "MCP keys", StepStatus.Done, keys),
                Step(4, Azure, StepStatus.Done, AzureText + "switching it off here is what removes them from Azure. Nothing paid."),
                Step(5, StaffChangeStep.N8n, StepStatus.Manual, Waiting),
            ],
        };
        db.StaffChanges.Add(change);
        var summary = $"Offboarded: login off, {string.Join(", ", departments)} removed, " +
            (revoked.Count > 0 ? $"MCP keys refused ({string.Join(", ", revoked)})." : "no MCP key to refuse.");
        return (change, summary);
    }

    // ---- onboard ----

    /// People's "Add an employee": the invite from #90, now with a report and an n8n invite.
    public async Task<Result> OnboardAsync(string? name, string? email, IEnumerable<string>? roles, ClaimsPrincipal actor)
    {
        var invited = await _staff.InviteAsync(name, email, roles, Audit.Who(actor));
        if (invited.Error is not null) return new(invited.Error);

        var user = (await _users.FindByEmailAsync(email!.Trim()))!;
        var departments = (await StaffRolesAsync(_db, user.Id)).Select(r => r.Name);
        // a colleague who comes back: their offboarding switched the login off, onboarding switches it on again
        var back = await _db.StaffChanges.AnyAsync(c => c.UserId == user.Id && c.Kind == StaffChange.Offboard);
        if (back)
        {
            await _users.SetLockoutEndDateAsync(user, null);
            await _users.ResetAccessFailedCountAsync(user);
        }
        // the invite makes a link only for a NEW login; an existing one without a password needs one too
        var code = invited.SetupCode ?? (await _users.HasPasswordAsync(user) ? null : (await _staff.SetupCodeAsync(user.Id, actor)).SetupCode);
        var change = new StaffChange
        {
            Kind = StaffChange.Onboard, UserId = user.Id, Email = user.Email!, Name = await CustomerData.NameAsync(_db, user.Email!),
            By = Audit.Who(actor), At = DateTime.UtcNow,
            Steps =
            [
                Step(1, "Site login", StepStatus.Done, back ? "Switched on again (they worked here before)."
                    : invited.SetupCode is null ? "Their existing login now has staff access." : "Created, without a password."),
                Step(2, "Departments", StepStatus.Done, $"Added: {string.Join(", ", departments)}."),
                code is null
                    ? Step(3, "Set-password link", StepStatus.Done, "Not needed: they already chose a password.")
                    : Step(3, "Set-password link", StepStatus.Manual, "Send them the link shown once on Admin › People (it works for 24 hours)."),
                Step(4, Azure, StepStatus.Done, AzureText + "nothing else to set up in Azure."),
                Step(5, StaffChangeStep.N8n, StepStatus.Manual, Waiting),
            ],
        };
        _db.StaffChanges.Add(change);
        await _db.SaveChangesAsync();
        await NotifyAsync(change);
        return new(null, change.Id, code);
    }

    // ---- n8n ----

    private const string Waiting = "Sent to n8n, waiting for its report (it usually comes within seconds).";
    private const string WaitingStart = "Sent to n8n";   // also the older wording of rows made before #143; n8n's own
    // report never starts with it (a report is always a result: done, manual or failed)

    /// #143: n8n reports within seconds. A line still waiting after this is failed, with what to do (never "waiting"
    /// forever); a report that still comes later overwrites it.
    public static readonly TimeSpan ReportWithin = TimeSpan.FromMinutes(1);

    public static bool IsWaiting(StaffChangeStep step) =>
        step.System == StaffChangeStep.N8n && step.Status == StepStatus.Manual && step.Detail.StartsWith(WaitingStart);

    public static async Task SettleLateAsync(AppDbContext db, DateTime now)
    {
        var late = await db.StaffChanges.Include(c => c.Steps).Where(c => c.Steps.Any(s => s.System == StaffChangeStep.N8n
            && s.Status == StepStatus.Manual && s.Detail.StartsWith(WaitingStart) && s.At < now - ReportWithin)).ToListAsync();
        foreach (var change in late)
        {
            var step = change.Steps.Single(s => s.System == StaffChangeStep.N8n);
            (step.Status, step.At) = (StepStatus.Failed, now);
            step.Detail = "n8n didn't report back within a minute: check n8n › Executions (\"Staff changes\"), then " +
                (change.Kind == StaffChange.Offboard ? "remove their user" : "invite them") + " in n8n › Settings › Users.";
        }
        if (late.Count > 0) await db.SaveChangesAsync();
    }

    /// The n8n step already says "waiting" (saved before sending, so a quick report from n8n is never overwritten);
    /// only when n8n can't be reached it changes to "do it by hand".
    public async Task NotifyAsync(StaffChange change)
    {
        if (await _n8n.StaffChangedAsync(change)) return;
        var step = change.Steps.Single(s => s.System == StaffChangeStep.N8n);
        (step.Status, step.Detail, step.At) = (StepStatus.Failed, change.Kind == StaffChange.Offboard   // #143: failed, never silent
            ? "n8n didn't answer: remove their user in n8n › Settings › Users."
            : "n8n didn't answer: invite them in n8n › Settings › Users.", DateTime.UtcNow);
        await _db.SaveChangesAsync();
    }

    /// After an approved `staff.offboard`: tell n8n about the report the approval just saved.
    public async Task NotifyLatestAsync(string userId)
    {
        var change = await _db.StaffChanges.Include(c => c.Steps).Where(c => c.UserId == userId && c.Kind == StaffChange.Offboard)
            .OrderByDescending(c => c.Id).FirstOrDefaultAsync();
        if (change is not null) await NotifyAsync(change);
    }

    /// n8n reports a step back (POST /api/automation/staff-changes/{id}/steps). Only a step the site made can change:
    /// n8n can't add lines to the report. Returns the problem, null = saved.
    public static async Task<string?> ReportStepAsync(AppDbContext db, int changeId, string? system, string? status, string? detail)
    {
        var change = await db.StaffChanges.Include(c => c.Steps).FirstOrDefaultAsync(c => c.Id == changeId);
        // only n8n's own line: the lines the site wrote (login, departments, keys) are never overwritten from outside
        var step = system == StaffChangeStep.N8n ? change?.Steps.FirstOrDefault(s => s.System == system) : null;
        if (change is null || step is null) return "not found";
        if (!Enum.TryParse<StepStatus>(status, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed)) return "status: done, manual or failed";
        detail = (detail ?? "").Trim();
        if (detail.Length == 0) return "detail: what happened";
        if (detail.Length > 300) detail = detail[..300] + "…";

        (step.Status, step.Detail, step.At) = (parsed, detail, DateTime.UtcNow);
        Audit.Add(db, "n8n", $"staff.{change.Kind}-step", change.UserId, $"{step.System}: {parsed}: {detail}");
        await db.SaveChangesAsync();
        return null;
    }

    // ---- helpers ----

    public static async Task<StaffChange?> FindAsync(AppDbContext db, int id) =>
        await db.StaffChanges.AsNoTracking().Include(c => c.Steps.OrderBy(s => s.Position)).FirstOrDefaultAsync(c => c.Id == id);

    public static Task<List<StaffChange>> RecentAsync(AppDbContext db, int count = 10) =>
        db.StaffChanges.AsNoTracking().OrderByDescending(c => c.Id).Take(count).ToListAsync();

    /// #184: offboardings of a duplicate login that a #141 merge later moved onto the person's one login. They were
    /// the clean-up of a twin, not a leaver: People shows them as "Merged a duplicate login" (the person stays active).
    public static async Task<HashSet<int>> MergedTwinsAsync(AppDbContext db, IEnumerable<StaffChange> changes)
    {
        var offs = changes.Where(c => c.Kind == StaffChange.Offboard).ToList();
        if (offs.Count == 0) return [];
        var ids = offs.Select(c => c.UserId).ToList();
        var emails = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Email!);
        var merges = await db.AuditEntries.AsNoTracking().Where(a => a.Action == "staff.merged").ToListAsync();
        return offs.Where(c => emails.TryGetValue(c.UserId, out var email)
                && merges.Any(a => a.At > c.At && a.Target.EndsWith($"→ {email}")))
            .Select(c => c.Id).ToHashSet();
    }

    private static StaffChangeStep Step(int position, string system, StepStatus status, string detail) =>
        new() { Position = position, System = system, Status = status, Detail = detail, At = DateTime.UtcNow };

    /// The person's staff roles, as tracked rows (so offboarding can remove them in the same save).
    private static async Task<List<(IdentityUserRole<string> Row, string Name)>> StaffRolesAsync(AppDbContext db, string userId) =>
        (await db.UserRoles.Where(ur => ur.UserId == userId)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur, r.Name }).ToListAsync())
        .Where(x => StaffService.Roles.Contains(x.Name)).Select(x => (x.ur, x.Name!)).ToList();

    // SQLite can't compare DateTimeOffset in a query: the few Admin lockout ends are compared here
    private static async Task<int> ActiveAdminsAsync(AppDbContext db)
    {
        var ends = await db.UserRoles.Join(db.Roles.Where(r => r.Name == StaffService.Admin), ur => ur.RoleId, r => r.Id, (ur, r) => ur.UserId)
            .Join(db.Users, id => id, u => u.Id, (id, u) => u.LockoutEnd).ToListAsync();
        return ends.Count(end => end is null || end <= DateTimeOffset.UtcNow);
    }
}
