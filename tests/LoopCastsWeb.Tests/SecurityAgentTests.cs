using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static LoopCastsWeb.Services.Agents.SecurityAgent;

namespace LoopCastsWeb.Tests;

/// #101: Tom's agent reads access and the audit log, reports each finding with its severity (or all clear) and only
/// proposes offboarding unused access.
public class SecurityAgentTests
{
    /// A staff login made directly (no audit entry, so "recently changed" doesn't hide it).
    private static async Task<IdentityUser> StaffAsync(IServiceProvider sp, string email, string? role, DateTime? lastLogin = null, bool off = false)
    {
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        var u = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
        await users.CreateAsync(u);
        if (role is not null) await users.AddToRoleAsync(u, role);
        if (lastLogin is { } at) await users.AddClaimAsync(u, new Claim(StaffService.LastLoginClaim, at.ToString("O")));
        if (off) await users.SetLockoutEndDateAsync(u, DateTimeOffset.MaxValue);
        return u;
    }

    private static async Task<(ServiceProvider Sp, AppDbContext Db, FakeApi N8n, Dictionary<string, IdentityUser> U)> SeedAsync()
    {
        var n8n = new FakeApi(HttpStatusCode.OK, "{}");
        var sp = TestDb.Services(n8n: n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        var now = DateTime.UtcNow;
        var u = new Dictionary<string, IdentityUser>
        {
            ["marieke"] = await StaffAsync(sp, "marieke@loopcasts.example", StaffService.Admin, now.AddHours(-1)),
            ["boss"] = await StaffAsync(sp, "boss@loopcasts.example", StaffService.Admin, now.AddDays(-50)),     // dormant Admin
            ["pieter"] = await StaffAsync(sp, "pieter@loopcasts.example", StaffService.Content, now.AddDays(-40)), // dormant
            ["yasmine"] = await StaffAsync(sp, "yasmine@loopcasts.example", StaffService.Marketing),              // never logged in
            ["tom"] = await StaffAsync(sp, "tom@loopcasts.example", null, now.AddDays(-3), off: true),            // offboarded, n8n by hand
            ["lea"] = await StaffAsync(sp, "lea@loopcasts.example", null, now.AddDays(-3)),                       // offboarded, login on again
        };
        var db = sp.GetRequiredService<AppDbContext>();
        StaffChange Off(IdentityUser x) => new()
        {
            Kind = StaffChange.Offboard, UserId = x.Id, Email = x.Email!, Name = x.Email!, By = "marieke@loopcasts.example", At = now.AddDays(-2),
            Steps = [new() { Position = 5, System = StaffChangeStep.N8n, Status = StepStatus.Manual, Detail = "waiting", At = now.AddDays(-2) }],
        };
        db.StaffChanges.AddRange(Off(u["tom"]), Off(u["lea"]));
        Audit.Add(db, "boss@loopcasts.example", "staff.roles", "marieke@loopcasts.example", "Admin → Admin, Finance");
        Audit.Add(db, "boss@loopcasts.example", "staff.setup-link", "pieter@loopcasts.example");   // attention isn't a login
        Audit.Add(db, "system", LoopCastsSignInManager.LockoutAction, u["marieke"].Id, "locked");
        foreach (var i in Enumerable.Range(1, 3)) Audit.Add(db, "system", LoopCastsSignInManager.LockoutAction, $"customer-{i}", "locked");
        await db.SaveChangesAsync();
        return (sp, db, n8n, u);
    }

    [Fact]   // criteria 1, 7: who each rule picks, with its severity
    public async Task Find_EachRule()
    {
        var (_, db, _, u) = await SeedAsync();

        var found = (await FindAsync(db, DateTime.UtcNow)).Where(f => !f.Text.Contains("outside office hours")).ToList();   // that one depends on the clock

        Assert.Contains(found, f => f is { Severity: Severity.Medium } && f.Text.StartsWith("pieter@loopcasts.example (Content) hasn't logged in for 40 days") && f.Offboard == u["pieter"].Id);
        Assert.Contains(found, f => f.Text.StartsWith("boss@loopcasts.example (Admin) hasn't logged in") && f.Offboard == null);   // Admins decide together
        Assert.Contains(found, f => f is { Severity: Severity.Low } && f.Text.StartsWith("yasmine@loopcasts.example (Marketing) has access but never logged in"));
        Assert.Contains(found, f => f is { Severity: Severity.High } && f.Text.StartsWith("lea@loopcasts.example was offboarded") && f.Text.EndsWith("but the site login is on."));
        Assert.Contains(found, f => f is { Severity: Severity.Medium } && f.Text.StartsWith("tom@loopcasts.example was offboarded") && f.Text.Contains("n8n is still to check by hand"));
        Assert.Contains(found, f => f is { Severity: Severity.Low } && f.Text.Contains("boss@loopcasts.example: staff.roles marieke@loopcasts.example (Admin → Admin, Finance)"));
        Assert.Contains(found, f => f is { Severity: Severity.High } && f.Text == "marieke@loopcasts.example was locked 1 time(s) after wrong passwords: was it them?");
        Assert.Contains(found, f => f is { Severity: Severity.High } && f.Text.StartsWith("3 customer login(s) locked"));
        Assert.DoesNotContain(found, f => f.Text.Contains("customer-1"));   // customers only as a count
        Assert.DoesNotContain(found, f => f.Text.StartsWith("marieke@loopcasts.example ("));   // she logged in an hour ago
        Assert.Equal(found.OrderBy(f => f.Severity), found);                                   // the most serious first
    }

    [Fact]   // #163 live: the #141 merge moved an offboarded twin's history onto the admin login, which stays on by design
    public async Task Find_OffboardedTwinMergedIntoTheAdmin_NotStillOn()
    {
        var (_, db, _, u) = await SeedAsync();
        db.StaffChanges.Add(new()
        {
            Kind = StaffChange.Offboard, UserId = u["marieke"].Id, Email = "marieke@loopcasts.example", Name = "Marieke",
            By = "marieke@loopcasts.example", At = DateTime.UtcNow.AddDays(-2),
        });
        Audit.Add(db, "seed", "staff.merged", "twin@loopcasts.example → marieke@loopcasts.example", "same person, one login (#141)");
        await db.SaveChangesAsync();

        var found = await FindAsync(db, DateTime.UtcNow);

        Assert.DoesNotContain(found, f => f.Text.StartsWith("marieke@loopcasts.example was offboarded"));
        Assert.Contains(found, f => f.Text.StartsWith("lea@loopcasts.example was offboarded"));   // no merge: still flagged
    }

    [Fact]   // criteria 2, 3, 5 (#159): one case for IT (only offboarding), one mail a day, nothing about access changed by the agent
    public async Task Run_OffboardingCaseForIT_MailsOnce_NeverChangesAccess()
    {
        var (sp, db, n8n, u) = await SeedAsync();
        var roles = db.UserRoles.Count();
        var runner = sp.GetRequiredService<AgentRunner>();

        var run = (await runner.RunOnceAsync(Definition, "schedule"))!;

        var c = Assert.Single(db.Cases.AsNoTracking(), x => x.About.StartsWith("staff."));   // #159: a case for IT, not a proposal
        Assert.Equal(($"staff.offboard {u["pieter"].Id}", StaffService.IT, CaseStage.WithDepartment), (c.About, c.Department, c.Stage));
        // #163: the rest that needs attention (High, Medium without an offboarding) = one case for IT a day
        var check = Assert.Single(db.Cases.AsNoTracking().Include(x => x.Events), x => x.About.StartsWith("security.check "));
        Assert.Matches(@"^security\.check \d{4}-\d{2}-\d{2}$", check.About);   // one a day (not today's date here: midnight flake)
        Assert.Equal(StaffService.IT, check.Department);
        Assert.Contains("[High] lea@loopcasts.example was offboarded", check.Events.Single().Text);
        Assert.DoesNotContain("pieter@loopcasts.example (Content)", check.Events.Single().Text);   // his has its own case
        Assert.DoesNotContain("[Low]", check.Events.Single().Text);
        Assert.Empty(db.Proposals);
        Assert.Contains("[High] lea@loopcasts.example was offboarded", run.Log);
        var mail = Assert.Single(n8n.Requests.Select(r => JsonNode.Parse(r.Body!)!), j => (string?)j["event"] == "agent.report");
        Assert.Contains("marieke@loopcasts.example", (string?)mail["to"]);
        Assert.DoesNotContain("tom@loopcasts.example", (string?)mail["to"]);   // access off: no mail
        Assert.Contains("(On the board for IT; an offboarding stays Marieke's, in People.)", (string?)mail["text"]);
        Assert.Equal(roles, db.UserRoles.Count());
        Assert.Empty(db.RevokedMcpKeys);

        await runner.RunOnceAsync(Definition, "schedule");   // later the same day
        await runner.RunOnceAsync(Definition, "event " + SecurityAgent.StaffChanged);   // #136: a staff change after that
        Assert.Equal(2, db.Cases.AsNoTracking().Count());   // the offboarding and the day's check, once
        Assert.Single(n8n.Requests, r => r.Body!.Contains("agent.report"));

        // scope: any other action is refused, whatever its code would try
        Assert.Equal(["staff.offboard"], Definition.Actions);
        var ctx = new AgentContext(Definition, "", db, sp.GetRequiredService<Approvals>(), sp.GetRequiredService<TextPolish>(),
            sp.GetRequiredService<McpReader>(), sp.GetRequiredService<N8nNotifier>(), DateTime.UtcNow);
        Assert.Equal("Not one of this agent's allowed actions.", (await ctx.OpenCaseAsync("customer.disable", u["pieter"].Id, "", "test")).Error);
    }

    [Fact]   // criteria 1, 4: all clear; an MCP key's age comes from the key record (fingerprints only)
    public async Task AllClear_AndOldKeys()
    {
        var n8n = new FakeApi(HttpStatusCode.OK, "{}");
        var sp = TestDb.Services(n8n: n8n, config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x" });
        await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(StaffService.Admin));
        await StaffAsync(sp, "marieke@loopcasts.example", StaffService.Admin, DateTime.UtcNow.AddHours(-1));
        var db = sp.GetRequiredService<AppDbContext>();

        Assert.Empty(await FindAsync(db, DateTime.UtcNow));
        var run = (await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "schedule"))!;
        Assert.Contains(AllClear, run.Log);
        Assert.Contains(AllClear, Assert.Single(n8n.Requests).Body!);

        var keys = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Mcp:Clients:agent_finance:Key"] = "finance-key-not-real", ["Mcp:Clients:agent_it:Key"] = "security-key-not-real" }).Build();
        await McpScopes.RecordKeysAsync(db, keys);
        await McpScopes.RecordKeysAsync(db, keys);   // the same keys: no second entry
        var entry = Assert.Single(db.AuditEntries, a => a.Action == McpScopes.KeysAction);
        Assert.DoesNotContain("not-real", entry.Result);   // never the key itself
        db.RevokedMcpKeys.Add(new RevokedMcpKey { Scope = "agent-it", Fingerprint = McpScopes.Fingerprint("security-key-not-real"), At = DateTime.UtcNow, Reason = "offboarding" });
        await db.SaveChangesAsync();

        var later = await FindAsync(db, DateTime.UtcNow.AddDays(100));
        Assert.Contains(later, f => f is { Severity: Severity.Medium } && f.Text == "The MCP key of \"agent-finance\" is 100 days old: time for a new one (docs/mcp.md).");
        Assert.Contains(later, f => f is { Severity: Severity.Low } && f.Text.StartsWith("The MCP key of \"agent-it\" was refused"));

        // #198: a key made on Admin › Connections ages from when it was made; a revoked one no longer counts
        await McpScopes.MakeKeyAsync(db, "Claude Desktop", "content", "marieke@loopcasts.example");
        await McpScopes.MakeKeyAsync(db, "Old n8n", "content", "marieke@loopcasts.example");
        await McpScopes.RevokeKeyAsync(db, db.McpKeys.Single(k => k.Name == "Old n8n").Id, "marieke@loopcasts.example");
        later = await FindAsync(db, DateTime.UtcNow.AddDays(91));
        Assert.Contains(later, f => f is { Severity: Severity.Medium }
            && f.Text == "The MCP key \"Claude Desktop\" (content) is 91 days old: make a new one in Admin › Connections and revoke this one.");
        Assert.DoesNotContain(later, f => f.Text.Contains("Old n8n"));
        Assert.DoesNotContain(await FindAsync(db, DateTime.UtcNow.AddDays(89)), f => f.Text.Contains("Claude Desktop"));
    }

