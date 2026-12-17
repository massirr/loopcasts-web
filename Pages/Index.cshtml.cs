using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

public class IndexModel : PageModel
{
    private readonly AppDbContext _db;
    private readonly UserManager<IdentityUser> _users;

    public IndexModel(AppDbContext db, UserManager<IdentityUser> users)
    {
        _db = db;
        _users = users;
    }

    public List<Course> Courses { get; set; } = [];

    // The six newest live courses; the rest is on /Courses
    public async Task OnGetAsync()
    {
        var live = await _db.Courses.Where(c => c.Status == "live").ToListAsync();
        Courses = live.OrderByDescending(c => c.PublishedOn).Take(6).ToList();
        ViewData["ManyInstructors"] = live.Select(c => c.Instructor).Distinct().Count() > 1;
        // Duplicate purchases: courses this login can already watch show "Watch lessons" instead of Buy (_CourseCard)
        ViewData["OpenCourses"] = await CustomerData.OpenCoursesAsync(_db, await CustomerData.LoginEmailAsync(User, _users), Courses.Select(c => c.Id));
    }
}
