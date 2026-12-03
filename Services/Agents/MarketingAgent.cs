using System.Globalization;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #102: Yasmine's agent. On or after the first Monday of a month (once that month) it drafts the newsletter from the
/// courses published since the last one, a lesson to try and the real plan prices (Plans, incl. VAT), and proposes it:
/// Yasmine or an Admin approves (or edits it on Admin › Newsletter), then #87 sends it to confirmed subscribers only.
/// A week after a newsletter went out it mails her the numbers and one suggestion, written by rules. It never sends.
/// </summary>
public static class MarketingAgent
{
    public const string Key = "marketing", SendAction = "newsletter.send";
    public const int MaxCourses = 6;

    public static readonly AgentDef Definition = new(
        Key, "Marketing agent", StaffService.Marketing, "Yasmine El Amrani",
        "Draft the monthly newsletter from the courses we published, one lesson to try and our real prices. Warm and " +
        "short, like five people writing to friends; no hype, no invented numbers. A week after it went out, tell " +
        "Yasmine how it did and one thing to try next month. Nothing goes out until Yasmine approves.",
        new(DailyAt: new TimeOnly(9, 30)), [SendAction], RunAsync);

    /// What a newsletter is made of. Month = the proposal's target ("2026-12"): one draft a month.
    public record Material(string Month, DateOnly Since, List<Course> Courses, int More, string? Tip);

    // ---- the run --------------------------------------------------------------------------------------------------

    private static async Task RunAsync(AgentContext ctx)
    {
        await ReportResultsAsync(ctx);

        var today = Schedule.Today(ctx.NowUtc);
        // the schedule waits for the first Monday; a person who presses Run now or Dry run (a demo) gets it that day
        if (ctx.Trigger == "schedule" && today < FirstMonday(today))
        {
            ctx.Log($"The newsletter is drafted from the first Monday of the month ({FirstMonday(today):dd/MM/yyyy}).");
            return;
        }
        if (await AlreadyAsync(ctx.Db, today) is { } already)
        {
            ctx.Log(already);
            return;
        }
        var (material, why) = await GatherAsync(ctx.Db, ctx.NowUtc);
        ctx.Log(why);
        if (material is null) return;
        ctx.Handled++;
        ctx.Log($"Courses: {string.Join(", ", material.Courses.Select(c => c.Title))}{(material.More > 0 ? $" and {material.More} more" : "")}. {material.Tip}");
        // only the greeting goes through the AI polish: course names, the lesson and the prices stay as the code wrote them
        var opening = await ctx.TextAsync(Opening, 300);
        // one plain sentence or two: a polish that brings in a number ("50% off"), a link or more lines isn't used
        if (opening.Any(char.IsDigit) || opening.Contains('€') || opening.Contains('\n') || opening.Contains("http"))
        {
            ctx.Log("The polished opening had a number, a link or more lines in it: the template's opening is used.");
            opening = Opening;
        }
        await ctx.ProposeAsync(SendAction, material.Month, JsonSerializer.Serialize(Compose(material, opening, ctx.SiteUrl)), why);
    }

    /// One newsletter a month: null = none went out this month and no draft of it waits or was turned down. A draft that
    /// failed, expired or wasn't sent (n8n down) is drafted again. The run and the MCP tool propose_newsletter ask this.
    public static async Task<string?> AlreadyAsync(AppDbContext db, DateOnly today)
    {
        var month = today.ToString("yyyy-MM");
        if (await db.Proposals.AnyAsync(p => p.Type == SendAction && p.Target == month
                && (p.Status == ProposalStatus.Pending || p.Status == ProposalStatus.Rejected)))
            return $"The newsletter of {MonthName(month)} was drafted already (Admin › Approvals).";
        var monthStart = Schedule.StartUtc(new DateOnly(today.Year, today.Month, 1));
        return await db.SentNewsletters.AnyAsync(n => n.SentAt >= monthStart)
            ? $"A newsletter went out in {MonthName(month)} already: no draft." : null;
    }

    public static DateOnly FirstMonday(DateOnly day)
    {
        var first = new DateOnly(day.Year, day.Month, 1);
        return first.AddDays(((int)DayOfWeek.Monday - (int)first.DayOfWeek + 7) % 7);
    }

