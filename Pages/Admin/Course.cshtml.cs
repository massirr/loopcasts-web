using System.ComponentModel.DataAnnotations;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Course?id=… (#63) — one course and its lessons. Adding or deleting a lesson recalculates the course totals.
public class CourseModel : PageModel
{
    private readonly AppDbContext _db;
    public CourseModel(AppDbContext db) => _db = db;

    public Course Course { get; set; } = null!;

    [BindProperty] public NewLesson Input { get; set; } = new();
    [TempData] public string? Message { get; set; }

    public class NewLesson
    {
        [Required(ErrorMessage = "Give the lesson a title.")]
        [StringLength(160, ErrorMessage = "Keep the title under 160 characters.")]
        public string Title { get; set; } = "";
        [Range(1, 999, ErrorMessage = "Enter a position from 1 to 999.")]
        public int Position { get; set; }
        [Required(ErrorMessage = "Enter the duration, like 05:30.")]
        public string Duration { get; set; } = "";
        public string? Chapters { get; set; }
        public VideoStatus Status { get; set; }
    }

    private async Task<bool> LoadAsync(int id)
    {
        var course = await _db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == id);
        if (course is null) return false;
        course.Videos = course.Videos.OrderBy(v => v.Position).ToList();
        Course = course;
        return true;
    }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!await LoadAsync(id)) return NotFound();
        Input.Position = NextPosition();
        return Page();
    }

    private int NextPosition() => Course.Videos.Count == 0 ? 1 : Course.Videos.Max(v => v.Position) + 1;   // next free spot

    public async Task<IActionResult> OnPostAddAsync(int id)
    {
        if (!await LoadAsync(id)) return NotFound();

        Input.Title = Input.Title?.Trim() ?? "";
        var seconds = CourseCatalogue.ParseDuration(Input.Duration);
        if ((seconds is null || seconds == 0) && !string.IsNullOrWhiteSpace(Input.Duration))   // empty: [Required] already says so
            ModelState.AddModelError("Input.Duration", "Enter the duration as minutes:seconds, like 05:30 (or 1:02:03).");
        if (Course.Videos.Any(v => v.Position == Input.Position))
            ModelState.AddModelError("Input.Position", $"Position {Input.Position} is already used in this course.");
        if (!Enum.IsDefined(Input.Status))
            ModelState.AddModelError("Input.Status", "Choose a status from the list.");
        if (seconds is int length)
            foreach (var error in CourseCatalogue.CheckChapters(Input.Chapters, length))
                ModelState.AddModelError("Input.Chapters", error);

        if (!ModelState.IsValid) return Page();

        Course.Videos.Add(new Video
        {
            Title = Input.Title,
            Position = Input.Position,
            DurationSeconds = seconds!.Value,
            Chapters = CourseCatalogue.CleanChapters(Input.Chapters),
            Status = Input.Status,
        });
        CourseCatalogue.Recalculate(Course);
        Course.EditedInAdmin = true;   // #78: lessons → totals from the admin, the CSV import leaves this course alone
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)   // someone else took this position at the same moment (unique index)
        {
            var unsaved = Course.Videos.Single(v => v.Id == 0);
            Course.Videos.Remove(unsaved);
            _db.Entry(unsaved).State = EntityState.Detached;   // not saved: don't show it in the table
            CourseCatalogue.Recalculate(Course);
            ModelState.AddModelError("Input.Position", $"Position {Input.Position} was just taken. Choose another one.");
            return Page();
        }
        Message = $"Lesson \"{Input.Title}\" added.";
        return RedirectToPage(new { id });
    }

    // #78: level + status (draft → live → retired). Handler parameters, not Input: that is the lesson form.
    public async Task<IActionResult> OnPostDetailsAsync(int id, CourseLevel? level, string? status)
    {
        if (!await LoadAsync(id)) return NotFound();
        ModelState.Clear();   // the lesson form (Input) was not sent: its empty fields are not errors here
        if (level is null || !Enum.IsDefined(level.Value))   // nullable: a missing/garbage level is refused, not "Beginner"
            ModelState.AddModelError("Details", "Choose a level from the list.");
        if (status is null || !CourseCatalogue.CourseStatuses.Contains(status))
            ModelState.AddModelError("Details", "Choose a status from the list.");
        if (!ModelState.IsValid)
        {
            Input.Position = NextPosition();
            return Page();
        }

        (Course.Level, Course.Status, Course.EditedInAdmin) = (level!.Value, status!, true);
        await _db.SaveChangesAsync();
        Message = status == "live" ? "Saved. The course is on the site now." : $"Saved. Status: {status}, not on the site.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, int videoId)
    {
        if (!await LoadAsync(id)) return NotFound();
        var video = Course.Videos.FirstOrDefault(v => v.Id == videoId);   // only a lesson of THIS course
        if (video is null) return NotFound();

        Course.Videos.Remove(video);
        _db.Videos.Remove(video);
        Course.EditedInAdmin = true;
        CourseCatalogue.Recalculate(Course);   // last lesson gone → totals unknown (null); the admin manages this course now
        await _db.SaveChangesAsync();
        Message = $"Lesson \"{video.Title}\" deleted.";
        return RedirectToPage(new { id });
    }
}
