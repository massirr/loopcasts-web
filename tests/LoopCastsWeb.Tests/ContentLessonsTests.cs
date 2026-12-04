using System.Security.Claims;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LoopCastsWeb.Services.CourseCatalogue;

namespace LoopCastsWeb.Tests;

/// #100: the Content agent drafts lessons for courses without lessons; Pieter approves per course.
public class ContentLessonsTests
{
    private static readonly ClaimsPrincipal Pieter = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "pieter@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Content)], "test"));

    private static (AppDbContext Db, AgentRunner Runner, Approvals Approvals) Setup()
    {
        var sp = TestDb.Services();
        return (sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<AgentRunner>(), sp.GetRequiredService<Approvals>());
    }

    [Fact]   // criterion 1 + 3 + 5: the catalogue's count and length, valid lessons, fits in a proposal
    public void Outline_FollowsTheCatalogue()
    {
        var course = new Course { Title = "n8n for beginners", Level = CourseLevel.Beginner, VideoCount = 8, DurationMinutes = 40 };
        var lessons = ContentAgent.Outline(course);

        Assert.Equal(8, lessons.Count);
        Assert.Equal(40 * 60, lessons.Sum(l => ParseDuration(l.Duration)!.Value));
        Assert.Equal(("Welcome to n8n for beginners", "Recap and next steps"), (lessons[0].Title, lessons[^1].Title));
        Assert.Null(CheckDrafts(new Course { Title = "x", Status = "live" }, lessons));

        var unknown = ContentAgent.Outline(new Course { Title = "New", Level = CourseLevel.Advanced });
        Assert.Equal((4, 24 * 60), (unknown.Count, unknown.Sum(l => ParseDuration(l.Duration)!.Value)));

        var huge = ContentAgent.Outline(new Course { Title = new string('x', 120), Level = CourseLevel.Intermediate, VideoCount = 60, DurationMinutes = 600 });
        Assert.Equal(MaxDrafts, huge.Count);
        Assert.Contains(huge, l => l.Title.EndsWith("(part 2)"));
        Assert.Null(CheckDrafts(new Course { Title = "x" }, huge));
        Assert.True(JsonSerializer.Serialize(huge).Length < 4000);   // Approvals' payload limit
    }

    [Fact]   // criterion 1 + 4: live courses first, at most PerRun a day, never twice, never publishes
    public async Task Agent_ProposesLessonsForEmptyCourses()
    {
        var (db, runner, _) = Setup();
        db.Courses.AddRange(
            Enumerable.Range(1, 4).Select(i => new Course { Title = $"Draft {i}", Status = "draft", VideoCount = 3, DurationMinutes = 15 })
            .Concat(Enumerable.Range(1, 3).Select(i => new Course { Title = $"Live {i}", Status = "live", VideoCount = 5 }))
            .Append(new Course { Title = "Retired", Status = "retired" })
            .Append(new Course { Title = "Has lessons", Status = "live", Videos = [new Video { Title = "One", Position = 1, DurationSeconds = 60 }] }));
        await db.SaveChangesAsync();

        var run = await runner.RunOnceAsync(ContentAgent.Definition, "test");

        var proposed = await db.Proposals.AsNoTracking().Where(p => p.Type == "course.lessons")
            .Join(db.Courses, p => p.Target, c => c.Id.ToString(), (p, c) => c.Title).ToListAsync();
        Assert.Equal(["Draft 1", "Draft 2", "Live 1", "Live 2", "Live 3"], proposed.Order());   // 3 live + the 2 oldest drafts
        Assert.Equal(ContentAgent.PerRun, run!.Proposals);
        Assert.Contains("2 more course(s) without lessons", run.Log);
        Assert.All(await db.Courses.AsNoTracking().ToListAsync(), c => Assert.Contains(c.Status, new[] { "draft", "live", "retired" }));
        Assert.Equal(4, await db.Courses.CountAsync(c => c.Status == "draft"));   // nothing published

        foreach (var p in db.Proposals) p.CreatedAt = p.CreatedAt.AddDays(-1);   // next morning: the day's cap (#136) starts again
        await db.SaveChangesAsync();
        var next = await runner.RunOnceAsync(ContentAgent.Definition, "test");   // the other 2, not the 5 again
        Assert.Equal(2, next!.Proposals);
    }

