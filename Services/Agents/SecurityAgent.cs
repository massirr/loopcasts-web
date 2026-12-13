using System.Globalization;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #101: Tom's (and Marieke's) agent. Every morning it reads the access list and the audit log and mails IT + Admin
/// one line per finding with its severity, or "all clear" (proof that it ran). Where an action makes sense it proposes
/// it: offboarding someone whose access sits unused (an Admin decides, #95). It can't change roles or keys itself: its
/// only action is that proposal, and AgentContext has no door that writes.
/// </summary>
public static class SecurityAgent
{
    public static readonly AgentDef Definition = new(
        Key: "security",
        Name: "Security check",
        Department: StaffService.IT,
        Checks: "Who has access, odd logins and old keys (audit log), in a daily mail. Access that sits unused opens a case.",
        Instructions: "Every morning and whenever staff access changes, check who has access to the site and what happened in the audit log. Tell Tom and "
            + "Marieke about forgotten access, odd logins and old keys, one short line each with how serious it is. "
            + "Put access that sits unused on the board for IT (an offboarding stays Marieke's). Calm and plain, no alarm words.",
        Trigger: new(DailyAt: new TimeOnly(7, 30), OnEvents: [StaffChanged]),   // before the office opens; #136: and at once
        Actions: ["staff.offboard"],
        Run: RunAsync);

    /// #136: an Admin changed staff in Admin › People (invite, departments, access, offboard). Still one mail a day.
    public const string StaffChanged = "StaffChanged";

    public const int UnusedDays = 30, KeyDays = 90, ReminderDays = 14;
    public static readonly TimeOnly OfficeOpens = new(8, 0), OfficeCloses = new(18, 0);   // Monday to Friday, Brussels

    public enum Severity { High, Medium, Low }

    /// One thing to look at. Offboard = the staff login an offboarding is proposed for.
    public record Finding(Severity Severity, string Text, string? Offboard = null);

    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
    private static string Time(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Brussels)
        .ToString("ddd dd/MM HH:mm", CultureInfo.InvariantCulture);

