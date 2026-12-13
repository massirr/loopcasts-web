using System.Text.Json;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;
using static LoopCastsWeb.Services.CourseCatalogue;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: the first agent, for Pieter (Content). Every morning it looks for draft courses whose lessons are all live
/// and proposes to publish them (#91: Pieter or Marieke approves in Admin › Approvals). It never publishes itself.
/// #100: it also proposes a lesson outline for courses without lessons (template from the catalogue data), at most
/// PerRun courses a day, live ones first (customers can buy those). Approved lessons are "being generated".
/// #138: it then writes them itself, one a minute (WhileWork), and sets each live: approving the outline was the
/// approval (Koze, 04/12). Publishing a draft course still asks.
/// </summary>
public static class ContentAgent
{
    public static readonly AgentDef Definition = new(
        Key: "content",
        Name: "Content check",
        Department: StaffService.Content,
        Checks: "Draft courses whose lessons are all live (publish?) and courses without lessons (an outline). "
            + "Writes the lessons of an outline the Content agent added, one a minute.",
        Instructions: "Every morning and whenever a course changes, put work on the board for Content (#159): draft courses that "
            + "already have all their lessons (publish?) and courses without lessons, with a starting outline. While an older approved "
            + "outline has lessons left, write one a minute and set it live. Write one short, friendly and factual "
            + "sentence: the title, the number of lessons and the total length. No marketing words.",
        // #136: and at once when a course changes; #138: every minute while an approved outline has lessons to write
        Trigger: new(DailyAt: new TimeOnly(8, 0), OnEvents: [CourseChanged], WhileWork: db => ToWrite(db).AnyAsync()),
        Actions: ["course.publish", "course.lessons"],
        Run: RunAsync);

    /// #136: a course or lesson was added, changed or deleted (Admin › Courses/Course, MCP).
    public const string CourseChanged = "CourseChanged";

    public const int PerRun = 5, MaxOpen = 2;   // ponytail: 56 empty courses on day one; 5 a day keeps Pieter's inbox readable

