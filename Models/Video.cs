namespace LoopCastsWeb.Models;

/// #63: one lesson (video) of a course. Pieter adds them in Admin → Courses; the course's video count and total
/// duration follow from its lessons (Services/CourseCatalogue.Recalculate), so nobody adds durations up by hand.
public class Video
{
    public int Id { get; set; }
    public int CourseId { get; set; }
    public Course? Course { get; set; }
    public string Title { get; set; } = "";
    public int Position { get; set; }              // 1, 2, 3 … unique within the course (database index)
    public int DurationSeconds { get; set; }
    public string Chapters { get; set; } = "";     // "mm:ss Title" per line, checked by CourseCatalogue.ParseChapters
    public VideoStatus Status { get; set; }
}

public enum VideoStatus
{
    Live,
    BeingGenerated
}
