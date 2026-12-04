using System.Text.Json;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;
using static LoopCastsWeb.Services.CourseCatalogue;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: the first agent, for Pieter (Content). Every morning it looks for draft courses whose lessons are all live
/// and proposes to publish them (#91: Pieter or Marieke approves in Admin › Approvals). It never publishes itself.
/// #100: it also proposes a lesson outline for courses without lessons (template from the catalogue data), at most
/// PerRun courses a day, live ones first (customers can buy those). Approved lessons are "being generated".
/// </summary>
public static class ContentAgent
{
    public static readonly AgentDef Definition = new(
        Key: "content",
        Name: "Content agent",
        Department: StaffService.Content,
        Owner: "Pieter Claes",
        Instructions: "Every morning and whenever a course changes, find draft courses that already have all their lessons and ask Pieter whether they "
            + "can go live, and draft a lesson outline for courses without lessons. Write one short, friendly and factual "
            + "sentence: the title, the number of lessons and the total length. No marketing words.",
        Trigger: new(DailyAt: new TimeOnly(8, 0), OnEvents: [CourseChanged]),   // #136: and at once when a course changes
        Actions: ["course.publish", "course.lessons"],
        Run: RunAsync);

    /// #136: a course or lesson was added, changed or deleted (Admin › Courses/Course, MCP).
    public const string CourseChanged = "CourseChanged";

    public const int PerRun = 5;   // ponytail: 56 empty courses on day one; 5 a day keeps Pieter's inbox readable

    private static async Task RunAsync(AgentContext ctx)
    {
        await ProposePublishAsync(ctx);
        await ProposeLessonsAsync(ctx);
    }

    private static async Task ProposePublishAsync(AgentContext ctx)
    {
        var asked = await ctx.AskedAsync("course.publish");
        var ready = await ctx.Db.Courses.AsNoTracking()
            .Where(c => c.Status == "draft" && c.Videos.Any() && c.Videos.All(v => v.Status == VideoStatus.Live))
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Title, Lessons = c.Videos.Count, Seconds = c.Videos.Sum(v => v.DurationSeconds) })
            .ToListAsync();

        foreach (var course in ready)
        {
            if (asked.Contains(course.Id.ToString()))
            {
                ctx.Log($"\"{course.Title}\" is waiting for approval or was declined this week.");
                continue;
            }
            ctx.Handled++;
            var minutes = Math.Max(1, (int)Math.Round(course.Seconds / 60.0));
            var lessons = course.Lessons == 1 ? "1 lesson" : $"{course.Lessons} lessons";
            var reason = await ctx.TextAsync($"\"{course.Title}\" is still a draft but has {lessons} ({minutes} min). Ready to go live?");
            await ctx.ProposeAsync("course.publish", course.Id.ToString(), "", reason);
        }
        if (ready.Count == 0) ctx.Log("No draft course with all its lessons live.");
    }

    private static async Task ProposeLessonsAsync(AgentContext ctx)
    {
        var asked = await ctx.AskedAsync("course.lessons");
        var empty = await WithoutLessons(ctx.Db.Courses.AsNoTracking())
            .OrderBy(c => c.Status == "live" ? 0 : 1).ThenBy(c => c.Id).ToListAsync();
        var todo = empty.Where(c => !asked.Contains(c.Id.ToString())).ToList();
        // #136: event runs (a course changed, maybe ten times a day) and the morning run share the day's PerRun;
        // Run now and Dry run: a person asked, so PerRun more
        var asking = ctx.Trigger.StartsWith("run now") || ctx.Trigger.StartsWith(AgentRunner.DryRunTrigger);
        var left = asking ? PerRun : PerRun - await ctx.Db.Proposals.CountAsync(p =>
            p.Type == "course.lessons" && p.ProposedBy == ctx.ProposedBy && p.CreatedAt >= Schedule.StartUtc(Dashboard.Today(ctx.NowUtc)));
        foreach (var course in todo.Take(Math.Max(0, left)))
        {
            ctx.Handled++;
            var lessons = Outline(course);
            var minutes = (int)Math.Round(lessons.Sum(l => ParseDuration(l.Duration)!.Value) / 60.0);
            var reason = await ctx.TextAsync($"\"{course.Title}\" ({course.Status}) has no lessons yet, so there is nothing to open. "
                + $"A starting outline: {lessons.Count} lessons, {minutes} min. They stay \"being generated\" until the videos are recorded.");
            await ctx.ProposeAsync("course.lessons", course.Id.ToString(), JsonSerializer.Serialize(lessons), reason);
        }
        if (todo.Count > Math.Max(0, left)) ctx.Log($"{todo.Count - Math.Max(0, left)} more course(s) without lessons wait for the next run.");
        if (empty.Count == 0) ctx.Log("Every course has lessons.");
    }

    private static readonly Dictionary<CourseLevel, string[]> Topics = new()
    {
        [CourseLevel.Beginner] = ["The idea in plain words", "Your first workflow", "Triggers and steps", "Working with data",
            "When something goes wrong", "Letting it run on its own", "A real example", "Tidy up and share"],
        [CourseLevel.Intermediate] = ["Planning the workflow", "Data in and out", "Branches and conditions",
            "Errors and retries", "Reusable parts", "Testing before it goes live", "Schedules and monitoring", "A real example"],
        [CourseLevel.Advanced] = ["How the solution fits together", "Batches and queues", "Robust error handling",
            "Secrets and access", "Logging and monitoring", "Speed and cost", "Edge cases", "A full case study"],
    };

    /// The template outline (no AI): as many lessons as the catalogue says (4 when unknown, max MaxDrafts), the
    /// catalogue's length shared out (6 min each when unknown), a welcome, level topics, a recap; 3 chapters each.
    public static List<LessonDraft> Outline(Course course)
    {
        var count = Math.Clamp(course.VideoCount ?? 4, 1, MaxDrafts);
        var total = Math.Max(count * 60, (course.DurationMinutes ?? count * 6) * 60);
        var topics = Topics.GetValueOrDefault(course.Level, Topics[CourseLevel.Beginner]);
        return Enumerable.Range(0, count).Select(i =>
        {
            var seconds = total / count + (i == count - 1 ? total % count : 0);   // the last one takes the rest: sums to total
            var title = i == 0 ? $"Welcome to {course.Title}"
                : i == count - 1 ? "Recap and next steps"
                : topics[(i - 1) % topics.Length] + ((i - 1) / topics.Length is var round and > 0 ? $" (part {round + 1})" : "");
            var chapters = $"0:00 Introduction\n{FormatDuration(seconds / 3)} Show and tell\n{FormatDuration(seconds * 2 / 3)} Try it yourself";
            return new LessonDraft(title, FormatDuration(seconds), chapters);
        }).ToList();
    }
}