    private static async Task RunAsync(AgentContext ctx)
    {
        await WriteLessonAsync(ctx);   // first: the last lesson of a draft gets its "publish?" in the same run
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
                ctx.Log($"\"{course.Title}\" is on the board or was closed this week.");
                continue;
            }
            ctx.Handled++;
            var minutes = Math.Max(1, (int)Math.Round(course.Seconds / 60.0));
            var lessons = course.Lessons == 1 ? "1 lesson" : $"{course.Lessons} lessons";
            var reason = await ctx.TextAsync($"\"{course.Title}\" is still a draft but has {lessons} ({minutes} min). Ready to go live?");
            await ctx.OpenCaseAsync("course.publish", course.Id.ToString(), "", reason);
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
        var start = Schedule.StartUtc(Dashboard.Today(ctx.NowUtc));
        var left = asking ? PerRun : PerRun - await ctx.Db.Cases.CountAsync(c => c.About.StartsWith("course.lessons ") && c.CreatedAt >= start);
        // #159: at most MaxOpen at once, so the board stays readable and the Content agent finishes one before the next
        left = Math.Min(left, MaxOpen - await ctx.Db.Cases.CountAsync(c => c.About.StartsWith("course.lessons ") && c.Stage != CaseStage.Done));
        foreach (var course in todo.Take(Math.Max(0, left)))
        {
            ctx.Handled++;
            var lessons = Outline(course);
            var minutes = (int)Math.Round(lessons.Sum(l => ParseDuration(l.Duration)!.Value) / 60.0);
            var reason = await ctx.TextAsync($"\"{course.Title}\" ({course.Status}) has no lessons yet, so there is nothing to open. "
                + $"A starting outline: {lessons.Count} lessons, {minutes} min. They stay \"being generated\" until the videos are recorded.");
            await ctx.OpenCaseAsync("course.lessons", course.Id.ToString(), JsonSerializer.Serialize(lessons), reason);
        }
        if (todo.Count > Math.Max(0, left)) ctx.Log($"{todo.Count - Math.Max(0, left)} more course(s) without lessons wait for the next run.");
        if (empty.Count == 0) ctx.Log("Every course has lessons.");
    }

    /// #163: Marieke picks the next course (Admin › Course): its outline case opens now, for Content, with the same
    /// outline the agent would suggest. The agent's own order (live courses first, PerRun a day) would reach a new draft
    /// only after every live course. Null = opened; otherwise why not. The course must be loaded with its Videos.
    public static async Task<string?> AskAsync(AppDbContext db, Course course, string who)
    {
        var lessons = Outline(course);
        if (CourseCatalogue.CheckDrafts(course, lessons) is { } problem) return problem;
        var about = $"course.lessons {course.Id}";
        if (await db.Cases.AnyAsync(c => c.About == about && c.Stage != CaseStage.Done)) return "Content is on it already.";
        var action = Approvals.Catalogue["course.lessons"];
        var payload = JsonSerializer.Serialize(lessons);
        var details = action.Details!(new Proposal { Payload = payload });
        await Cases.OpenAsync(db, about, $"{action.Title}: {await action.Describe(db, course.Id.ToString())}", StaffService.Content,
            $"Asked for lessons. Suggestion: {string.Join("; ", details)}", who, payload);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)   // review #163: the agent opened it between the check and the save (unique open About)
        {
            db.ChangeTracker.Clear();
            return "Content is on it already.";
        }
        return null;
    }

    /// #138: courses with a lesson to write, in the order the agent writes them (live first: customers have those).
    /// Only a lesson an approved outline added (FromOutline) and that has no text yet: one added by hand, or set back to
    /// "being generated" to re-record it, waits for a person (Mark live). Admin › Office shows the same order.
    public static IQueryable<Course> ToWrite(AppDbContext db) =>
        db.Courses.Where(c => c.Videos.Any(v => v.FromOutline && v.Status == VideoStatus.BeingGenerated && v.Text == ""))
            .OrderBy(c => c.Status == "live" ? 0 : 1).ThenBy(c => c.Id);

    /// #138: one lesson a run (the runner comes back every minute while one waits): the template text, then live.
    private static async Task WriteLessonAsync(AgentContext ctx)
    {
        if (await ToWrite(ctx.Db).Include(c => c.Videos).FirstOrDefaultAsync() is not { } course) return;
        var lesson = course.Videos.Where(v => v.FromOutline && v.Status == VideoStatus.BeingGenerated && v.Text == "")
            .OrderBy(v => v.Position).First();
        var where = $"lesson {lesson.Position} \"{lesson.Title}\" of \"{course.Title}\"";
        ctx.Handled++;
        if (ctx.DryRun)
        {
            ctx.Log($"Dry run, would write {where}.");
            return;
        }
        (lesson.Text, lesson.Status) = (Script(course, lesson), VideoStatus.Live);
        Audit.Add(ctx.Db, ctx.Actor, "lesson.written", $"video {lesson.Id}", where);
        await ctx.Db.SaveChangesAsync();
        var left = course.Videos.Count(v => v.FromOutline && v.Status == VideoStatus.BeingGenerated && v.Text == "");
        ctx.Log($"Wrote {where}: live. " + (left > 0 ? $"{left} more to write." : "Every lesson of this course is written."));
    }

    // #138: what a lesson covers, an exercise and the one thing to remember, per outline topic (template, no AI)
    private static readonly Dictionary<string, (string Covers, string Exercise, string Remember)> Lines = new()
    {
        ["The idea in plain words"] = ("what an automation is: a trigger starts it, steps do the work and the result lands where you need it.",
            "Write down one task you do by hand every week, and mark what starts it and what the result is.", "Every automation is a trigger, a few steps and a result."),
        ["Your first workflow"] = ("building a small workflow from start to finish and running it once by hand.",
            "Build the same workflow with your own data and run it twice.", "Start small: one trigger, one step, one result."),
        ["Triggers and steps"] = ("the difference between what starts a workflow (a form, a schedule, a new e-mail) and the steps after it.",
            "Swap the trigger of your first workflow for a schedule and check that the steps still work.", "Pick the trigger that matches when the work really starts."),
        ["Working with data"] = ("how data moves from one step to the next, and how to pick, rename and combine fields.",
            "Map three fields from the trigger into the last step and check the output.", "Look at the data after every step before you build the next one."),
        ["When something goes wrong"] = ("reading an error, finding the step that failed and running it again.",
            "Break one step on purpose, read the error and fix it.", "An error message names the step: start there."),
        ["Letting it run on its own"] = ("turning a workflow on so it runs without you, and checking that it did.",
            "Turn your workflow on and check its run history the next day.", "A workflow that runs alone needs a place where you see its runs."),
        ["A real example"] = ("one complete workflow from a small business, from the first trigger to the last message.",
            "Adapt the example to one task of your own.", "Real workflows are small parts put together."),
        ["Tidy up and share"] = ("naming steps, adding notes and sharing a workflow so a colleague understands it.",
            "Rename every step of your workflow so someone else can follow it.", "Clear names save more time than clever steps."),
        ["Planning the workflow"] = ("drawing the workflow first: inputs, decisions, outputs and who needs to know.",
            "Sketch your next workflow on one page before you open the editor.", "Ten minutes of planning saves an hour of rebuilding."),
        ["Data in and out"] = ("getting data from forms, spreadsheets and APIs, and sending it back in the right shape.",
            "Read rows from a spreadsheet and write a summary back to it.", "Check the shape of the data where it enters and leaves your workflow."),
        ["Branches and conditions"] = ("sending items down different paths with if/else and switch steps.",
            "Add a branch that handles one special case differently.", "Every branch needs a clear rule and a default path."),
        ["Errors and retries"] = ("retrying a step that fails for a moment, and catching the errors that need a person.",
            "Add a retry to a step that calls an outside service.", "Retry what fails for a moment; alert a person for the rest."),
        ["Reusable parts"] = ("turning steps you repeat into one sub-workflow you call from several places.",
            "Move a part you used twice into its own sub-workflow.", "Build a part once and reuse it."),
        ["Testing before it goes live"] = ("test data, a test run and a short checklist before a workflow touches real customers.",
            "Write three test cases for your workflow and run them.", "Test with data that looks like the real thing."),
        ["Schedules and monitoring"] = ("running workflows on a schedule and being told when a run fails.",
            "Schedule your workflow and set up an alert for a failed run.", "A schedule without monitoring fails in silence."),
        ["How the solution fits together"] = ("the parts of a larger automation and how they hand work to each other.",
            "Draw the parts of your solution and the data that passes between them.", "Know which part owns which data."),
        ["Batches and queues"] = ("handling many items without hitting limits, with batches and queues.",
            "Process a list of 500 items in batches of 50.", "Batches keep you inside the limits of the services you call."),
        ["Robust error handling"] = ("error workflows, lists of failed items and making a run safe to repeat.",
            "Make one step safe to run twice without doing the work twice.", "A step that can run twice safely makes every retry easy."),
        ["Secrets and access"] = ("keeping keys and passwords out of workflows, and giving each part only the access it needs.",
            "Move one key into the credential store and remove it from the workflow.", "Store a secret once, never inside a step."),
        ["Logging and monitoring"] = ("what to log, where to look and which numbers tell you a workflow is healthy.",
            "Add a log line at the start and the end of your workflow.", "Log what you need to answer \"what happened?\" later."),
        ["Speed and cost"] = ("finding the slow or expensive steps and doing less work per run.",
            "Time each step of one run and improve the slowest one.", "Measure before you optimise."),
        ["Edge cases"] = ("empty lists, duplicates, time zones and other inputs that break a workflow.",
            "Feed your workflow an empty list and a duplicate, and fix what breaks.", "Test the strange inputs before a customer sends them."),
        ["A full case study"] = ("a complete automation in production, with the choices that were made and why.",
            "Compare the case study with your own solution and note one change.", "Good automations are a series of small, explained choices."),
    };

    private static readonly Dictionary<CourseLevel, string> ShowAndTell = new()
    {
        [CourseLevel.Beginner] = "In the video we build it together, one step at a time, and run it to see the result.",
        [CourseLevel.Intermediate] = "In the video we build it and stop at each choice: why this step, and what the alternatives are.",
        [CourseLevel.Advanced] = "In the video we walk through a working build and explain the trade-offs behind each part.",
    };

    /// #138: the lesson text, from the course and the lesson's outline title. Paragraphs are "Heading\nText" (the
    /// lesson page shows the heading), the same three parts as the lesson's chapters.
    public static string Script(Course course, Video lesson)
    {
        var count = course.Videos.Count;
        var topic = Regex.Replace(lesson.Title, @" \(part \d+\)$", "");
        var (covers, exercise, remember) = lesson.Position == 1
            ? ($"what {course.Title} is about, how the {count} lessons build on each other and what you need to follow along.",
               "Open the automation tool you use and check that you can log in and create a new workflow.",
               "Follow the lessons in order: each one builds on the last.")
            : lesson.Position == count
            ? ($"what you built in {course.Title}, the most important choices and where to go next.",
               "Pick one workflow from this course and use it in your own work this week.",
               "Keep workflows small and give every step a clear name.")
            : Lines.TryGetValue(topic, out var line) ? line
            : ($"{topic.ToLowerInvariant()}, step by step.", "Rebuild what you saw with your own data.", "Small steps, tested one at a time.");
        var part = topic == lesson.Title ? "" : " This part goes one step further than the first, with a bigger example.";
        return string.Join("\n\n",
            $"Introduction\nThis lesson covers {covers}{part}",
            $"Show and tell\n{ShowAndTell.GetValueOrDefault(course.Level, ShowAndTell[CourseLevel.Beginner])}",
            $"Try it yourself\n{exercise}",
            $"Remember\n{remember}");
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
