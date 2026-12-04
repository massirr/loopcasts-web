using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #138: after a person approves an outline, the content agent writes its lessons itself, one a run (a minute), and
/// sets them live; publishing a draft still asks. Koze: "I don't want to do anything."
public class AgentWritesLessonsTests
{
    private readonly ServiceProvider _sp = TestDb.Services();
    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private AgentRunner Runner => _sp.GetRequiredService<AgentRunner>();
    private static readonly ClaimsPrincipal Pieter = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "pieter@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Content)], "test"));
    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    /// Empty courses → the agent proposes outlines → Pieter approves them all (the real path, as on the site).
    private async Task<Course[]> ApprovedAsync(params Course[] courses)
    {
        Db.Courses.AddRange(courses);
        await Db.SaveChangesAsync();
        await Runner.RunOnceAsync(ContentAgent.Definition, "run now: pieter@loopcasts.example");
        foreach (var p in await Db.Proposals.AsNoTracking().Where(p => p.Type == "course.lessons" && p.Status == ProposalStatus.Pending).ToListAsync())
            Assert.Null((await _sp.GetRequiredService<Approvals>().ApproveAsync(p.Id, Pieter)).Error);
        return courses;
    }

    private Task<List<Video>> LessonsAsync(Course c) =>
        Db.Videos.AsNoTracking().Where(v => v.CourseId == c.Id).OrderBy(v => v.Position).ToListAsync();

    [Fact]   // criteria 1 + 3: a lesson a run, live courses first, text + live; the last lesson of a draft → "publish?"
    public async Task ApprovedOutline_WrittenALessonARun_ThenTheDraftAsksToPublish()
    {
        var (draft, live) = (new Course { Title = "Webhooks", Status = "draft", VideoCount = 3, DurationMinutes = 15 },
            new Course { Title = "Agents 101", Status = "live", VideoCount = 2, DurationMinutes = 10 });
        await ApprovedAsync(draft, live);
        var byHand = new Course { Title = "Recorded", Status = "draft", Videos =
            [new Video { Title = "Filmed by Pieter", Position = 1, DurationSeconds = 60, Status = VideoStatus.BeingGenerated }] };
        Db.Courses.Add(byHand);
        Db.Videos.Add(new Video { CourseId = live.Id, Title = "Added by hand", Position = 3, DurationSeconds = 60, Status = VideoStatus.BeingGenerated });
        await Db.SaveChangesAsync();   // inside an approved course, but not from its outline (reviewer #138)

        var first = (await Runner.RunOnceAsync(ContentAgent.Definition, AgentRunner.WorkTrigger))!;
        Assert.Contains("Wrote lesson 1 \"Welcome to Agents 101\" of \"Agents 101\": live. 1 more to write.", first.Log);
        var written = (await LessonsAsync(live))[0];
        Assert.Equal((VideoStatus.Live, ContentAgent.Script(live, written)), (written.Status, written.Text));
        Assert.Equal(VideoStatus.BeingGenerated, (await LessonsAsync(draft))[0].Status);   // one a run, live first

        var runs = 1;
        while (await ContentAgent.ToWrite(Db).AnyAsync() && runs++ < 10)
            await Runner.RunOnceAsync(ContentAgent.Definition, AgentRunner.WorkTrigger);
        Assert.Equal(5, runs);   // 2 + 3 lessons, then nothing left
        Assert.All((await LessonsAsync(draft)).Concat(await LessonsAsync(live)).Where(v => v.FromOutline), v => Assert.Equal(VideoStatus.Live, v.Status));
        Assert.Equal(VideoStatus.BeingGenerated, (await LessonsAsync(byHand))[0].Status);   // a person's lesson: Mark live
        Assert.Equal((VideoStatus.BeingGenerated, ""), ((await LessonsAsync(live))[2].Status, (await LessonsAsync(live))[2].Text));
        var rerecord = await Db.Videos.SingleAsync(v => v.CourseId == live.Id && v.Position == 1);
        rerecord.Status = VideoStatus.BeingGenerated;   // Pieter re-records it: his text stays, the agent stays away
        await Db.SaveChangesAsync();
        Assert.False(await ContentAgent.ToWrite(Db).AnyAsync());
        Assert.Equal(5, await Db.AuditEntries.CountAsync(a => a.Action == "lesson.written"));

        var publish = await Db.Proposals.AsNoTracking().SingleAsync(p => p.Type == "course.publish");   // same run as the last lesson
        Assert.Equal((draft.Id.ToString(), ProposalStatus.Pending), (publish.Target, publish.Status));
        Assert.Equal("draft", (await Db.Courses.AsNoTracking().SingleAsync(c => c.Id == draft.Id)).Status);   // never itself
    }

