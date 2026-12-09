using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #91 (ADR 0006): the append-only audit log, and agents propose → the right department approves → the site runs it.
public class AuditApprovalsTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private Approvals Approvals => _sp.GetRequiredService<Approvals>();

    private static ClaimsPrincipal Staff(string email, params string[] roles) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, email), .. roles.Select(r => new Claim(ClaimTypes.Role, r))], "test"));

    private static readonly ClaimsPrincipal Pieter = Staff("pieter@loopcasts.example", StaffService.Content);
    private static readonly ClaimsPrincipal Lotte = Staff("lotte@loopcasts.example", StaffService.Support);

    private async Task<Course> Draft(string title = "MCP basics")
    {
        var course = new Course { Title = title, Status = "draft", Videos = [new() { Title = "Intro", Position = 1, DurationSeconds = 300 }] };   // #148: one live lesson
        Db.Courses.Add(course);
        await Db.SaveChangesAsync();
        return course;
    }

    private async Task<Proposal> Propose(Course course) =>
        (await Approvals.ProposeAsync("course.publish", course.Id.ToString(), "", "Has 5 lessons, ready", "agent: Content agent")).Proposal!;

    private List<string> Log() => Db.AuditEntries.AsNoTracking().OrderBy(a => a.Id).Select(a => a.Action).ToList();

    [Fact]   // criterion 1: nothing can change or delete an entry
    public async Task AuditLog_AppendOnly()
    {
        await Audit.WriteAsync(Db, "marieke@loopcasts.example", "staff.roles", "tom@loopcasts.example");
        var entry = await Db.AuditEntries.SingleAsync();

        entry.Result = "nothing happened";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Db.SaveChangesAsync());
        Db.ChangeTracker.Clear();
        Db.AuditEntries.Remove(await Db.AuditEntries.SingleAsync());
        Assert.Throws<InvalidOperationException>(() => Db.SaveChanges());
    }

    [Theory]   // criterion 3: refused when proposed (and the refusal is logged)
    [InlineData("money.refund", "Unknown action")]
    [InlineData("course.publish", "doesn't exist")]
    public async Task Propose_Invalid_Refused(string type, string expected)
    {
        var result = await Approvals.ProposeAsync(type, "999", "", "because", "agent: Finance agent");

        Assert.Contains(expected, result.Error);
        Assert.Empty(Db.Proposals);
        Assert.Equal(["proposal.refused"], Log());
    }

    [Fact]   // criterion 3: department from the catalogue, never from the agent; no duplicate pending proposals
    public async Task Propose_Valid_PendingForContent_NoDuplicate()
    {
        var course = await Draft();

        var first = await Propose(course);
        var again = await Propose(course);

        Assert.Equal((ProposalStatus.Pending, StaffService.Content), (first.Status, first.Department));
        Assert.Equal(first.Id, again.Id);
        Assert.Equal("MCP basics", (await Approvals.NamesAsync([first]))[first.Id]);   // the approver reads a name, not "13"
        Assert.NotNull((await Approvals.ProposeAsync("course.publish", course.Id.ToString(), "", " ", "agent: x")).Error);   // no reason
        Assert.Contains("Too long", (await Approvals.ProposeAsync("course.publish", course.Id.ToString(), "", new string('x', 1001), "agent: x")).Error);
    }

    [Fact]   // review #91: a busy department never pushes another department's proposal out of its inbox
    public async Task Inbox_ShowsMyPending_EvenBehindManyOthers()
    {
        var mine = await Propose(await Draft());
        Db.Proposals.AddRange(Enumerable.Range(1, 210).Select(i => new Proposal
        {
            Type = "course.publish", Target = $"x{i}", Reason = "r", Department = StaffService.Marketing,
            ProposedBy = "agent: test", CreatedAt = DateTime.UtcNow.AddMinutes(i), Status = ProposalStatus.Pending,
        }));
        await Db.SaveChangesAsync();

        Assert.Equal([mine.Id], (await Approvals.ListAsync(Pieter)).Pending.Select(p => p.Id));
    }

    [Fact]   // review #91: an action that was later removed from the catalogue fails instead of crashing
    public async Task Approve_ActionNoLongerInCatalogue_Fails()
    {
        var p = new Proposal { Type = "old.action", Target = "1", Reason = "r", Department = StaffService.Content,
            ProposedBy = "agent: test", CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending };
        Db.Proposals.Add(p);
        await Db.SaveChangesAsync();

        Assert.Contains("no longer", (await Approvals.ApproveAsync(p.Id, Pieter)).Error);
        Assert.Equal(ProposalStatus.Failed, (await Db.Proposals.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]   // review #91: the audit date filter uses Brussels days, like the table
    public void AuditFilter_DayStartsAtMidnightBrussels() =>
        Assert.Equal(new DateTime(2026, 12, 2, 23, 0, 0), Dashboard.StartUtc(new DateOnly(2026, 12, 3)));

    [Fact]   // criteria 4 + 6: only the right department; approve = the site runs it, everything logged
    public async Task Approve_RightDepartment_PublishesCourse()
    {
        var course = await Draft();
        var p = await Propose(course);

        Assert.NotNull((await Approvals.ApproveAsync(p.Id, Lotte)).Error);   // Support: not her inbox
        Assert.Empty((await Approvals.ListAsync(Lotte)).Pending);
        var done = await Approvals.ApproveAsync(p.Id, Pieter);

        Assert.Null(done.Error);
        var saved = await Db.Courses.AsNoTracking().SingleAsync();
        Assert.Equal(("live", true), (saved.Status, saved.EditedInAdmin));
        Assert.Equal(ProposalStatus.Approved, (await Db.Proposals.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(["proposal.created", "proposal.approved", "course.publish"], Log());
    }

    [Fact]   // criterion 5: an approved proposal never runs twice, not even with two clicks at the same moment
    public async Task Approve_Twice_RunsOnce()
    {
        var p = await Propose(await Draft());
        using var other = _sp.CreateScope();   // a second request with its own DbContext
        var otherDb = other.ServiceProvider.GetRequiredService<AppDbContext>();
        await otherDb.Proposals.FindAsync(p.Id);   // it loaded the proposal while it was still pending

        Assert.Null((await Approvals.ApproveAsync(p.Id, Pieter)).Error);
        var late = await other.ServiceProvider.GetRequiredService<Approvals>().ApproveAsync(p.Id, Pieter);

        Assert.Contains("Someone else", late.Error);
        Assert.NotNull((await Approvals.ApproveAsync(p.Id, Pieter)).Error);
        Assert.Single(Db.AuditEntries.Where(a => a.Action == "course.publish"));
    }

    [Fact]   // criterion 3: checked again on approval; if the world changed it fails instead of running
    public async Task Approve_RecheckFails_NothingRuns()
    {
        var course = await Draft();
        var p = await Propose(course);
        course.Status = "retired";   // Pieter retired it by hand in the meantime
        await Db.SaveChangesAsync();

        var result = await Approvals.ApproveAsync(p.Id, Pieter);

        Assert.Contains("already retired", result.Error);
        Assert.Equal("retired", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(ProposalStatus.Failed, (await Db.Proposals.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]   // criterion 5: older than 7 days → expired, can't be approved
    public async Task Proposal_After7Days_Expires()
    {
        var p = await Propose(await Draft());
        p.CreatedAt = DateTime.UtcNow.AddDays(-8);
        await Db.SaveChangesAsync();

        Assert.NotNull((await Approvals.ApproveAsync(p.Id, Pieter)).Error);
        Assert.Equal(ProposalStatus.Expired, (await Db.Proposals.AsNoTracking().SingleAsync()).Status);
        Assert.Equal("draft", (await Db.Courses.AsNoTracking().SingleAsync()).Status);
        Assert.Contains("proposal.expired", Log());
    }

    [Fact]   // criterion 4: reject needs a note; logged
    public async Task Reject_NeedsNote()
    {
        var p = await Propose(await Draft());

        Assert.NotNull((await Approvals.RejectAsync(p.Id, Pieter, "  ")).Error);
        Assert.Null((await Approvals.RejectAsync(p.Id, Pieter, "Lessons 3 and 4 still missing")).Error);

        var saved = await Db.Proposals.AsNoTracking().SingleAsync();
        Assert.Equal((ProposalStatus.Rejected, "Lessons 3 and 4 still missing", "pieter@loopcasts.example"), (saved.Status, saved.Note, saved.DecidedBy));
        Assert.Contains("proposal.rejected", Log());
    }

    [Fact]   // criterion 7: Admin › People actions are in the audit log
    public async Task PeopleActions_AreAudited()
    {
        await AdminSeeder.SeedAsync(_sp, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var staff = _sp.GetRequiredService<StaffService>();
        var tom = (await _sp.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>()
            .FindByEmailAsync("tom@loopcasts.example"))!;
        var marieke = Staff("marieke@loopcasts.example", StaffService.Admin);

        await staff.SetRolesAsync(tom.Id, [StaffService.IT, StaffService.Finance], marieke);
        await staff.SetAccessAsync(tom.Id, false, marieke);

        var entries = await Db.AuditEntries.AsNoTracking().Where(a => a.Actor == "marieke@loopcasts.example").ToListAsync();
        Assert.Equal(["staff.roles", "staff.access-off"], entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal("tom@loopcasts.example", e.Target));
        Assert.Equal(5, Db.AuditEntries.Count(a => a.Action == "staff.invite" && a.Actor == "seed"));
    }
}
