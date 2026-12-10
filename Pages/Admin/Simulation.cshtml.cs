using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace LoopCastsWeb.Pages.Admin;

// Admin › Simulation (#147, ADR 0007): Admin only (not in StaffService.PageDepartments). Start, Stop and Remove are
// checked by the Simulation service (pace and minutes from its own lists) and audited here.
public class SimulationModel(AppDbContext db, Simulation simulation, UserManager<IdentityUser> users, ILogger<SimulationModel> logger) : PageModel
{
    public Simulation.Run? Running { get; private set; }
    public List<string> Recent { get; private set; } = [];
    public Simulation.Counts Made { get; private set; } = new(0, 0, 0, 0, 0);

    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync()
    {
        (Running, Recent) = (simulation.Current, simulation.Recent);
        Made = await Simulation.CountAsync(db);
    }

    public async Task<IActionResult> OnPostStartAsync(Simulation.Pace pace, int minutes)
    {
        if (simulation.Start(pace, minutes, Audit.Who(User), DateTime.UtcNow) is { } error) Error = error;
        else
        {
            try { await Audit.WriteAsync(db, Audit.Who(User), "simulation.started", "", $"{pace}, {minutes} minutes"); }
            catch { simulation.Stop(); throw; }   // never a run without its audit line
            Message = $"The simulation runs for {minutes} minutes. Watch Office, Approvals and Tickets.";
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostStopAsync()
    {
        if (simulation.Stop())
        {
            await Audit.WriteAsync(db, Audit.Who(User), "simulation.stopped", "", "Stopped by hand.");
            Message = "The simulation stopped. What it made stays until you remove it.";
        }
        return RedirectToPage();
    }

    /// #163: the refund flow's start; the agents take it from there (the Office shows each step).
    public async Task<IActionResult> OnPostRefundAsync()
    {
        Simulation.Step step;
        try { step = await simulation.RefundCustomerAsync(HttpContext.RequestServices, DateTime.UtcNow); }
        catch (Exception ex)   // review #163: like a failed step, never a 500; Remove cleans up a half-made customer
        {
            logger.LogWarning(ex, "The refund customer failed");
            Error = "The refund customer couldn't be made. Try again in a moment.";
            return RedirectToPage();
        }
        _ = HttpContext.RequestServices.GetService<AgentRunner>()?.Raise(CustomerServiceAgent.Event);   // like the contact form
        await Audit.WriteAsync(db, Audit.Who(User), "simulation.refund", "", step.Line);
        Message = $"{step.Line} Watch the Office: you decide the refund under \"Waiting for you\".";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        bool stopped;
        Simulation.Counts removed;
        try { (stopped, removed) = await simulation.StopAndRemoveAsync(db, users); }   // a running one stops first
        catch (Exception ex)   // the transaction rolled back: nothing was deleted
        {
            logger.LogError(ex, "Removing simulated data failed");
            Error = "Removing failed, so nothing was deleted. Try again in a moment.";
            return RedirectToPage();
        }
        var words = Simulation.Words(removed);
        await Audit.WriteAsync(db, Audit.Who(User), "simulation.removed", "", (stopped ? "Stopped; " : "") + words);
        Message = (stopped ? "Stopped the simulation and removed " : "Removed ") + words + ".";
        return RedirectToPage();
    }
}
