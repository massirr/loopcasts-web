using System.ComponentModel.DataAnnotations;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Courses (#63) — replaces Pieter's "course catalogue.xlsx": every course, its lessons and totals
public class CoursesModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly AgentRunner? _agents;   // #136: null in a unit test (no agent runs in its background)
    public CoursesModel(AppDbContext db, AgentRunner? agents = null) => (_db, _agents) = (db, agents);

    public List<Course> Courses { get; set; } = [];
    public Dictionary<int, int> LessonCounts { get; set; } = [];

    [BindProperty] public NewCourse Input { get; set; } = new();

    // #92: filters are GET parameters (?q=…&status=draft), checked here; unknown = all.
    // "bare" = live or draft but no lesson yet (the dashboard tile "Courses without lessons" links here).
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    public static readonly string[] Statuses = [.. CourseCatalogue.CourseStatuses, "bare"];
    public int Total { get; set; }
    public int Live { get; set; }
    [TempData] public string? Message { get; set; }

    public class NewCourse
    {
        [Required(ErrorMessage = "Give the course a title.")]
        [StringLength(120, ErrorMessage = "Keep the title under 120 characters.")]
        public string Title { get; set; } = "";
        public CourseLevel Level { get; set; }   // #148: no status: a new course has no lessons, so it is a draft
    }

    public async Task OnGetAsync() => await LoadAsync();

    private async Task LoadAsync()
    {
        Q = LoopCastsWeb.Services.Input.Search(Q);   // full name: "Input" is also the form property here
        if (!Statuses.Contains(Status)) Status = null;
        var q = _db.Courses.AsNoTracking();
        if (Status == "bare") q = CourseCatalogue.WithoutLessons(q);
        else if (Status is not null) q = q.Where(c => c.Status == Status);
        if (Q is not null) q = q.Where(c => EF.Functions.Like(c.Title, $"%{Q}%"));

        // Level is stored as text, so sort in C# (Beginner → Advanced), like /Courses
        Courses = (await q.ToListAsync()).OrderBy(c => c.Level).ThenBy(c => c.Title).ToList();
        Total = await _db.Courses.CountAsync();
        Live = await _db.Courses.CountAsync(c => c.Status == "live");
        LessonCounts = await _db.Videos.GroupBy(v => v.CourseId).ToDictionaryAsync(g => g.Key, g => g.Count());
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        // #84: the rules live in CourseCatalogue (shared with the MCP tools)
        var flagged = ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key).ToHashSet();   // by [Required] etc.
        foreach (var p in await CourseCatalogue.CheckCourseAsync(_db, Input.Title, Input.Level, "draft"))
            if (!flagged.Contains($"Input.{p.Field}"))
                ModelState.AddModelError($"Input.{p.Field}", p.Message);
        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var course = (await CourseCatalogue.AddCourseAsync(_db, Input.Title, Input.Level, "draft")).Course!;
        await Audit.WriteAsync(_db, Audit.Who(User), "course.added", course.Id.ToString(), $"\"{course.Title}\" ({course.Level}, {course.Status})");   // #148
        _ = _agents?.Raise(ContentAgent.CourseChanged);   // #136: no lessons yet → the content agent looks at once
        Message = $"Course \"{course.Title}\" added. Add its lessons below.";
        return RedirectToPage("/Admin/Course", new { id = course.Id });
    }
}
