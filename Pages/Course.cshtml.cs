using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

// /Courses/{id} (#165): what a course holds before you buy it: its lessons' titles and lengths. Public, so live
// courses only, live lessons only, and never a video or a lesson text (those stay behind /Lesson's access check).
public class CourseModel : PageModel
{
    private readonly AppDbContext _db;
    public CourseModel(AppDbContext db) => _db = db;

    public Course Course { get; set; } = null!;
    public List<Video> Lessons { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var course = await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.Status == "live");
        if (course is null) return NotFound();
        Course = course;
        Lessons = await _db.Videos.AsNoTracking().Where(v => v.CourseId == id && v.Status == VideoStatus.Live)
            .OrderBy(v => v.Position).ToListAsync();
        return Page();
    }
}
