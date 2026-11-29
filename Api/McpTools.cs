using System.ComponentModel;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace LoopCastsWeb.Api;

/// <summary>
/// #84: MCP server at /mcp, so staff add courses and lessons by asking an AI assistant (Claude, n8n).
/// Same rules as Admin → Courses (CourseCatalogue). Only with the key in the X-LoopCasts-Mcp-Key header
/// (setting Mcp:Key); no key configured = closed. New courses are drafts: publishing stays a human step in the admin.
/// </summary>
[McpServerToolType]
public static class McpTools
{
    public const string KeyHeader = "X-LoopCasts-Mcp-Key";

    public static bool Authorized(HttpRequest request, IConfiguration config) =>
        AutomationApi.SecretMatches(request.Headers[KeyHeader].ToString(), config["Mcp:Key"]);

    [McpServerTool(Name = "list_courses", ReadOnly = true)]
    [Description("Lists every LoopCasts course (draft, live and retired) with its id, title, level, status and lessons. Use the id for add_video.")]
    public static async Task<string> ListCourses(AppDbContext db)
    {
        var courses = await db.Courses.Include(c => c.Videos).AsNoTracking().ToListAsync();
        if (courses.Count == 0) return "No courses yet.";
        return string.Join('\n', courses.OrderBy(c => c.Level).ThenBy(c => c.Title).Select(c =>
            $"id {c.Id}: {c.Title} ({c.Level}, {c.Status}), {Lessons(c.Videos.Count)}" +
            (c.Videos.Count > 0 ? $", next free position {CourseCatalogue.NextPosition(c)}" : "")));
    }

    [McpServerTool(Name = "add_course")]
    [Description("Adds a new course as a draft (not on the site until staff publish it in Admin → Courses).")]
    public static async Task<string> AddCourse(AppDbContext db,
        [Description("Course title, max 120 characters, must be new")] string title,
        [Description("Beginner, Intermediate or Advanced")] string level)
    {
        var (course, problems) = await CourseCatalogue.AddCourseAsync(db, title, ParseLevel(level), "draft");
        return course is null
            ? NotAdded(problems)
            : $"Added course id {course.Id}: {course.Title} ({course.Level}, draft). Add lessons with add_video; publish it in Admin → Courses.";
    }

    [McpServerTool(Name = "add_video")]
    [Description("Adds a lesson (video) to a course. Same rules as Admin → Course: duration mm:ss or h:mm:ss, chapters one 'mm:ss Title' per line in time order inside the video, position free in the course.")]
    public static async Task<string> AddVideo(AppDbContext db,
        [Description("Course id from list_courses")] int courseId,
        [Description("Lesson title, max 160 characters")] string title,
        [Description("Duration like 05:30 or 1:02:03")] string duration,
        [Description("Optional chapters, one per line: '00:00 Introduction'")] string? chapters = null,
        [Description("Optional position (1 = first); default: after the last lesson")] int? position = null,
        [Description("true when the video is still being generated; default false (live)")] bool beingGenerated = false)
    {
        var course = await db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == courseId);
        if (course is null) return $"Not added: there is no course with id {courseId}. Use list_courses.";

        var input = new CourseCatalogue.LessonInput(title, position ?? CourseCatalogue.NextPosition(course), duration, chapters,
            beingGenerated ? VideoStatus.BeingGenerated : VideoStatus.Live);
        var (video, problems) = await CourseCatalogue.AddLessonAsync(db, course, input);
        return video is null
            ? NotAdded(problems)
            : $"Added lesson {video.Position} \"{video.Title}\" ({CourseCatalogue.FormatDuration(video.DurationSeconds)}) to {course.Title}. " +
              $"The course now has {Lessons(course.Videos.Count)}, {course.DurationMinutes} min.";
    }

    // "advanced" → Advanced; numbers and unknown words → null (refused by CourseCatalogue)
    private static CourseLevel? ParseLevel(string? text) =>
        Enum.GetValues<CourseLevel>().Cast<CourseLevel?>().FirstOrDefault(l => l.ToString()!.Equals(text?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Lessons(int n) => n == 1 ? "1 lesson" : $"{n} lessons";

    private static string NotAdded(List<CourseCatalogue.Problem> problems) =>
        "Not added: " + string.Join(" ", problems.Select(p => p.Message));
}
