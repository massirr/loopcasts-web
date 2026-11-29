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
        // #84: the rules live in CourseCatalogue (shared with the MCP tools)
        var flagged = ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key).ToHashSet();   // by [Required] etc.
        foreach (var p in await CourseCatalogue.CheckCourseAsync(_db, Input.Title, Input.Level, Input.Status))
            if (!flagged.Contains($"Input.{p.Field}"))
                ModelState.AddModelError($"Input.{p.Field}", p.Message);
        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var course = (await CourseCatalogue.AddCourseAsync(_db, Input.Title, Input.Level, Input.Status)).Course!;
        Message = $"Course \"{course.Title}\" added. Add its lessons below.";
        return RedirectToPage("/Admin/Course", new { id = course.Id });
    }
}
