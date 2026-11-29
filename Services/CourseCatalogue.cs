using System.Globalization;
using System.Text.RegularExpressions;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services;

/// <summary>
/// #63: the rules for lessons, so Admin → Courses (and later the MCP tools) check them the same way:
///  - a duration is "mm:ss" or "h:mm:ss" (seconds below 60, minutes below 60 when hours are given)
///  - chapters are one "mm:ss Title" (or "h:mm:ss Title") per line, in time order, inside the video
///  - a course's video count and total duration follow from its lessons (Pieter no longer adds them up)
/// </summary>
public static partial class CourseCatalogue
{
    public static readonly string[] CourseStatuses = ["draft", "live", "retired"];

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
}
