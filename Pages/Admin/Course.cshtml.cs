using System.ComponentModel.DataAnnotations;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Course?id=… (#63) — one course and its lessons. Adding or deleting a lesson recalculates the course totals.
// #136: every change here wakes the content agent (Changed), like a ViewModel raising an event after a command.
public class CourseModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AgentRunner? _agents;   // null in a unit test: no agent runs in its background
    public CourseModel(AppDbContext db, AgentRunner? agents = null) => (_db, _agents) = (db, agents);

    public Course Course { get; set; } = null!;
    public Case? LessonsCase { get; private set; }   // #163: Content is writing this course's lessons (an open case)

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
        [StringLength(4000, ErrorMessage = "Keep the chapters under 4000 characters.")]
        public string? Chapters { get; set; }
        public VideoStatus Status { get; set; }
    }

    private async Task<bool> LoadAsync(int id)
    {
        var course = await _db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == id);
        if (course is null) return false;
        course.Videos = course.Videos.OrderBy(v => v.Position).ToList();
        Course = course;
        LessonsCase = await _db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.About == $"course.lessons {id}" && c.Stage != CaseStage.Done);
        return true;
    }

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (!await LoadAsync(id)) return NotFound();
        Input.Position = NextPosition();
        return Page();
    }

    private int NextPosition() => CourseCatalogue.NextPosition(Course);   // next free spot

    public async Task<IActionResult> OnPostAddAsync(int id)
    {
        if (!await LoadAsync(id)) return NotFound();

        // #84: the rules live in CourseCatalogue (shared with the MCP tools); a field [Required] already flagged keeps one message
        var input = new CourseCatalogue.LessonInput(Input.Title, Input.Position, Input.Duration, Input.Chapters, Input.Status);
        var flagged = ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key).ToHashSet();   // by [Required] etc.
        foreach (var p in CourseCatalogue.CheckLesson(Course, input))
            if (!flagged.Contains($"Input.{p.Field}"))
                ModelState.AddModelError($"Input.{p.Field}", p.Message);
        if (!ModelState.IsValid) return Page();

        var (video, problems) = await CourseCatalogue.AddLessonAsync(_db, Course, input);
        if (video is null)   // position taken at the same moment
        {
            foreach (var p in problems) ModelState.AddModelError($"Input.{p.Field}", p.Message);
            return Page();
        }
        await Audit.WriteAsync(_db, Audit.Who(User), "course.changed", id.ToString(), $"Lesson \"{video.Title}\" added.");   // AddLessonAsync saved (shared with MCP)
        return Changed(id, $"Lesson \"{video.Title}\" added.");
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
        else if (CourseCatalogue.CheckGoLive(Course, status) is { } notYet)   // #148
            ModelState.AddModelError("Details", notYet);
        if (!ModelState.IsValid)
        {
            Input.Position = NextPosition();
            return Page();
        }

        var changes = string.Join(", ", new[]
        {
            Course.Level != level ? $"level {Course.Level} → {level}" : null,
            Course.Status != status ? $"status {Course.Status} → {status}" : null,
        }.OfType<string>());
        if (changes.Length == 0) return Changed(id, "Nothing changed.", raise: false);
        (Course.Level, Course.EditedInAdmin) = (level!.Value, true);
        CourseCatalogue.SetStatus(Course, status!, Dashboard.Today(DateTime.UtcNow));   // #163: the step to live dates it
        Audited(id, changes);
        await _db.SaveChangesAsync();
        return Changed(id, status == "live" ? "Saved. The course is on the site now." : $"Saved. Status: {status}, not on the site.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, int videoId)
    {
        if (!await LoadAsync(id)) return NotFound();
        var video = Course.Videos.FirstOrDefault(v => v.Id == videoId);   // only a lesson of THIS course
        if (video is null) return NotFound();
        if (CourseCatalogue.CheckDelete(Course, video) is { } stays)   // #148
        {
            ModelState.Clear();   // the lesson form was not sent
            ModelState.AddModelError("Details", stays);
            Input.Position = NextPosition();
            return Page();
        }

        Course.Videos.Remove(video);
        _db.Videos.Remove(video);
        Course.EditedInAdmin = true;
        CourseCatalogue.Recalculate(Course);   // last lesson gone → totals unknown (null); the admin manages this course now
        Audited(id, $"Lesson \"{video.Title}\" deleted.");
        await _db.SaveChangesAsync();
        return Changed(id, $"Lesson \"{video.Title}\" deleted.");
    }

    // #136: the video of a "being generated" lesson is recorded. When it was the last one of a draft course, the
    // content agent proposes to publish it within seconds.
    public async Task<IActionResult> OnPostLiveAsync(int id, int videoId)
    {
        if (!await LoadAsync(id)) return NotFound();
        var video = Course.Videos.FirstOrDefault(v => v.Id == videoId);   // only a lesson of THIS course
        if (video is null) return NotFound();
        if (video.Status == VideoStatus.Live) return Changed(id, $"Lesson \"{video.Title}\" was live already.", raise: false);

        (video.Status, Course.EditedInAdmin) = (VideoStatus.Live, true);
        Audited(id, $"Lesson \"{video.Title}\" marked live.");
        await _db.SaveChangesAsync();
        var waiting = Course.Videos.Count(v => v.Status != VideoStatus.Live);
        return Changed(id, $"Lesson \"{video.Title}\" is live. " + (waiting > 0 ? $"{waiting} still being generated."
            : Course.Status == "draft" ? "Every lesson is live: the content agent checks if the course can be published." : "Every lesson is live."));
    }

    // #148: every real change here is audited (who, which course, what), in the same save as the change
    private void Audited(int id, string what) => Audit.Add(_db, Audit.Who(User), "course.changed", id.ToString(), what);

    /// #163: the course flow's start: Content's AI agent gets the outline case now (the Office shows each step).
    public async Task<IActionResult> OnPostAskContentAsync(int id)
    {
        if (!await LoadAsync(id)) return NotFound();
        if (await ContentAgent.AskAsync(_db, Course, Audit.Who(User)) is { } problem) Message = $"Not asked: {problem}";
        else
        {
            await Audit.WriteAsync(_db, Audit.Who(User), "course.asked", id.ToString(), "Content asked to write the lessons.");
            Message = "Asked. Content's AI agent writes the lessons (about a minute each), publishes the course and hands it to Marketing."
                + (User.IsInRole(StaffService.Admin) ? " Watch the Office." : "");   // the Office is Admin only
        }
        return RedirectToPage(new { id });
    }

    private IActionResult Changed(int id, string message, bool raise = true)   // raise = false: nothing changed
    {
        if (raise) _ = _agents?.Raise(ContentAgent.CourseChanged);
        Message = message;
        return RedirectToPage(new { id });
    }
}