    public static string MonthName(string month) =>
        DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    /// The courses published since the last newsletter (the first time: the last 31 days) and a lesson to try.
    /// Null + why = nothing new to tell (criterion 2). Also used by the MCP tool propose_newsletter.
    public static async Task<(Material? Material, string Why)> GatherAsync(AppDbContext db, DateTime nowUtc)
    {
        var today = Schedule.Today(nowUtc);
        var last = await db.SentNewsletters.MaxAsync(n => (DateTime?)n.SentAt);
        var since = last is { } at ? Schedule.Today(at) : today.AddDays(-31);
        var courses = await db.Courses.AsNoTracking()
            .Where(c => c.Status == "live" && c.PublishedOn > since && c.PublishedOn <= today)
            .OrderBy(c => c.PublishedOn).ThenBy(c => c.Id).ToListAsync();
        if (courses.Count == 0)
            return (null, $"No course published since {since:dd/MM/yyyy}{(last is null ? "" : " (the last newsletter)")}: nothing new to tell, no draft.");

        // the lesson to try: the first lesson of the newest course that has one; else of any live course
        var ids = courses.Select(c => c.Id).ToList();
        var lessons = db.Videos.AsNoTracking().Include(v => v.Course).Where(v => v.Status == VideoStatus.Live && v.Course!.Status == "live");
        var lesson = await lessons.Where(v => ids.Contains(v.CourseId)).OrderByDescending(v => v.Course!.PublishedOn).ThenBy(v => v.Position).FirstOrDefaultAsync()
            ?? await lessons.OrderByDescending(v => v.Course!.PublishedOn).ThenBy(v => v.Position).FirstOrDefaultAsync();
        var tip = lesson is null ? null
            : $"Try “{lesson.Title}”, lesson {lesson.Position} of {lesson.Course!.Title} ({Math.Max(1, (lesson.DurationSeconds + 30) / 60)} min).";
        var month = today.ToString("yyyy-MM");
        return (new(month, since, courses.Take(MaxCourses).ToList(), Math.Max(0, courses.Count - MaxCourses), tip),
            $"{courses.Count} course(s) published since {since:dd/MM/yyyy}.");
    }

    /// The greeting: no names, no numbers (the AI polish may rewrite only this).
    public const string Opening = "Hi! Here is what is new at LoopCasts: the courses we published, a lesson to try, and how to start.";

