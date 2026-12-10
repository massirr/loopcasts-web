using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #63: the rules for lessons, so Admin → Courses and the MCP tools (#84) check them the same way:
///  - a duration is "mm:ss" or "h:mm:ss" (seconds below 60, minutes below 60 when hours are given)
///  - chapters are one "mm:ss Title" (or "h:mm:ss Title") per line, in time order, inside the video
///  - a course's video count and total duration follow from its lessons (Pieter no longer adds them up)
/// </summary>
public static partial class CourseCatalogue
{
    public static readonly string[] CourseStatuses = ["draft", "live", "retired"];

    /// #92/#93: live or draft courses without a single lesson. One rule for the dashboard tile, the Courses filter
    /// "Without lessons" and the MCP tool courses_without_lessons.
    public static IQueryable<Course> WithoutLessons(IQueryable<Course> courses) =>
        courses.Where(c => c.Status != "retired" && !c.Videos.Any());

    [GeneratedRegex(@"^(?:(\d{1,2}):)?(\d{1,2}):(\d{2})$")]   // hours max 2 digits: no int overflow
    private static partial Regex Time();

    [GeneratedRegex(@"^(\S+)\s+(.+)$")]
    private static partial Regex ChapterLine();

    /// "05:30" → 330, "1:02:03" → 3723; anything else → null
    public static int? ParseDuration(string? text)
    {
        var m = Time().Match(text?.Trim() ?? "");
        if (!m.Success) return null;
        var hours = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (seconds >= 60 || (m.Groups[1].Success && minutes >= 60)) return null;
        return hours * 3600 + minutes * 60 + seconds;
    }

