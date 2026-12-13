namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #99: Marieke's agent. Every morning it explains each Stripe mismatch (Admin › Finance) in plain words and proposes
/// the one fix the site has: a Stripe payment whose order stayed unpaid → mark the order paid (Finance approves, then
/// the normal invoice + access rules run). Once a week (normally Monday 08:00) it mails Finance a summary of last week,
/// with the week before and the same week a year earlier: the numbers of Admin › Finance, written by code. It never
/// moves money: refunds and credit notes stay with a person.
/// </summary>
public static class FinanceAgent
{
    public static readonly AgentDef Definition = new(
        Key: "finance",
        Name: "Finance check",
        Department: StaffService.Finance,
        Checks: "Differences between Stripe and the invoices; one the site can fix opens a case. A weekly summary on Monday.",
        Instructions: "Every morning and after each Stripe sync, explain each difference between Stripe and the invoices in plain words, and put "
            + "the ones the site can fix on the board for Finance. On Monday, send Marieke a short summary of last week. Friendly, short and "
            + "factual; never promise or move money.",
        Trigger: new(DailyAt: new TimeOnly(8, 0), OnEvents: [StripeSynced]),   // the summary: first run after a week ended
        Actions: ["order.markpaid"],
        Run: RunAsync);

    /// #136: a Stripe sync finished (Sync now, or the background sync): new mismatches get explained at once.
    public const string StripeSynced = "StripeSynced";

    private static async Task RunAsync(AgentContext ctx)
    {
        var mismatches = await ExplainAsync(ctx);
        var week = await Finance.WeekAsync(ctx.Db, ctx.NowUtc);
        var lines = Finance.Lines(week);
        foreach (var line in lines.Concat(week.Highlights)) ctx.Log(line);   // every run shows the week (a demo too)
        var subject = $"LoopCasts finance, week {Finance.WeekName(week.Monday)}";
        if (await ctx.ReportedAsync(subject))
        {
            ctx.Log($"The summary of week {Finance.WeekName(week.Monday)} was mailed before.");
            return;
        }
        ctx.Handled++;
        // only this sentence goes through the AI polish; every number below stays exactly as the code wrote it
        var trend = week.Now.ExclVat > week.Before.ExclVat ? "higher than" : week.Now.ExclVat < week.Before.ExclVat ? "lower than" : "the same as";
        var intro = await ctx.TextAsync($"Good morning. Here is last week in numbers: income was {trend} the week before"
            + (mismatches.Count == 0 ? ", and Stripe matches the invoices." : ", and some Stripe payments need a look."), 300);

        List<string> text = [intro, "", $"Week {Finance.WeekName(week.Monday)}", .. lines.Select(l => "- " + l)];
        if (week.Highlights.Count > 0) text.AddRange(["", "Worth a look:", .. week.Highlights.Select(h => "- " + h)]);
        if (mismatches.Count > 0) text.AddRange(["", "Stripe vs invoices:", .. mismatches.Select(m => "- " + m)]);
        text.AddRange(["", "Admin › Finance has the details; proposed fixes wait in Admin › Approvals."]);
        await ctx.ReportAsync(subject, string.Join("\n", text));
    }

    /// Each mismatch with its likely cause; for a payment whose order is unpaid, a proposal (not twice, and not again
    /// for a week after Marieke said no). Returns the lines for the summary.
    private static async Task<List<string>> ExplainAsync(AgentContext ctx)
    {
        var asked = await ctx.AskedAsync("order.markpaid");
        var lines = new List<string>();
        foreach (var m in await Finance.MismatchesAsync(ctx.Db))
        {
            ctx.Handled++;
            var (cause, fix) = await Finance.CauseAsync(ctx.Db, m);
            var line = $"{Finance.Label(m.Problem)}: {m.Text} {cause}";
            ctx.Log(line);
            if (fix is { } order)
            {
                if (asked.Contains(order.ToString())) line += " (On the board for Finance, or closed this week.)";
                else line += (await ctx.OpenCaseAsync("order.markpaid", order.ToString(), "", $"{m.Text} {cause}")).Error is { } refused
                    ? $" (No case: {refused})" : ctx.DryRun ? " (Dry run: a case for Finance would be opened.)"
                    : " (On the board for Finance: the Finance agent marks it paid.)";
            }
            lines.Add(line);
        }
        return lines;
    }
}
