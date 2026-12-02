using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: the first agent, for Pieter (Content). Every morning it looks for draft courses whose lessons are all live
/// and proposes to publish them (#91: Pieter or Marieke approves in Admin › Approvals). It never publishes itself.
/// #100 extends this agent with lesson outlines for empty courses.
/// </summary>
public static class ContentAgent
{
    public static readonly AgentDef Definition = new(
        Key: "content",
        Name: "Content agent",
        Department: StaffService.Content,
        Owner: "Pieter Claes",
        Instructions: "Every morning, find draft courses that already have all their lessons and ask Pieter whether they "
            + "can go live. Write one short, friendly and factual sentence: the title, the number of lessons and the "
            + "total length. No marketing words.",
        Trigger: new(DailyAt: new TimeOnly(8, 0)),
        Actions: ["course.publish"],
        Run: RunAsync);

    private static async Task RunAsync(AgentContext ctx)
    {
        // Not again while one waits, nor for a week after Pieter said no (or let it expire): a "no" isn't asked daily
        var weekAgo = ctx.NowUtc.AddDays(-Approvals.DaysValid);
        var asked = await ctx.Db.Proposals
            .Where(p => p.Type == "course.publish" && (p.Status == ProposalStatus.Pending
                || ((p.Status == ProposalStatus.Rejected || p.Status == ProposalStatus.Expired) && p.DecidedAt >= weekAgo)))
            .Select(p => p.Target).ToListAsync();
        var ready = await ctx.Db.Courses.AsNoTracking()
            .Where(c => c.Status == "draft" && c.Videos.Any() && c.Videos.All(v => v.Status == VideoStatus.Live))
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Title, Lessons = c.Videos.Count, Seconds = c.Videos.Sum(v => v.DurationSeconds) })
            .ToListAsync();

        foreach (var course in ready)
        {
            if (asked.Contains(course.Id.ToString()))
            {
                ctx.Log($"\"{course.Title}\" is waiting for approval or was declined this week.");
                continue;
            }
            ctx.Handled++;
            var minutes = Math.Max(1, (int)Math.Round(course.Seconds / 60.0));
            var lessons = course.Lessons == 1 ? "1 lesson" : $"{course.Lessons} lessons";
            var reason = await ctx.TextAsync($"\"{course.Title}\" is still a draft but has {lessons} ({minutes} min). Ready to go live?");
            await ctx.ProposeAsync("course.publish", course.Id.ToString(), "", reason);
        }
        if (ready.Count == 0) ctx.Log("No draft course with all its lessons live.");
    }
}