    /// 330 → "5:30", 3723 → "1:02:03"
    public static string FormatDuration(int seconds) => seconds >= 3600
        ? $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}"
        : $"{seconds / 60}:{seconds % 60:00}";

    /// Checks the chapter lines; returns what to fix (empty = fine). Blank lines are ignored.
    public static List<string> CheckChapters(string? text, int durationSeconds)
    {
        var errors = new List<string>();
        var previous = -1;
        var lines = (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        foreach (var line in lines)
        {
            var m = ChapterLine().Match(line);
            var at = m.Success ? ParseDuration(m.Groups[1].Value) : null;
            if (at is null)
                errors.Add($"\"{line}\": start each line with a time, like \"02:10 Setup\".");
            else if (at <= previous)
                errors.Add($"\"{line}\": chapters must be in time order.");
            else if (at >= durationSeconds)
                errors.Add($"\"{line}\": starts after the end of the video ({FormatDuration(durationSeconds)}).");
            if (at is int seconds) previous = seconds;
        }
        return errors;
    }

    /// #62: the chapters as (start in seconds, title), for the lesson page. Lines that are not "mm:ss Title" are skipped.
    public static List<(int At, string Title)> ParseChapters(string? text) =>
        (text ?? "").Split('\n')
            .Select(l => ChapterLine().Match(l.Trim()))
            .Where(m => m.Success && ParseDuration(m.Groups[1].Value) is not null)
            .Select(m => (ParseDuration(m.Groups[1].Value)!.Value, m.Groups[2].Value))
            .ToList();

    /// Chapters as stored: trimmed lines, no blank lines
    public static string CleanChapters(string? text) =>
        string.Join('\n', (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));

    /// Video count and total duration from the lessons (rounded to whole minutes). Called after adding or deleting a
    /// lesson; the last lesson deleted → unknown (null): the course is managed in the admin now (#78), not by the CSV.
    public static void Recalculate(Course course)
    {
        if (course.Videos.Count == 0)
        {
            (course.VideoCount, course.DurationMinutes) = (null, null);
            return;
        }
        course.VideoCount = course.Videos.Count;
        course.DurationMinutes = (int)Math.Round(course.Videos.Sum(v => v.DurationSeconds) / 60.0, MidpointRounding.AwayFromZero);
    }

    // #84: adding a course or lesson, shared by Admin → Courses and the MCP tools. Check* only reports problems
    // (the admin page shows them next to the fields); Add* checks again and saves.
    public record Problem(string Field, string Message);

    /// #148: a course goes live only with at least one live lesson, whichever way (Admin › Courses and Course, the
    /// publish approval, an MCP proposal), so customers never see an empty course. Only the STEP to live: a course that
    /// is live already (the imported ones without lessons) stays live. The course must be loaded with its Videos.
    public const string NeedsALesson = "A course goes live only with at least one live lesson. Add a lesson (or mark one live) first.";
    public static string? CheckGoLive(Course course, string? status) =>
        status != "live" || course.Status == "live" || course.Videos.Any(v => v.Status == VideoStatus.Live) ? null : NeedsALesson;

    /// #163: the step to live dates the course, whichever way (Admin › Course, the publish action), so the newsletter
    /// tells it as new. Before, only the CSV import set the date and a course published here never reached a newsletter.
    public static void SetStatus(Course course, string status, DateOnly today)
    {
        if (status == "live" && course.Status != "live") course.PublishedOn = today;
        course.Status = status;
    }

    /// #148, the same rule the other way: the last live lesson of a live course can't go, or the course is empty again.
    public static string? CheckDelete(Course course, Video lesson) =>
        course.Status == "live" && lesson.Status == VideoStatus.Live && !course.Videos.Any(v => v != lesson && v.Status == VideoStatus.Live)
            ? $"\"{lesson.Title}\" is the last live lesson of a live course. Set the course to draft first, or add another lesson."
            : null;

    /// #148, once on the live site (idempotent, audited): course 61, a test course that went live without lessons
    /// before the rule existed, is retired. Anywhere else (another title, lessons, not live) it does nothing.
    /// ponytail: a one-time fix; delete it once the audit log on live shows the line.
    public static async Task<bool> RetireEmptyTestCourseAsync(AppDbContext db)
    {
        var course = await db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == 61 && c.Status == "live");
        if (course is null || course.Videos.Count > 0 || !course.Title.Trim().Equals("jhbjhb", StringComparison.OrdinalIgnoreCase))
            return false;
        (course.Status, course.EditedInAdmin) = ("retired", true);
        Audit.Add(db, "system", "course.changed", "61", "status live → retired (#148: a test course without lessons)");
        await db.SaveChangesAsync();
        return true;
    }
    public record LessonInput(string? Title, int Position, string? Duration, string? Chapters, VideoStatus Status);

    public static async Task<List<Problem>> CheckCourseAsync(AppDbContext db, string? title, CourseLevel? level, string? status)
    {
        var problems = new List<Problem>();
        title = title?.Trim() ?? "";
        if (title.Length == 0) problems.Add(new("Title", "Give the course a title."));
        else if (title.Length > 120) problems.Add(new("Title", "Keep the title under 120 characters."));
        if (level is null || !Enum.IsDefined(level.Value)) problems.Add(new("Level", "Choose a level: Beginner, Intermediate or Advanced."));
        if (status is null || !CourseStatuses.Contains(status)) problems.Add(new("Status", "Choose a status: draft, live or retired."));
        else if (CheckGoLive(new Course { Title = title }, status) is { } notYet) problems.Add(new("Status", notYet));   // new = no lessons
        // Same title check as the catalogue import: case and spaces don't count
        var key = title.ToLowerInvariant();
        if (title.Length > 0 && (await db.Courses.Select(c => c.Title).ToListAsync()).Any(t => t.Trim().ToLowerInvariant() == key))
            problems.Add(new("Title", "A course with this title already exists."));
        return problems;
    }

    public static async Task<(Course? Course, List<Problem> Problems)> AddCourseAsync(AppDbContext db, string? title, CourseLevel? level, string? status)
    {
        var problems = await CheckCourseAsync(db, title, level, status);
        if (problems.Count > 0) return (null, problems);
        var course = new Course { Title = title!.Trim(), Level = level!.Value, Status = status! };
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        return (course, problems);
    }

    /// The course must be loaded with its Videos.
    public static List<Problem> CheckLesson(Course course, LessonInput input)
    {
        var problems = new List<Problem>();
        var title = input.Title?.Trim() ?? "";
        if (title.Length == 0) problems.Add(new("Title", "Give the lesson a title."));
        else if (title.Length > 160) problems.Add(new("Title", "Keep the title under 160 characters."));
        if (input.Position is < 1 or > 999) problems.Add(new("Position", "Enter a position from 1 to 999."));
        else if (course.Videos.Any(v => v.Position == input.Position))
            problems.Add(new("Position", $"Position {input.Position} is already used in this course."));
        var seconds = ParseDuration(input.Duration);
        if (string.IsNullOrWhiteSpace(input.Duration)) problems.Add(new("Duration", "Enter the duration, like 05:30."));
        else if (seconds is null or 0) problems.Add(new("Duration", "Enter the duration as minutes:seconds, like 05:30 (or 1:02:03)."));
        if (!Enum.IsDefined(input.Status)) problems.Add(new("Status", "Choose a status from the list."));
        if (input.Chapters?.Length > 4000) problems.Add(new("Chapters", "Keep the chapters under 4000 characters."));
        else if (seconds is int length)
            problems.AddRange(CheckChapters(input.Chapters, length).Select(e => new Problem("Chapters", e)));
        return problems;
    }

    /// Adds the lesson, recalculates the totals and marks the course as managed in the admin (#78: the CSV import
    /// leaves it alone). The course must be loaded (tracked) with its Videos.
    public static async Task<(Video? Video, List<Problem> Problems)> AddLessonAsync(AppDbContext db, Course course, LessonInput input)
    {
        var problems = CheckLesson(course, input);
        if (problems.Count > 0) return (null, problems);

        var video = new Video
        {
            Title = input.Title!.Trim(),
            Position = input.Position,
            DurationSeconds = ParseDuration(input.Duration)!.Value,
            Chapters = CleanChapters(input.Chapters),
            Status = input.Status,
        };
        course.Videos.Add(video);
        Recalculate(course);
        course.EditedInAdmin = true;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)   // someone else took this position at the same moment (unique index)
        {
            course.Videos.Remove(video);
            db.Entry(video).State = EntityState.Detached;   // not saved: don't show it
            Recalculate(course);
            return (null, [new("Position", $"Position {input.Position} was just taken. Choose another one.")]);
        }
        return (video, problems);
    }

    // #100: lessons proposed for an EMPTY course (the Content agent's approval payload, JSON). Approved, they are added
    // as "being generated": the outline exists, the video doesn't yet. Same lesson rules as above.
    public record LessonDraft(string Title, string Duration, string Chapters);
    public const int MaxDrafts = 20;   // keeps the payload under Approvals' 4000 characters

    public static List<LessonDraft>? ParseDrafts(string? json)
    {
        try { return JsonSerializer.Deserialize<List<LessonDraft>>(json ?? ""); }
        catch (JsonException) { return null; }
    }

    /// Null = fine. The course must be loaded with its Videos: lessons are only added to a course that has none.
    public static string? CheckDrafts(Course course, List<LessonDraft>? drafts)
    {
        if (course.Status == "retired") return $"\"{course.Title}\" is retired.";
        if (course.Videos.Count > 0) return $"\"{course.Title}\" has lessons already: nothing is added.";
        if (drafts is null || drafts.Count is 0 or > MaxDrafts || drafts.Any(d => d is null))
            return $"Propose 1 to {MaxDrafts} lessons.";
        var probe = new Course();
        for (var i = 0; i < drafts.Count; i++)
        {
            var problems = CheckLesson(probe, new(drafts[i].Title, i + 1, drafts[i].Duration, drafts[i].Chapters, VideoStatus.BeingGenerated));
            if (problems.Count > 0) return $"Lesson {i + 1}: {problems[0].Message}";
            probe.Videos.Add(new Video { Position = i + 1 });
        }
        return null;
    }

    /// Adds checked drafts (CheckDrafts first) to the tracked course; the caller saves.
    public static void AddDrafts(Course course, List<LessonDraft> drafts)
    {
        for (var i = 0; i < drafts.Count; i++)
            course.Videos.Add(new Video
            {
                Title = drafts[i].Title.Trim(), Position = i + 1, DurationSeconds = ParseDuration(drafts[i].Duration)!.Value,
                Chapters = CleanChapters(drafts[i].Chapters), Status = VideoStatus.BeingGenerated, FromOutline = true,
            });
        Recalculate(course);
        course.EditedInAdmin = true;   // #78: the start-up CSV import leaves it alone
    }

    /// Next free position at the end of the course (course loaded with its Videos)
    public static int NextPosition(Course course) => course.Videos.Count == 0 ? 1 : course.Videos.Max(v => v.Position) + 1;
}