    /// The newsletter as plain text. Prices from Plans, incl. Belgian VAT (the Pricing page shows the same).
    public static Newsletter.Draft Compose(Material m, string opening, string siteUrl)
    {
        var first = m.Courses[0].Title;
        var subject = m.Courses.Count + m.More == 1 ? $"New at LoopCasts: {first}" : $"New at LoopCasts: {first} and {m.Courses.Count + m.More - 1} more";
        if (subject.Length > Newsletter.SubjectMax) subject = subject[..(Newsletter.SubjectMax - 1)] + "…";
        List<string> text = [opening, "", "New courses"];
        text.AddRange(m.Courses.Select(c => $"- {c.Title} ({string.Join(", ", new[] { c.Level.ToString(),
            c.VideoCount > 0 ? $"{c.VideoCount} videos" : null, c.DurationText }.Where(x => x is not null))})"));
        if (m.More > 0) text.Add($"- and {m.More} more on the site");
        text.Add($"All courses: {siteUrl}/Courses");
        if (m.Tip is not null) text.AddRange(["", "A lesson to try", m.Tip]);
        text.AddRange(["", "Start today", Prices(), $"{siteUrl}/Pricing", "", "Learn automation. Stop doing boring work.", "The LoopCasts team, Ghent"]);
        return new(subject, string.Join("\n", text));
    }

    public static string Prices()
    {
        string Euro(string code) => $"€{VatCalculator.ConsumerPrice(Plans.Find(code)!.Price):0.00}";
        var team = Plans.Find("team")!;
        var single = Plans.Find("single") is null ? null   // the cheapest level, like "from" on the Pricing page
            : $"€{VatCalculator.ConsumerPrice(Enum.GetValues<CourseLevel>().Min(Plans.SingleCoursePrice)):0.00}";
        return $"{Plans.Find("monthly")!.Name}: {Euro("monthly")} a month. {Plans.Find("yearly")!.Name}: {Euro("yearly")} a year. " +
            $"{team.Name} for {team.Seats} people: {Euro("team")} a year." + (single is null ? "" : $" One course: from {single}.") +
            " Prices incl. 21% VAT.";
    }

    // ---- a week later: how it did, and one suggestion ---------------------------------------------------------------

    private static async Task ReportResultsAsync(AgentContext ctx)
    {
        var due = ctx.NowUtc - Newsletter.StatsWindow;
        foreach (var s in (await Newsletter.StatsAsync(ctx.Db)).Where(s => s.SentAt <= due && s.SentAt >= due.AddDays(-28)).OrderBy(s => s.SentAt))
        {
            var subject = $"Newsletter results: {s.Subject} ({s.SentAt:dd/MM/yyyy})";
            if (await ctx.ReportedAsync(subject)) continue;
            ctx.Handled++;
            var lines = new[] { $"Sent to {s.Sent} subscriber(s) on {s.SentAt:dd/MM/yyyy}.",
                $"{s.Unsubscribed} unsubscribed in the week after.", $"Next month: {Suggestion(s.Sent, s.Unsubscribed)}" };
            foreach (var line in lines) ctx.Log(line);
            await ctx.ReportAsync(subject, string.Join("\n", [$"How \"{s.Subject}\" did:", "", .. lines, "",
                "Admin › Newsletter has every newsletter; the next draft waits in Admin › Approvals."]));
        }
    }

    /// One suggestion from the numbers (rules, not invented): the first rule that fits.
    public static string Suggestion(int sent, int unsubscribed) =>
        unsubscribed > 0 && unsubscribed * 20 >= sent ? "5% or more unsubscribed: keep it shorter and put one course first."
        : sent < 10 ? "Few subscribers yet: point customers to the newsletter in the footer, for example in your next social post."
        : unsubscribed == 0 ? "Nobody unsubscribed: keep the same length, and add a second lesson to try."
        : "Keep the format, and try a subject that names the course people asked about most.";

    // ---- the newsletter.send action (Approvals catalogue) --------------------------------------------------------------

    /// When proposed: the text. When approved (a stored proposal) also: nothing went out since it was drafted (a newsletter
    /// sent by hand meanwhile isn't followed by a second one), and someone is there to get it.
    public static async Task<string?> CheckSendAsync(AppDbContext db, Proposal p)
    {
        if (Newsletter.ParseDraft(p.Payload) is not { } d) return "The draft is empty.";
        var problem = Newsletter.Problem(d.Subject, d.Text);
        if (problem is not null || p.Id == 0) return problem;   // Id 0 = being proposed (AlreadyAsync asked the rest)
        if (await db.SentNewsletters.AnyAsync(n => n.SentAt >= p.CreatedAt))
            return "A newsletter went out after this draft was made: it isn't sent a second time.";
        return (await Newsletter.RecipientsAsync(db)).Count == 0 ? "Nobody to send it to yet: no confirmed subscribers." : null;
    }

    public static Task<string> RunSendAsync(AppDbContext db, Proposal p, IServiceProvider _) =>
        Task.FromResult("Approved: it goes to the confirmed subscribers now (the audit log says how many). If n8n doesn't " +
            "take it, the audit log says so and the agent drafts it again on its next run.");

    public static Task<string> DescribeSendAsync(AppDbContext db, string target) =>
        Task.FromResult(target.Length == 7 && DateOnly.TryParseExact(target + "-01", "yyyy-MM-dd", out _) ? $"The newsletter of {MonthName(target)}" : $"Newsletter {target}");

    /// Sends it (#87: only confirmed subscribers, each with their own unsubscribe link). A refusal is audited.
    public static async Task AfterSendAsync(IServiceProvider services, Proposal p)
    {
        var db = services.GetRequiredService<AppDbContext>();
        string? problem;
        try
        {
            var d = Newsletter.ParseDraft(p.Payload)!;
            problem = (await services.GetRequiredService<Newsletter>().SendAsync(d.Subject, d.Text, p.DecidedBy ?? "system", DateTime.UtcNow)).Error;
        }
        catch (Exception ex)
        {
            services.GetRequiredService<ILogger<Approvals>>().LogError(ex, "Proposal {Id}: sending the newsletter failed", p.Id);
            db.ChangeTracker.Clear();
            problem = "Sending failed: the details are in the site log.";
        }
        if (problem is not null) await Audit.WriteAsync(db, "system", "proposal.failed", $"proposal {p.Id}", $"Approved, but not sent: {problem}");
    }

    public static IReadOnlyList<string> Details(Proposal p) =>
        Newsletter.ParseDraft(p.Payload) is { } d ? [$"Subject: {d.Subject}", "Plain text, to the confirmed subscribers, each with their own unsubscribe link."] : [];

    public static string? Preview(Proposal p) => Newsletter.ParseDraft(p.Payload)?.Text;

    public static string EditPage(Proposal p) => $"/Admin/Newsletter?draft={p.Id}";
}