    public static bool OfficeHours(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Brussels);
        var time = TimeOnly.FromDateTime(local);
        return local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && time >= OfficeOpens && time < OfficeCloses;
    }

    private record Staff(string Id, string Email, List<string> Roles, bool AccessOff);

    /// Every rule, on what the site stores: staff logins and roles, the last-login claim, the audit log, offboardings
    /// and the MCP key record (#101: fingerprints only). Staff e-mails appear; customers only as a count.
    public static async Task<List<Finding>> FindAsync(AppDbContext db, DateTime nowUtc)
    {
        var day = nowUtc.AddHours(-24);
        var now = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        var rows = await (from ur in db.UserRoles
                          join r in db.Roles on ur.RoleId equals r.Id
                          join u in db.Users on ur.UserId equals u.Id
                          where StaffService.Roles.Contains(r.Name!)
                          select new { u.Id, u.Email, Role = r.Name!, u.LockoutEnd }).ToListAsync();
        // SQLite can't compare DateTimeOffset: access off (lockout) is checked here
        var staff = rows.GroupBy(r => r.Id).Select(g => new Staff(g.Key, g.First().Email ?? "", g.Select(r => r.Role).ToList(),
            g.First().LockoutEnd is { } end && end > now)).ToList();
        var lastLogins = (await db.UserClaims.Where(c => c.ClaimType == StaffService.LastLoginClaim)
                .Select(c => new { c.UserId, c.ClaimValue }).ToListAsync())
            .ToDictionary(c => c.UserId, c => DateTime.TryParse(c.ClaimValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at.ToUniversalTime() : (DateTime?)null);
        var staffAudit = await db.AuditEntries.AsNoTracking().Where(a => a.Action.StartsWith("staff.")).ToListAsync();
        var findings = new List<Finding>();

        // 1. Access that sits unused: no login for 30+ days (never logged in: counted from their invite or last change)
        foreach (var s in staff.Where(s => !s.AccessOff))
        {
            var login = lastLogins.GetValueOrDefault(s.Id);
            var since = login ?? staffAudit.Where(a => a.Target == s.Email || a.Target == s.Id).Select(a => (DateTime?)a.At).Max();
            if (since > nowUtc.AddDays(-UnusedDays)) continue;
            var who = $"{s.Email} ({string.Join(", ", s.Roles)})";
            if (login is { } last)
                findings.Add(new(Severity.Medium, $"{who} hasn't logged in for {(nowUtc - last).Days} days but still has access.",
                    s.Roles.Contains(StaffService.Admin) ? null : s.Id));   // an Admin's access: the Admins decide together
            else
                findings.Add(new(Severity.Low, $"{who} has access but never logged in: send a new setup link, or switch access off."));
        }

        // 2. Offboarded, but something is still on (and they weren't onboarded again since)
        var changes = await db.StaffChanges.AsNoTracking().Include(c => c.Steps).ToListAsync();
        foreach (var off in changes.Where(c => c.Kind == StaffChange.Offboard).GroupBy(c => c.UserId).Select(g => g.MaxBy(c => c.At)!))
        {
            if (changes.Any(c => c.Kind == StaffChange.Onboard && c.UserId == off.UserId && c.At > off.At)) continue;
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == off.UserId);
            // #163: a #141 merge after it moved a twin's offboarding here and decided the access (the admin login stays on)
            if (user is not null && staffAudit.Any(a => a.Action == "staff.merged" && a.At > off.At && a.Target.EndsWith($"→ {user.Email}"))) continue;
            var on = new List<string>();
            if (user is not null && !(user.LockoutEnd is { } end && end > now)) on.Add("the site login is on");
            if (staff.FirstOrDefault(s => s.Id == off.UserId) is { } back) on.Add($"departments {string.Join(", ", back.Roles)}");
            var when = Time(off.At);
            if (on.Count > 0)
                findings.Add(new(Severity.High, $"{off.Email} was offboarded ({when}), but {string.Join(" and ", on)}."));
            else if (off.At > nowUtc.AddDays(-ReminderDays))
                foreach (var step in off.Steps.Where(st => st.Status != StepStatus.Done).OrderBy(st => st.Position))
                    findings.Add(new(Severity.Medium, $"{off.Email} was offboarded ({when}); {step.System} is "
                        + (step.Status == StepStatus.Failed ? "failed" : "still to check by hand") + ": make sure that access is gone."));
        }

        // 3. Who got or lost departments in the last 24 hours
        string Name(string target) => staff.FirstOrDefault(s => s.Id == target)?.Email
            ?? changes.FirstOrDefault(c => c.UserId == target)?.Email ?? target;
        foreach (var a in staffAudit.Where(a => a.At >= day && a.Action is "staff.roles" or "staff.invite" or "staff.access-on"
                     or "staff.offboard").OrderBy(a => a.At))   // an onboarding is a staff.invite
            findings.Add(new(Severity.Low, $"{Time(a.At)} {a.Actor}: {a.Action} {Name(a.Target)}"
                + (a.Action is "staff.roles" or "staff.invite" ? $" ({a.Result})" : "") + "."));

        // 4. Logins locked after wrong passwords (LoopCastsSignInManager) in the last 24 hours
        var locks = await db.AuditEntries.AsNoTracking().Where(a => a.Action == LoopCastsSignInManager.LockoutAction && a.At >= day)
            .Select(a => a.Target).ToListAsync();
        foreach (var g in locks.Where(id => staff.Any(s => s.Id == id)).GroupBy(id => id))
            findings.Add(new(Severity.High, $"{Name(g.Key)} was locked {g.Count()} time(s) after wrong passwords: was it them?"));
        var customers = locks.Where(id => staff.All(s => s.Id != id)).Distinct().Count();
        if (customers > 0)
            findings.Add(new(customers >= 3 ? Severity.High : Severity.Medium,
                $"{customers} customer login(s) locked after wrong passwords{(customers >= 3 ? ": someone may be guessing passwords" : "")}."));

        // 5. MCP keys older than 90 days (or refused at an offboarding and still set)
        var sets = await db.AuditEntries.AsNoTracking().Where(a => a.Action == McpScopes.KeysAction).OrderBy(a => a.Id)
            .Select(a => new { a.At, a.Result }).ToListAsync();
        if (sets.Count > 0)
        {
            var revoked = await db.RevokedMcpKeys.AsNoTracking().Select(k => k.Fingerprint).ToListAsync();
            foreach (var key in sets[^1].Result.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var (scope, print) = (key.Split(':')[0], key.Split(':')[1]);
                var since = sets[^1].At;   // back to the first entry of the run that has this key
                for (var i = sets.Count - 1; i >= 0 && sets[i].Result.Split(' ').Contains(key); i--) since = sets[i].At;
                if (revoked.Any(r => r.StartsWith(print)))
                    findings.Add(new(Severity.Low, $"The MCP key of \"{scope}\" was refused at an offboarding and is still set: set a new one (docs/mcp.md)."));
                else if ((nowUtc - since).Days >= KeyDays)
                    findings.Add(new(Severity.Medium, $"The MCP key of \"{scope}\" is {(nowUtc - since).Days} days old: time for a new one (docs/mcp.md)."));
            }
        }
        // #198: keys made on Admin › Connections: their age counts from when they were made
        foreach (var made in await db.McpKeys.AsNoTracking().Where(k => k.RevokedAt == null).ToListAsync())
            if ((nowUtc - made.MadeAt).Days >= KeyDays)
                findings.Add(new(Severity.Medium, $"The MCP key \"{made.Name}\" ({made.Scope}) is {(nowUtc - made.MadeAt).Days} days old: "
                    + "make a new one in Admin › Connections and revoke this one."));

        // 6. Staff actions outside office hours in the last 24 hours
        var emails = staff.Select(s => s.Email).Concat(changes.Select(c => c.Email)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        findings.AddRange(OutsideOfficeHours(await db.AuditEntries.AsNoTracking().Where(a => a.At >= day).ToListAsync(), emails));

        return findings.OrderBy(f => f.Severity).ToList();
    }

    /// Rule 6: per staff member, what they did outside Monday to Friday 08:00-18:00 (Brussels).
    /// ponytail: Belgian public holidays count as office days
    public static IEnumerable<Finding> OutsideOfficeHours(IEnumerable<AuditEntry> entries, ISet<string> staffEmails) =>
        entries.Where(a => staffEmails.Contains(a.Actor) && !OfficeHours(a.At)).GroupBy(a => a.Actor)
            .Select(g => new Finding(Severity.Medium, $"{g.Key}: {g.Count()} action(s) outside office hours ({Time(g.Min(a => a.At))} to "
                + $"{Time(g.Max(a => a.At))}): {string.Join(", ", g.Select(a => a.Action).Distinct())}."));

    private static async Task RunAsync(AgentContext ctx)
    {
        var findings = await FindAsync(ctx.Db, ctx.NowUtc);
        var asked = await ctx.AskedAsync("staff.offboard");
        var lines = new List<string>();
        foreach (var f in findings)
        {
            ctx.Handled++;
            var line = $"[{f.Severity}] {f.Text}";
            if (f.Offboard is { } id)
                line += asked.Contains(id) ? " (On the board for IT, or closed this week.)"
                    : (await ctx.OpenCaseAsync("staff.offboard", id, "", f.Text)).Error is { } refused ? $" (No case: {refused})"
                    : ctx.DryRun ? " (Dry run: a case for IT would be opened.)" : " (On the board for IT; an offboarding stays Marieke's, in People.)";
            ctx.Log(line);
            lines.Add(line);
        }
        if (lines.Count == 0) ctx.Log(AllClear);
        if (findings.Any(f => f.Severity == Severity.High)) ctx.Signal(CoderAgent.SecurityHigh);   // #106: an issue for Tom
        // #163: what needs attention (High, Medium) and has no offboarding case of its own goes on IT's board, once a day
        var attention = findings.Where(f => f.Severity != Severity.Low && f.Offboard is null).ToList();
        if (attention.Count > 0)
            await ctx.OpenNoteCaseAsync($"security.check {Dashboard.Today(ctx.NowUtc):yyyy-MM-dd}",
                $"Security check: {attention.Count} thing(s) to look at", string.Join(" ", attention.Select(f => $"[{f.Severity}] {f.Text}")));

        var day = Dashboard.Today(ctx.NowUtc).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var subject = $"LoopCasts security check, {day}";
        if (await ctx.ReportedAsync(subject)) return;   // one mail a day; a second run only logs
        // only this sentence goes through the AI polish; the findings stay exactly as the rules wrote them
        var intro = await ctx.TextAsync(lines.Count == 0 ? "Good morning. Today's security check found nothing to look at."
            : $"Good morning. Today's security check found {lines.Count} thing(s) to look at, the most serious first.", 300);
        List<string> text = [intro, ""];
        if (lines.Count == 0) text.Add(AllClear);
        else text.AddRange(lines.Select(l => "- " + l));
        text.AddRange(["", "Admin › People and Admin › Audit have the details; proposals wait in Admin › Approvals."]);
        await ctx.ReportAsync(subject, string.Join("\n", text));
    }

    public const string AllClear = "All clear: no forgotten access, odd logins, old keys or late actions found.";
}
