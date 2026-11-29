using System.ComponentModel.DataAnnotations;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages.Admin;

// /Admin/Courses (#63) — replaces Pieter's "course catalogue.xlsx": every course, its lessons and totals
public class CoursesModel : PageModel
{
    private readonly AppDbContext _db;
    public CoursesModel(AppDbContext db) => _db = db;

    public List<Course> Courses { get; set; } = [];
    public Dictionary<int, int> LessonCounts { get; set; } = [];

    [BindProperty] public NewCourse Input { get; set; } = new();
    [TempData] public string? Message { get; set; }

    public class NewCourse
    {
        [Required(ErrorMessage = "Give the course a title.")]
        [StringLength(120, ErrorMessage = "Keep the title under 120 characters.")]
        public string Title { get; set; } = "";
        public CourseLevel Level { get; set; }
        public string Status { get; set; } = "draft";
    }

    public async Task OnGetAsync() => await LoadAsync();

    private async Task LoadAsync()
    {
        // Level is stored as text, so sort in C# (Beginner → Advanced), like /Courses
        Courses = (await _db.Courses.ToListAsync()).OrderBy(c => c.Level).ThenBy(c => c.Title).ToList();
        LessonCounts = await _db.Videos.GroupBy(v => v.CourseId).ToDictionaryAsync(g => g.Key, g => g.Count());
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        Input.Title = Input.Title?.Trim() ?? "";
        if (!Enum.IsDefined(Input.Level))
            ModelState.AddModelError("Input.Level", "Choose a level from the list.");
        if (!CourseCatalogue.CourseStatuses.Contains(Input.Status))
            ModelState.AddModelError("Input.Status", "Choose a status from the list.");
        // Same title check as the catalogue import: case and spaces don't count
        var key = Input.Title.ToLowerInvariant();
        if ((await _db.Courses.Select(c => c.Title).ToListAsync()).Any(t => t.Trim().ToLowerInvariant() == key))
            ModelState.AddModelError("Input.Title", "A course with this title already exists.");

        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var course = new Course { Title = Input.Title, Level = Input.Level, Status = Input.Status };
        _db.Courses.Add(course);
        await _db.SaveChangesAsync();
        Message = $"Course \"{course.Title}\" added. Add its lessons below.";
        return RedirectToPage("/Admin/Course", new { id = course.Id });
    }
}
