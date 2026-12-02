using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// /Admin (#92): the dashboard every staff member opens on. What it shows follows StaffService.MayOpen (Dashboard.cs).
public class IndexModel : PageModel
{
    private readonly Dashboard _dashboard;
    public IndexModel(Dashboard dashboard) => _dashboard = dashboard;

    public Dashboard.View View { get; set; } = new([], []);

    public async Task OnGetAsync() => View = await _dashboard.LoadAsync(User, DateTime.UtcNow);
}