    [Fact]   // criteria 1, 7: rule 6 per person, staff only, at fixed times (30/11/2026 is a Monday, Brussels = UTC+1)
    public void OutsideOfficeHours_PerPerson()
    {
        AuditEntry E(string actor, string utc, string action) =>
            new() { Actor = actor, Action = action, At = DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal) };
        var found = OutsideOfficeHours(
            [
                E("marieke@loopcasts.example", "2026-11-30T21:05:00Z", "staff.roles"),
                E("marieke@loopcasts.example", "2026-11-30T21:40:00Z", "proposal.approved"),
                E("marieke@loopcasts.example", "2026-11-30T10:00:00Z", "agent.run-now"),   // 11:00: office hours
                E("customer", "2026-11-30T22:00:00Z", "ticket.open"),                    // not staff
            ], new HashSet<string> { "marieke@loopcasts.example" }).ToList();

        Assert.Equal("marieke@loopcasts.example: 2 action(s) outside office hours (Mon 30/11 22:05 to Mon 30/11 22:40): staff.roles, proposal.approved.",
            Assert.Single(found).Text);
    }

    [Fact]   // criterion 7: a dry run (demo) proposes and mails nothing
    public async Task DryRun_ProposesAndMailsNothing()
    {
        var (sp, db, n8n, _) = await SeedAsync();

        var run = (await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, AgentRunner.DryRunTrigger, dryRun: true))!;

        Assert.Contains("Dry run, would open a case for IT", run.Log);
        Assert.Contains("(Dry run: a case for IT would be opened.)", run.Log);
        Assert.Contains("Dry run, would mail", run.Log);
        Assert.Empty(db.Proposals);
        Assert.Empty(db.Cases);
        Assert.Empty(n8n.Requests);
        Assert.DoesNotContain(db.AuditEntries, a => a.Action == AgentContext.ReportAction);
    }

    [Theory]   // criterion 1: office hours = Monday to Friday 08:00-18:00 in Brussels (30/11/2026 is a Monday, UTC+1)
    [InlineData("2026-11-30T07:00:00Z", true)]
    [InlineData("2026-11-30T06:59:00Z", false)]
    [InlineData("2026-11-30T16:59:00Z", true)]
    [InlineData("2026-11-30T17:00:00Z", false)]
    [InlineData("2026-11-28T10:00:00Z", false)]   // Saturday
    public void OfficeHours_Brussels(string utc, bool open) =>
        Assert.Equal(open, OfficeHours(DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal)));

    [Fact]   // criterion 1: wrong passwords lock a login (5 in a row); the moment it locks is audit-logged once, without e-mail
    public async Task WrongPasswords_LockAndAuditOnce()
    {
        var sp = TestDb.Services();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        var ann = new IdentityUser { UserName = "ann@example.com", Email = "ann@example.com" };
        await users.CreateAsync(ann, "Right-pass1");
        var db = sp.GetRequiredService<AppDbContext>();
        var signIn = new LoopCastsSignInManager(users, new HttpContextAccessor { HttpContext = new DefaultHttpContext { RequestServices = sp } },
            sp.GetRequiredService<IUserClaimsPrincipalFactory<IdentityUser>>(), Options.Create(new IdentityOptions()),
            NullLogger<SignInManager<IdentityUser>>.Instance, new AuthenticationSchemeProvider(Options.Create(new AuthenticationOptions())),
            new DefaultUserConfirmation<IdentityUser>(), db);

        for (var i = 1; i <= 4; i++) Assert.Equal(SignInResult.Failed, await signIn.PasswordSignInAsync(ann, "wrong", false, lockoutOnFailure: false));
        Assert.True((await signIn.PasswordSignInAsync(ann, "wrong", false, false)).IsLockedOut);
        Assert.True((await signIn.PasswordSignInAsync(ann, "Right-pass1", false, false)).IsLockedOut);   // locked: even the right one waits

        var entry = Assert.Single(db.AuditEntries, a => a.Action == LoopCastsSignInManager.LockoutAction);
        Assert.Equal(ann.Id, entry.Target);
        Assert.DoesNotContain("ann@", entry.Result + entry.Target);
    }
}