    [Fact]   // criteria 1 + 5: the runner comes back while work waits (not after); a dry run or a paused agent writes nothing
    public async Task Runner_WritesWhileWorkWaits_NotInADryRunOrPaused()
    {
        var course = (await ApprovedAsync(new Course { Title = "Retries", Status = "live", VideoCount = 2, DurationMinutes = 10 })).Single();
        Assert.Contains("every minute while work waits", ContentAgent.Definition.Trigger.ToString());

        var dry = (await Runner.RunOnceAsync(ContentAgent.Definition, AgentRunner.DryRunTrigger, dryRun: true))!;
        Assert.Contains("Dry run, would write lesson 1", dry.Log);
        Assert.Null((await Runner.SetPausedAsync(Db, "content", true, Pieter)).Error);
        await Runner.RunDueAsync([ContentAgent.Definition], DateTime.UtcNow);
        Assert.All(await LessonsAsync(course), v => Assert.Equal((VideoStatus.BeingGenerated, ""), (v.Status, v.Text)));

        Assert.Null((await Runner.SetPausedAsync(Db, "content", false, Pieter)).Error);
        await Runner.RunDueAsync([ContentAgent.Definition], DateTime.UtcNow);   // the morning run (first today) writes one
        await Runner.RunDueAsync([ContentAgent.Definition], DateTime.UtcNow);   // a minute later: work waits
        Assert.Equal(AgentRunner.WorkTrigger, (await Db.AgentRuns.AsNoTracking().OrderBy(r => r.Id).LastAsync()).Trigger);
        Assert.All(await LessonsAsync(course), v => Assert.Equal(VideoStatus.Live, v.Status));
        var runs = await Db.AgentRuns.CountAsync();
        await Runner.RunDueAsync([ContentAgent.Definition], DateTime.UtcNow);   // nothing left: no run
        Assert.Equal(runs, await Db.AgentRuns.CountAsync());
    }

    [Fact]   // criterion 1: the text follows the outline: welcome, a topic (and its part 2), recap; the chapters' parts
    public void Script_FollowsTheOutline()
    {
        var course = new Course { Title = "n8n basics", Level = CourseLevel.Intermediate, VideoCount = 12 };
        CourseCatalogue.AddDrafts(course, ContentAgent.Outline(course));
        string Text(int position) => ContentAgent.Script(course, course.Videos.Single(v => v.Position == position));

        Assert.Equal(["Introduction", "Show and tell", "Try it yourself", "Remember"], Text(2).Split("\n\n").Select(p => p.Split('\n')[0]));
        Assert.Contains("what n8n basics is about, how the 12 lessons build on each other", Text(1));
        Assert.Contains("This lesson covers drawing the workflow first", Text(2));   // "Planning the workflow"
        Assert.Contains("stop at each choice", Text(2));                              // intermediate
        var part2 = course.Videos.Single(v => v.Title == "Planning the workflow (part 2)");
        Assert.Contains("This part goes one step further", ContentAgent.Script(course, part2));
        Assert.Contains("what you built in n8n basics", Text(12));
        Assert.DoesNotContain(course.Videos, v => ContentAgent.Script(course, v).Contains(", step by step."));   // every topic has its own lines
    }

    [Fact]   // criteria 2 + 4 + 5: Office: the course being written = "Agent working" (not when paused), the queue = To do, a written draft waits; the page shows the text
    public async Task Office_CourseBeingWritten_IsAgentWorking()
    {
        var (a, b) = (new Course { Title = "First", Status = "live", VideoCount = 2, DurationMinutes = 10 },
            new Course { Title = "Second", Status = "live", VideoCount = 3, DurationMinutes = 15 });
        await ApprovedAsync(a, b);
        await Runner.RunOnceAsync(ContentAgent.Definition, AgentRunner.WorkTrigger);

        var view = await _sp.GetRequiredService<Office>().LoadAsync(Marieke, DateTime.UtcNow);
        var cards = view.Lanes.Single(l => l.Key == "content").Cards.ToDictionary(c => c.Key);
        Assert.Equal(("working", "1 of 2 lessons written"), (cards[$"course:{a.Id}"].Column, cards[$"course:{a.Id}"].Detail));
        Assert.Equal(("todo", "0 of 3 lessons written"), (cards[$"course:{b.Id}"].Column, cards[$"course:{b.Id}"].Detail));

        Assert.Null((await Runner.SetPausedAsync(Db, "content", true, Pieter)).Error);
        cards = (await _sp.GetRequiredService<Office>().LoadAsync(Marieke, DateTime.UtcNow)).Lanes.Single(l => l.Key == "content").Cards.ToDictionary(c => c.Key);
        Assert.Equal("todo", cards[$"course:{a.Id}"].Column);   // paused: nobody is working on it
        Assert.Null((await Runner.SetPausedAsync(Db, "content", false, Pieter)).Error);

        var draft = (await ApprovedAsync(new Course { Title = "Draft", Status = "draft", VideoCount = 1, DurationMinutes = 5 })).Single();
        while (await ContentAgent.ToWrite(Db).AnyAsync()) await Runner.RunOnceAsync(ContentAgent.Definition, AgentRunner.WorkTrigger);
        cards = (await _sp.GetRequiredService<Office>().LoadAsync(Marieke, DateTime.UtcNow)).Lanes.Single(l => l.Key == "content").Cards.ToDictionary(c => c.Key);
        Assert.Equal("waiting", cards[$"course:{draft.Id}"].Column);   // its "publish?" waits for a person

        var page = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Lesson.cshtml"));
        Assert.Contains("Model.Lesson.Text.Split(\"\\n\\n\")", page);
    }
}
