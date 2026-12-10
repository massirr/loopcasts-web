using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Pages;

public class CoursesModel : PageModel
{
    private readonly AppDbContext _db;

    // Dependency injection: ASP.NET sees that this page needs an AppDbContext
    // and passes the one we registered in Program.cs.
    public CoursesModel(AppDbContext db) => _db = db;

    public List<Course> Courses { get; set; } = [];
    public int Live { get; set; }
    public decimal SinglePrice => Plans.Find("single")?.Price ?? 0;

    // #165: search and level filter are GET parameters (?q=…&level=Beginner), checked here; unknown level = all
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    [BindProperty(SupportsGet = true)] public string? Level { get; set; }

    public async Task OnGetAsync()
    {
        // SQL: SELECT * FROM Courses WHERE Status = 'live'
        var live = await _db.Courses
            .Where(c => c.Status == "live")
            .ToListAsync();

        Live = live.Count;
        Q = Input.Search(Q);
        if (!Enum.TryParse<CourseLevel>(Level, true, out var level) || !Enum.IsDefined(level)) Level = null;

        // Filter and sort in C# (after loading, ~60 rows): Level is stored as text in the database,
        // so sorting there would be alphabetical (Advanced, Beginner, ...).
        Courses = live
            .Where(c => Q is null || c.Title.Contains(Q, StringComparison.OrdinalIgnoreCase))
            .Where(c => Level is null || c.Level == level)
            .OrderBy(c => c.Level)
            .ThenBy(c => c.Title)
            .ToList();
        // "Recorded by …" only when there is more than one instructor (loopcasts-ui §6); read by _CourseCard
        ViewData["ManyInstructors"] = live.Select(c => c.Instructor).Distinct().Count() > 1;
    }
}
