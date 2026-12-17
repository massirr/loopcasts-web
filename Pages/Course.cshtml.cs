using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

// /Courses/{id} (#165): what a course holds before you buy it: its lessons' titles and lengths. Public, so live
// courses only, live lessons only, and never a video or a lesson text (those stay behind /Lesson's access check).
public class CourseModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;

    public CourseModel(AppDbContext db, UserManager<IdentityUser> users)
    {
        _db = db;
        _users = users;
    }

    public Course Course { get; set; } = null!;
    /// Duplicate purchases: null = you can't watch it (Buy); true/false = you can, with or without lessons yet.
    public bool? Open { get; set; }
    public List<Video> Lessons { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var course = await _db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.Status == "live");
        if (course is null) return NotFound();
        Course = course;
        Lessons = await _db.Videos.AsNoTracking().Where(v => v.CourseId == id && v.Status == VideoStatus.Live)
            .OrderBy(v => v.Position).ToListAsync();
        var open = await CustomerData.OpenCoursesAsync(_db, await CustomerData.LoginEmailAsync(User, _users), [id]);
        Open = open.TryGetValue(id, out var hasLessons) ? hasLessons : null;
        return Page();
    }
}
