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

/// #100: the Content agent drafts lessons for courses without lessons. #159: as a case for Content (the AI agent writes them).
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

    [Fact]   // criterion 1 + 4, #159: live courses first, at most MaxOpen cases at once, never twice, never publishes
    public async Task Agent_OpensLessonCasesForEmptyCourses()
    {
        var (db, runner, _) = Setup();
        db.Courses.AddRange(
            Enumerable.Range(1, 4).Select(i => new Course { Title = $"Draft {i}", Status = "draft", VideoCount = 3, DurationMinutes = 15 })
            .Concat(Enumerable.Range(1, 3).Select(i => new Course { Title = $"Live {i}", Status = "live", VideoCount = 5 }))
            .Append(new Course { Title = "Retired", Status = "retired" })
            .Append(new Course { Title = "Has lessons", Status = "live", Videos = [new Video { Title = "One", Position = 1, DurationSeconds = 60 }] }));
        await db.SaveChangesAsync();

        var run = await runner.RunOnceAsync(ContentAgent.Definition, "test");

        Task<List<string>> Opened() => db.Cases.AsNoTracking().Where(c => c.About.StartsWith("course.lessons "))
            .Select(c => c.Title).ToListAsync();
        Assert.Equal(["Add draft lessons to an empty course: Live 1", "Add draft lessons to an empty course: Live 2"], (await Opened()).Order());
        Assert.Equal(ContentAgent.MaxOpen, run!.Proposals);
        Assert.Contains("5 more course(s) without lessons", run.Log);
        Assert.Equal(4, await db.Courses.CountAsync(c => c.Status == "draft"));   // nothing published
        Assert.All(await db.Cases.ToListAsync(), c => Assert.Equal((StaffService.Content, CaseStage.WithDepartment), (c.Department, c.Stage)));

        Assert.Equal(0, (await runner.RunOnceAsync(ContentAgent.Definition, "test"))!.Proposals);   // 2 open: no more
        var pieter = Cases.Agent("agent-content")!;
        foreach (var id in await db.Cases.Select(c => c.Id).ToListAsync()) await Cases.CloseAsync(db, pieter, id, "Wrote the lessons.");
        var next = await runner.RunOnceAsync(ContentAgent.Definition, "test");   // the next 2, not the closed ones again
        Assert.Equal(2, next!.Proposals);
        Assert.Equal(4, (await Opened()).Distinct().Count());
    }

    [Fact]   // #159: the case carries the outline as a suggestion for the Content agent; a course filled meanwhile gets none
    public async Task Case_CarriesTheOutline_FilledCourseGetsNone()
    {
        var (db, runner, _) = Setup();
        var course = new Course { Title = "Agents 101", Status = "live", Level = CourseLevel.Beginner, VideoCount = 6, DurationMinutes = 30 };
        var filled = new Course { Title = "Filled", Status = "draft", Videos = [new Video { Title = "By hand", Position = 1, DurationSeconds = 120 }] };
        db.Courses.AddRange(course, filled);
        await db.SaveChangesAsync();

        await runner.RunOnceAsync(ContentAgent.Definition, "test");

        var c = await db.Cases.AsNoTracking().Include(c => c.Events).SingleAsync(c => c.About.StartsWith("course.lessons "));
        Assert.Equal($"course.lessons {course.Id}", c.About);
        Assert.Contains(db.Cases, x => x.About == $"course.publish {filled.Id}");   // its lessons are live: publish?
        Assert.All(ContentAgent.Outline(course), l => Assert.Contains(l.Title, c.Events.Single().Text));
        Assert.Empty(db.Proposals);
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
        Assert.Contains("Dry run, would open a case for Content", run.Log);
        Assert.Contains("[Welcome to Empty (6:00); Recap and next steps (6:00)]", run.Log);   // the lessons it would propose
        Assert.StartsWith(AgentRunner.DryRunTrigger, run.Trigger);
        Assert.Contains(db.AuditEntries, a => a.Action == "agent.dry-run");
        Assert.Empty(db.Cases);
        Assert.Equal(1, (await runner.RunOnceAsync(ContentAgent.Definition, "schedule"))!.Proposals);   // the real run opens the case
    }

    [Theory]   // criterion 2: the site's check refuses what doesn't fit the lesson rules
    [InlineData("[]", "Propose 1 to")]
    [InlineData("not json", "Propose 1 to")]
    [InlineData("""[{"Title":"","Duration":"5:00","Chapters":""}]""", "Lesson 1: Give the lesson a title.")]
    [InlineData("""[{"Title":"A","Duration":"5:00","Chapters":"6:00 Too late"}]""", "Lesson 1:")]
    public void CheckDrafts_RefusesBadLessons(string json, string problem) =>
        Assert.StartsWith(problem, CheckDrafts(new Course { Title = "x" }, ParseDrafts(json)));
}