    [Fact]   // criterion 2 + 3: approved = exactly those lessons, "being generated", totals follow; re-checked at approval
    public async Task Approve_AddsExactlyTheProposedLessons_Once()
    {
        var (db, runner, approvals) = Setup();
        var course = new Course { Title = "Agents 101", Status = "live", Level = CourseLevel.Beginner, VideoCount = 6, DurationMinutes = 30 };
        var other = new Course { Title = "Filled meanwhile", Status = "draft", VideoCount = 2 };
        db.Courses.AddRange(course, other);
        await db.SaveChangesAsync();
        await runner.RunOnceAsync(ContentAgent.Definition, "test");
        var proposal = await db.Proposals.AsNoTracking().SingleAsync(p => p.Target == course.Id.ToString());
        Assert.Equal(6, Approvals.Catalogue["course.lessons"].Details!(proposal).Count);   // Pieter sees every lesson

        Assert.Null((await approvals.ApproveAsync(proposal.Id, Pieter)).Error);

        var saved = await db.Courses.AsNoTracking().Include(c => c.Videos).SingleAsync(c => c.Id == course.Id);
        Assert.Equal(ContentAgent.Outline(course).Select(l => l.Title), saved.Videos.OrderBy(v => v.Position).Select(v => v.Title));
        Assert.All(saved.Videos, v => Assert.Equal(VideoStatus.BeingGenerated, v.Status));
        Assert.Equal((6, 30, "live"), (saved.VideoCount, saved.DurationMinutes, saved.Status));
        Assert.NotNull((await approvals.ApproveAsync(proposal.Id, Pieter)).Error);   // twice: nothing more
        Assert.Equal(6, await db.Videos.CountAsync(v => v.CourseId == course.Id));

        // Pieter added a lesson by hand before approving: the site re-checks and adds nothing
        var late = await db.Proposals.AsNoTracking().SingleAsync(p => p.Target == other.Id.ToString());
        db.Videos.Add(new Video { CourseId = other.Id, Title = "By hand", Position = 1, DurationSeconds = 120 });
        await db.SaveChangesAsync();
        Assert.Contains("has lessons already", (await approvals.ApproveAsync(late.Id, Pieter)).Error);
        Assert.Equal(1, await db.Videos.CountAsync(v => v.CourseId == other.Id));
    }

    [Fact]   // criterion 1 (demo): a dry run runs the agent but proposes nothing; the log says what it would do
    public async Task DryRun_ProposesNothing()
    {
        var (db, runner, _) = Setup();
        db.Courses.Add(new Course { Title = "Empty", Status = "live", VideoCount = 2 });
        await db.SaveChangesAsync();

        var result = await runner.RunNowAsync(db, "content", Pieter, dryRun: true);

        Assert.StartsWith("Dry run: 1 handled", result.Done);
        Assert.Empty(db.Proposals);
        var run = await db.AgentRuns.AsNoTracking().SingleAsync();
        Assert.Contains("Dry run, would propose course.lessons", run.Log);
        Assert.Contains("[Welcome to Empty (6:00); Recap and next steps (6:00)]", run.Log);   // the lessons it would propose
        Assert.StartsWith(AgentRunner.DryRunTrigger, run.Trigger);
        Assert.Contains(db.AuditEntries, a => a.Action == "agent.dry-run");
        Assert.Equal(1, (await runner.RunOnceAsync(ContentAgent.Definition, "schedule"))!.Proposals);   // the real run still proposes
    }

    [Theory]   // criterion 2: the site's check refuses what doesn't fit the lesson rules
    [InlineData("[]", "Propose 1 to")]
    [InlineData("not json", "Propose 1 to")]
    [InlineData("""[{"Title":"","Duration":"5:00","Chapters":""}]""", "Lesson 1: Give the lesson a title.")]
    [InlineData("""[{"Title":"A","Duration":"5:00","Chapters":"6:00 Too late"}]""", "Lesson 1:")]
    public void CheckDrafts_RefusesBadLessons(string json, string problem) =>
        Assert.StartsWith(problem, CheckDrafts(new Course { Title = "x" }, ParseDrafts(json)));
}
