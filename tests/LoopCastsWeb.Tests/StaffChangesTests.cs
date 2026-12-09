using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #95: an employee leaves or joins with one action; the site does its part at once, n8n reports its part, one report.
public class StaffChangesTests
{
    private readonly FakeApi _n8n = new(HttpStatusCode.OK, "{}");
    private readonly ServiceProvider _sp;

    public StaffChangesTests() => _sp = Services(_n8n);

    private static ServiceProvider Services(FakeApi n8n) => TestDb.Services(n8n: n8n, config: new()
    {
        ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x",
        ["N8n:Secret"] = "n8n-secret-not-real",
        ["App:BaseUrl"] = "https://site.test",
        ["Mcp:Clients:security:Key"] = "security-key-not-real",
        ["Mcp:Clients:finance:Key"] = "finance-key-not-real",
    });

    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private StaffChanges Changes => _sp.GetRequiredService<StaffChanges>();
    private UserManager<IdentityUser> Users => _sp.GetRequiredService<UserManager<IdentityUser>>();

    private static ClaimsPrincipal As(IdentityUser user, string role) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.Email!), new Claim(ClaimTypes.Role, role)], "test"));

    /// Marieke (the only Admin) and Tom (IT), invited the #90 way.
    private async Task<(IdentityUser Marieke, IdentityUser Tom)> Team(IServiceProvider? sp = null)
    {
        sp ??= _sp;
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in StaffService.Roles) await roles.CreateAsync(new IdentityRole(role));
        var staff = sp.GetRequiredService<StaffService>();
        await staff.InviteAsync("Marieke De Smet", "marieke@loopcasts.example", [StaffService.Admin], "seed");
        await staff.InviteAsync("Tom Verhaeghe", "tom@loopcasts.example", [StaffService.IT], "seed");
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        return ((await users.FindByEmailAsync("marieke@loopcasts.example"))!, (await users.FindByEmailAsync("tom@loopcasts.example"))!);
    }

    private StaffChange Report(int id) => Db.StaffChanges.AsNoTracking().Include(c => c.Steps).Single(c => c.Id == id);

    private static StaffChangeStep Step(StaffChange c, string system) => c.Steps.Single(s => s.System == system);

    [Fact]   // criteria 1 + 3: login off, roles gone, sessions end, the keys IT knew refused; the Azure line says why
    public async Task Offboard_SiteDoesItsPartAtOnce()
    {
        var (marieke, tom) = await Team();
        var stamp = tom.SecurityStamp;

        var result = await Changes.OffboardAsync(tom.Id, As(marieke, StaffService.Admin));

        Assert.Null(result.Error);
        Db.ChangeTracker.Clear();
        var after = (await Users.FindByIdAsync(tom.Id))!;
        Assert.Equal(DateTimeOffset.MaxValue, after.LockoutEnd);
        Assert.NotEqual(stamp, after.SecurityStamp);
        Assert.Empty(await Users.GetRolesAsync(after));   // the login itself stays (switched off) for the audit history

        var revoked = Db.RevokedMcpKeys.AsNoTracking().ToList();
        Assert.Equal([("security", McpScopes.Fingerprint("security-key-not-real"))], revoked.Select(k => (k.Scope, k.Fingerprint)));

        var report = Report(result.ChangeId!.Value);
        Assert.Equal(["Site login", "Departments", "MCP keys", "Azure", "n8n"], report.Steps.OrderBy(s => s.Position).Select(s => s.System));
        Assert.Equal(("Tom Verhaeghe", StaffChange.Offboard, "marieke@loopcasts.example"), (report.Name, report.Kind, report.By));
        Assert.Contains("Refused from now on: security", Step(report, "MCP keys").Detail);
        Assert.Contains("not Entra ID", Step(report, "Azure").Detail);
        Assert.Equal(StepStatus.Manual, Step(report, "n8n").Status);   // waiting for n8n's own report
        Assert.Contains(_n8n.Requests, r => r.Body!.Contains("staff.offboarded") && r.Body.Contains("tom@loopcasts.example")
            && r.Body.Contains($"\"id\":{report.Id}"));
        Assert.Contains(Db.AuditEntries.AsNoTracking().ToList(), a => a is { Action: "staff.offboard", Actor: "marieke@loopcasts.example" } && a.Target == tom.Id);
        Assert.NotEmpty(StaffChanges.Leftovers[StaffChange.Offboard]);   // criterion 4: the report lists the hand work
    }

    [Fact]   // criterion 1: never yourself, never the last Admin, never a customer
    public async Task Offboard_Refused()
    {
        var (marieke, tom) = await Team();
        var ann = await _sp.GetRequiredService<MemberService>().EnsureMemberAsync("ann@example.com");

        Assert.Equal("You can't offboard yourself.", (await Changes.OffboardAsync(marieke.Id, As(marieke, StaffService.Admin))).Error);
        Assert.Equal("LoopCasts needs at least one Admin.", (await Changes.OffboardAsync(marieke.Id, As(tom, StaffService.Admin))).Error);
        Assert.NotNull((await Changes.OffboardAsync(ann.Id, As(marieke, StaffService.Admin))).Error);
        Assert.Empty(Db.StaffChanges);
    }

    [Fact]   // criterion 2: n8n down = the site's part still happens, the n8n line fails and says to do it by hand
    public async Task Offboard_N8nDown_ManualLine()
    {
        var sp = Services(new FakeApi(HttpStatusCode.InternalServerError, "{}"));
        var (marieke, tom) = await Team(sp);

        var result = await sp.GetRequiredService<StaffChanges>().OffboardAsync(tom.Id, As(marieke, StaffService.Admin));

        var db = sp.GetRequiredService<AppDbContext>();
        var n8n = db.StaffChanges.Include(c => c.Steps).Single().Steps.Single(s => s.System == "n8n");
        Assert.Null(result.Error);
        Assert.Equal(StepStatus.Failed, n8n.Status);   // #143: failed with what to do, never silent
        Assert.StartsWith("n8n didn't answer", n8n.Detail);
    }

    [Fact]   // criterion 2: n8n reports back with the shared secret; only existing lines, only known statuses
    public async Task N8nReportsItsStep()
    {
        var (marieke, tom) = await Team();
        var id = (await Changes.OffboardAsync(tom.Id, As(marieke, StaffService.Admin))).ChangeId!.Value;
        var config = _sp.GetRequiredService<IConfiguration>();
        async Task<int?> Post(string secret, AutomationApi.StepRequest body)
        {
            var http = new DefaultHttpContext();
            http.Request.Headers[AutomationApi.SecretHeader] = secret;
            return ((IStatusCodeHttpResult)await AutomationApi.StaffStep(http.Request, config, Db, id, body)).StatusCode;
        }

        Assert.Equal(401, await Post("wrong", new("n8n", "done", "n8n user removed")));
        Assert.Equal(404, await Post("n8n-secret-not-real", new("Bank", "done", "x")));   // n8n can't add lines
        Assert.Equal(404, await Post("n8n-secret-not-real", new("Site login", "done", "x")));   // nor overwrite the site's own lines
        Assert.Equal(400, await Post("n8n-secret-not-real", new("n8n", "great", "x")));
        Assert.Equal(204, await Post("n8n-secret-not-real", new("n8n", "done", "n8n user tom@loopcasts.example removed")));

        Db.ChangeTracker.Clear();
        Assert.Equal((StepStatus.Done, "n8n user tom@loopcasts.example removed"), (Step(Report(id), "n8n").Status, Step(Report(id), "n8n").Detail));
        Assert.Contains(Db.AuditEntries.AsNoTracking().ToList(), a => a is { Actor: "n8n", Action: "staff.offboard-step" });
    }

    [Fact]   // criterion 5: onboard = login + department + set-password link + n8n invite, same report
    public async Task Onboard_SameReport()
    {
        var (marieke, _) = await Team();

        var result = await Changes.OnboardAsync("Nina Peeters", "nina@loopcasts.example", [StaffService.Content], As(marieke, StaffService.Admin));

        Assert.Null(result.Error);
        Assert.NotNull(result.SetupCode);
        var report = Report(result.ChangeId!.Value);
        Assert.Equal((StaffChange.Onboard, "Nina Peeters"), (report.Kind, report.Name));
        Assert.Equal("Added: Content.", Step(report, "Departments").Detail);
        Assert.Equal(StepStatus.Manual, Step(report, "Set-password link").Status);   // Marieke sends it
        Assert.Contains(_n8n.Requests, r => r.Body!.Contains("staff.onboarded") && r.Body.Contains("nina@loopcasts.example"));
        Assert.NotNull((await Changes.OnboardAsync("Nina Peeters", "nina@loopcasts.example", [StaffService.Content], As(marieke, StaffService.Admin))).Error);
    }

    [Fact]   // criterion 5: a colleague who comes back gets a working login again (the MCP keys stay refused: rotate them)
    public async Task Onboard_AfterOffboard_LoginOnAgain()
    {
        var (marieke, tom) = await Team();
        await Changes.OffboardAsync(tom.Id, As(marieke, StaffService.Admin));

        var result = await Changes.OnboardAsync("Tom Verhaeghe", "tom@loopcasts.example", [StaffService.IT], As(marieke, StaffService.Admin));

        Db.ChangeTracker.Clear();
        var after = (await Users.FindByIdAsync(tom.Id))!;
        Assert.Null(after.LockoutEnd);
        Assert.Equal([StaffService.IT], await Users.GetRolesAsync(after));
        Assert.Equal("Switched on again (they worked here before).", Step(Report(result.ChangeId!.Value), "Site login").Detail);
        Assert.NotNull(result.SetupCode);   // Tom never chose a password: a new link, not "already chose one"
        Assert.Equal(StepStatus.Manual, Step(Report(result.ChangeId!.Value), "Set-password link").Status);
        Assert.Single(Db.RevokedMcpKeys);
    }

    [Fact]   // criterion 6: the security client proposes, only an Admin decides; it runs once with one n8n event
    public async Task Offboard_AsProposal_OnlyAdminApproves()
    {
        var (marieke, tom) = await Team();
        await _sp.GetRequiredService<MemberService>().EnsureMemberAsync("ann@example.com");
        var approvals = _sp.GetRequiredService<Approvals>();
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = McpScopes.Principal("security") } };

        Assert.StartsWith("Not proposed", await McpTools.ProposeOffboardStaff(approvals, Users, http, "ann@example.com", "x"));   // a customer
        Assert.Contains("Admin", await McpTools.ProposeOffboardStaff(approvals, Users, http, "tom@loopcasts.example", "Last day was Friday"));

        var proposal = Db.Proposals.Single();
        Assert.Equal((tom.Id, StaffService.Admin, "mcp: security"), (proposal.Target, proposal.Department, proposal.ProposedBy));
        Assert.False(Approvals.MayDecide(As(tom, StaffService.IT), proposal));
        Assert.Equal("Someone else decides a proposal about you.", (await approvals.ApproveAsync(proposal.Id, As(tom, StaffService.Admin))).Error);
        Assert.Equal(ProposalStatus.Pending, (await Db.Proposals.AsNoTracking().SingleAsync()).Status);   // even an Admin: it waits for another
        Assert.Null((await approvals.ApproveAsync(proposal.Id, As(marieke, StaffService.Admin))).Error);

        Db.ChangeTracker.Clear();
        Assert.Empty(await Users.GetRolesAsync((await Users.FindByIdAsync(tom.Id))!));
        Assert.Equal($"proposal {proposal.Id}", Db.StaffChanges.Single().By);
        Assert.Single(_n8n.Requests, r => r.Body!.Contains("staff.offboarded"));
        Assert.NotNull((await approvals.ApproveAsync(proposal.Id, As(marieke, StaffService.Admin))).Error);   // runs once
    }

    [Fact]   // criterion 1: offboarding and its reports are Admin only (no department may open them)
    public void PeopleAndReports_AdminOnly()
    {
        Assert.Equal([StaffService.Admin], StaffService.RolesFor("/Admin/People"));
        Assert.Equal([StaffService.Admin], StaffService.RolesFor("/Admin/StaffChange"));
    }

    [Fact]   // criterion 1: which MCP keys a department could know
    public void ScopesKnownTo_PerDepartment()
    {
        Assert.Equal(McpScopes.Tools.Keys.Order(), McpScopes.Department.Keys.Order());   // every client has a department
        Assert.Equal(["coder", "security"], McpScopes.ScopesKnownTo([StaffService.IT]).Order());
        Assert.Equal(McpScopes.Tools.Keys.Order(), McpScopes.ScopesKnownTo([StaffService.Admin]).Order());
    }

    [Fact]   // #143 criterion 3: the event names the site that sent it, so n8n reports back there (laptop or live)
    public async Task Offboard_EventNamesItsSite()
    {
        var (marieke, tom) = await Team();

        await Changes.OffboardAsync(tom.Id, As(marieke, StaffService.Admin));

        Assert.Contains(_n8n.Requests, r => r.Body!.Contains("staff.offboarded") && r.Body.Contains("\"site\":\"https://site.test\""));
    }

    [Fact]   // #143 criterion 2: no report within a minute = failed with what to do; a late report still wins
    public async Task N8nSilent_FailedAfterAMinute_LateReportWins()
    {
        var (marieke, tom) = await Team();
        var id = (await Changes.OffboardAsync(tom.Id, As(marieke, StaffService.Admin))).ChangeId!.Value;
        var sent = Step(Report(id), "n8n").At;

        await StaffChanges.SettleLateAsync(Db, sent.AddSeconds(59));
        Assert.Equal(StepStatus.Manual, Step(Report(id), "n8n").Status);   // still waiting
        await StaffChanges.SettleLateAsync(Db, sent.Add(StaffChanges.ReportWithin).AddSeconds(1));
        var late = Step(Report(id), "n8n");
        Assert.Equal(StepStatus.Failed, late.Status);
        Assert.Contains("n8n didn't report back", late.Detail);
        Assert.Contains("remove their user", late.Detail);

        Assert.Null(await StaffChanges.ReportStepAsync(Db, id, "n8n", "done", "Not found in n8n: nothing to remove."));
        Db.ChangeTracker.Clear();
        Assert.Equal(StepStatus.Done, Step(Report(id), "n8n").Status);
    }

    [Fact]   // #143: the approved proposal wakes the security agent too (the #136 leftover)
    public void Offboard_AsProposal_RaisesStaffChanged()
    {
        var source = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Services/Approvals.cs"));
        Assert.Contains("Raise(SecurityAgent.StaffChanged)", source[source.IndexOf("AfterOffboardAsync")..]);
    }

    [Fact]   // #143 criterion 3: the workflow reports to the sending site, but only to a known address
    public void Workflow_ReportsToTheSendingSite_OnlyKnownAddresses()
    {
        var json = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "n8n/workflows/staff-changes.json"));
        Assert.Contains("{{ $json.site }}/api/automation/staff-changes/", json);
        Assert.DoesNotContain("$env.LOOPCASTS_SITE_URL }}/api/automation/staff-changes", json);
        Assert.Contains("http://host.docker.internal:5180", json);   // the laptop's site, as n8n in Docker sees it
        Assert.Contains("known.includes(", json);                     // anything else falls back to LOOPCASTS_SITE_URL
        var code = System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("nodes").EnumerateArray()
            .Where(n => n.GetProperty("name").GetString()!.EndsWith(" result"))
            .Select(n => n.GetProperty("parameters").GetProperty("jsCode").GetString()!).ToList();
        string Allowlist(string js) => js[js.IndexOf("// #143")..js.IndexOf("return [")];
        Assert.Equal(2, code.Count);
        Assert.Equal(Allowlist(code[0]), Allowlist(code[1]));        // offboard and onboard report the same way
    }
}
