using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

// /Lesson/{courseId}/{n} — one lesson of a course with the illustrated AI presenter (#62).
// [Authorize] = not logged in → login. Access is checked here on every request (CustomerData.CanWatchAsync),
// not only by hiding links: a member without an active account for this course gets the no-access message (403).
[Authorize]
public class LessonModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;

    public LessonModel(AppDbContext db, UserManager<IdentityUser> users)
    {
        _db = db;
        _users = users;
    }

    public Course Course { get; set; } = null!;
    public List<Video> Lessons { get; set; } = [];
    public Video Lesson { get; set; } = null!;
    public int Number { get; set; }
    public bool NoAccess { get; set; }
    public List<(int At, string Title)> Chapters { get; set; } = [];

    public async Task<IActionResult> OnGetAsync(int courseId, int n = 1)
    {
        var isAdmin = StaffService.MayOpen(User, "/Admin/Course");   // #90: Content (and Admin) may preview drafts
        // Drafts are not for members yet; retired courses stay open for the people who bought them
        var course = await _db.Courses.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == courseId && (isAdmin || c.Status != "draft"));
        if (course is null) return NotFound();
        Course = course;

        if (!isAdmin && !await CustomerData.CanWatchAsync(_db, (await _users.GetUserAsync(User))?.Email, courseId))
        {
            NoAccess = true;
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return Page();   // only the course title (public on /Courses anyway), no lessons
        }

        Lessons = await _db.Videos.AsNoTracking().Where(v => v.CourseId == courseId).OrderBy(v => v.Position).ToListAsync();
        if (n < 1 || n > Lessons.Count) return NotFound();
        Number = n;
        Lesson = Lessons[n - 1];
        Chapters = CourseCatalogue.ParseChapters(Lesson.Chapters);
        return Page();
    }
}
