using System.Text.Json;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #106: the Coder agent (Tom, IT). Turns the app's own problems into GitHub issues and keeps the board tidy, always as
/// a proposal (ADR 0006): Tom or an Admin approves, then the site does it on GitHub (the github.* actions below).
/// Problems: an agent's last run failed, the security check has a High finding, a ticket looks like a bug, the Stripe
/// sync failed. Board: a closed issue whose card isn't in Done, open issues with the same title, issues nobody touched
/// for 60 days. Never: an item the roadmap (#103) mentions, personal data in an issue (the repo is public).
/// No GitHub:Token = it still reads the public repo, and only lists what it would propose in its run log.
/// </summary>
public static partial class CoderAgent
{
    public const string Key = "coder";
    public const string AgentFailed = "AgentFailed", SecurityHigh = "SecurityHigh", StripeSyncFailed = "StripeSyncFailed";
    public const string IssueAction = "github.issue", DoneAction = "github.done", CloseAction = "github.close";
    public const int PerRun = 5, StaleDays = 60, SignalDays = 7;

    public static readonly AgentDef Definition = new(
        Key, "Coder agent", StaffService.IT, "Tom Verhaeghe",
        "Turn the app's problems into GitHub issues in our user-story format, and keep the board tidy: closed issues to " +
        "Done, duplicates and long-forgotten issues closed with a reason. Never touch what the roadmap (#103) mentions. " +
        "No customer names, e-mail addresses or ticket text in an issue: the repo is public. Every change waits for Tom or an Admin.",
        new(DailyAt: new TimeOnly(9, 0), OnEvents: [AgentFailed, SecurityHigh, StripeSyncFailed, CustomerServiceAgent.Event]),
        [IssueAction, DoneAction, CloseAction], RunAsync);

    /// A new issue to propose. Source = where it came from: the proposal's target, and a hidden marker in the issue
    /// (so the same problem isn't proposed again while its issue is open, whatever the title became).
    public record Problem(string Source, GitHub.Draft Draft, string Why);
    /// What a close proposal says: a duplicate of an older issue, or stale.
    public record Closing(string Kind, int? Of = null);

    public static string Marker(string source) => $"<!-- loopcasts-source: {source} -->";

    // ---- the run --------------------------------------------------------------------------------------------------

    private static async Task RunAsync(AgentContext ctx)
    {
        var problems = await ProblemsAsync(ctx.Db, ctx.NowUtc);
        // an event (a new ticket) that made no problem: no GitHub reads (60 an hour without a token); the board waits for 09:00
        if (problems.Count == 0 && ctx.Trigger.StartsWith("event "))
        {
            ctx.Log("No new problems. The board is checked on the daily run.");
            return;
        }
        var github = await ctx.ReadGitHubAsync();
        if (github is null)
        {
            ctx.Log("GitHub is off or didn't answer: nothing proposed (without the open issues there is no duplicate check).");
            return;
        }
        if (!github.CanWrite) ctx.Log("No GitHub token (GitHub:Token): the board isn't read, and what it would propose is only listed here.");
        else if (github.Board is null) ctx.Log("The board couldn't be read (GitHub:Project, or the token can't read projects): no moves to Done.");

        var todo = new List<(string Type, string Target, string Payload, string Reason)>();
        foreach (var p in problems)
        {
            ctx.Handled++;
            if (github.Open.FirstOrDefault(i => SameIssue(i, p.Draft, p.Source)) is { } open) ctx.Log($"{p.Source}: already open as #{open.Number}.");
            else todo.Add((IssueAction, p.Source, JsonSerializer.Serialize(p.Draft), p.Why));
        }
        foreach (var card in github.Board?.Cards.Where(c => c.Closed && c.Status != GitHub.Done) ?? [])
        {
            ctx.Handled++;
            todo.Add((DoneAction, card.Issue.ToString(), "", $"Issue #{card.Issue} is closed, but its card is in \"{card.Status ?? "no column"}\"."));
        }
        var closing = new HashSet<int>();
        foreach (var same in github.Open.GroupBy(i => Plain(i.Title)).Where(g => g.Count() > 1))
        {
            var keep = same.Min(i => i.Number);
            foreach (var dup in same.Where(i => i.Number != keep && !github.RoadmapItems.Contains(i.Number) && closing.Add(i.Number)))
            {
                ctx.Handled++;
                todo.Add((CloseAction, dup.Number.ToString(), JsonSerializer.Serialize(new Closing("duplicate", keep)), $"Same title as #{keep}, which is older."));
            }
        }
        foreach (var old in github.Open.Where(i => i.UpdatedAt < ctx.NowUtc.AddDays(-StaleDays) && !i.Labels.Contains("epic")
                     && !github.RoadmapItems.Contains(i.Number) && closing.Add(i.Number)))
        {
            ctx.Handled++;
            todo.Add((CloseAction, old.Number.ToString(), JsonSerializer.Serialize(new Closing("stale")),
                $"Nobody changed it since {old.UpdatedAt:dd/MM/yyyy} ({StaleDays}+ days) and the roadmap doesn't mention it."));
        }

        var asked = new Dictionary<string, List<string>>();
        foreach (var type in Definition.Actions) asked[type] = await ctx.AskedAsync(type);
        var sent = 0;
        foreach (var (type, target, payload, reason) in todo)
        {
            if (asked[type].Contains(target)) { ctx.Log($"{type} {target}: asked before (waiting, or declined this week)."); continue; }
            if (sent++ == PerRun) { ctx.Log($"More to propose: the next run goes on ({PerRun} a run)."); break; }
            if (github.CanWrite) await ctx.ProposeAsync(type, target, payload, reason);
            else ctx.Log($"Would propose {type} {target}: {reason}");
        }
        if (todo.Count == 0) ctx.Log("Nothing to do: no new problems, and the board is tidy.");
    }

    // ---- the app's problems → issue drafts (no personal data: ids, agent names, rule names, admin pages) -------------

    public static async Task<List<Problem>> ProblemsAsync(AppDbContext db, DateTime nowUtc)
    {
        var since = nowUtc.AddDays(-SignalDays);
        var list = new List<Problem>();

        foreach (var agent in AgentRunner.All.Where(a => a.Key != Key))   // its LAST run failed (one fixed since is no issue)
        {
            var last = await db.AgentRuns.AsNoTracking().Where(r => r.Agent == agent.Key && r.StartedAt >= since)
                .OrderByDescending(r => r.Id).FirstOrDefaultAsync();
            if (last?.Status != AgentRunStatus.Failed) continue;
            var error = FailedWith().Match(last.Log) is { Success: true } m ? m.Groups[1].Value : "an error";   // the type, never the message
            list.Add(new($"agent-failed:{agent.Key}", Story($"Fix: the {agent.Name} fails its runs",
                "Tom (IT)", $"the {agent.Name} to run without failing", $"its work for {agent.Department} doesn't stop",
                [$"The cause of the {error} in its run of {last.StartedAt:dd/MM/yyyy HH:mm} UTC is found (site log)",
                    "A test covers it", "Its next run in Admin › Agents is ok"],
                "In the app: Admin › Agents › Recent runs (`/Admin/Agents`).", $"agent-failed:{agent.Key}"),
                $"The {agent.Name}'s last run failed ({error})."));
        }

        var high = (await SecurityAgent.FindAsync(db, nowUtc)).Count(f => f.Severity == SecurityAgent.Severity.High);
        if (high > 0)
            list.Add(new("security:high", Story("Follow up the security check's high findings", "Tom (IT)",
                "the daily security check to be all clear again", "no forgotten access or locked staff login stays unnoticed",
                ["Each high finding of the latest security check is solved or explained", "The next check has no high findings"],
                "The details stay in the app (Admin › Agents › Security agent, `/Admin/Agents`): this repo is public.", "security:high"),
                $"The security check has {high} high finding(s)."));

        var tickets = await db.Tickets.AsNoTracking().Include(t => t.Messages)
            .Where(t => t.Status != TicketStatus.Closed && t.CreatedAt >= since).OrderBy(t => t.Id).ToListAsync();
        foreach (var t in tickets.Where(t => LooksLikeBug($"{t.Subject}\n{string.Join("\n", t.Messages.Where(m => !m.FromStaff).Select(m => m.Body))}")))
            list.Add(new($"ticket-bug:{t.Id}", Story($"Check a problem a customer reported ({t.Reference})", "Lotte (support)",
                $"the problem in {t.Reference} reproduced and fixed", "the customer can use the site and gets a real answer",
                [$"The problem in {t.Reference} is reproduced, or ruled out", "Fixed with a test, or the ticket says why not"],
                $"The ticket's text stays in the app (personal data, this repo is public): Admin › Tickets › {t.Reference} (`/Admin/Ticket?id={t.Id}`).",
                $"ticket-bug:{t.Id}"),
                $"{t.Reference} reads like a bug report."));

        var sync = await db.AuditEntries.AsNoTracking().Where(a => a.Action == Finance.SyncAction).OrderByDescending(a => a.Id).FirstOrDefaultAsync();
        if (sync is { Result: "failed" } && sync.At >= nowUtc.AddDays(-2))
            list.Add(new("stripe-sync:failed", Story("Fix: the daily Stripe sync fails", "Marieke (finance)",
                "the daily Stripe sync to work", "Admin › Finance shows every payment and refund",
                ["The cause is found (Stripe key, Stripe status, network)", "Sync now on Admin › Finance says \"Synced with Stripe\""],
                $"Last try {sync.At:dd/MM/yyyy HH:mm} UTC failed. In the app: Admin › Finance (`/Admin/Finance`).", "stripe-sync:failed"),
                "The latest Stripe sync failed."));
        return list;
    }

    private static GitHub.Draft Story(string title, string who, string want, string soThat, string[] criteria, string notes, string source) =>
        new(title, $"""
            **As** {who},
            **I want** {want},
            **so that** {soThat}.

            ### Acceptance criteria
            {string.Join("\n", criteria.Select(c => $"- [ ] {c}"))}

            ### Notes
            {notes}
            Proposed by the Coder agent (#106) and approved in the LoopCasts admin.

            {Marker(source)}
            """, ["user-story", "bug"]);

    private static readonly string[] BugWords = ["bug", "error", "broken", "crash", "crashes", "doesn't work", "does not work",
        "not working", "won't load", "doesn't load", "blank page", "white page", "page not found", "404", "500",
        "foutmelding", "werkt niet", "kapot", "laadt niet", "erreur", "ne marche pas", "ne fonctionne pas", "bogue", "plante"];

    /// A ticket that reads like a bug report (EN/NL/FR words, whole words only: "debug" or "terror" don't count).
    public static bool LooksLikeBug(string text)
    {
        var lower = text.ToLowerInvariant();
        return BugWords.Any(w => Regex.IsMatch(lower, $@"(?<![\p{{L}}\d]){Regex.Escape(w)}(?![\p{{L}}\d])"));
    }

    private static string Plain(string title) => Regex.Replace(title.ToLowerInvariant(), @"[^\p{L}\d]+", " ").Trim();

    private static bool SameIssue(GitHub.Issue issue, GitHub.Draft draft, string source) =>
        Plain(issue.Title) == Plain(draft.Title) || issue.Body.Contains(Marker(source));

    // ---- the github.* actions (Approvals catalogue): checked twice, done on GitHub only by the winning approver ------

    private const string NoToken = "GitHub isn't connected (GitHub:Token not set): nothing done on GitHub.";
    private const string NoAnswer = "GitHub didn't answer: nothing done. The agent proposes it again later.";

    public static Task<string?> CheckIssueAsync(AppDbContext db, Proposal p) => Task.FromResult(
        Parse<GitHub.Draft>(p.Payload) is not { Title.Length: > 0 } d ? "The issue has no title."
        : d.Title.Length > 200 || d.Body.Length > 3500 || d.Labels.Length > 5 ? "Too long for an issue: title 200, text 3500, 5 labels."
        : Email().IsMatch($"{d.Title} {d.Body}") ? "No e-mail addresses in an issue: the repo is public."
        : null);

    public static Task<string?> CheckNumberAsync(AppDbContext db, Proposal p) => Task.FromResult(
        !int.TryParse(p.Target, out var n) || n <= 0 ? "Not an issue number."
        : p.Type == CloseAction && n == GitHub.Roadmap ? "The roadmap is never closed by an agent."
        : p.Type == CloseAction && Parse<Closing>(p.Payload) is not { Kind: "duplicate" or "stale" } ? "Say why: duplicate or stale."
        : null);

    public static Task<string> RunOnGitHubAsync(AppDbContext db, Proposal p, IServiceProvider _) =>
        Task.FromResult("Approved: the site checks GitHub again and does it. The result (the link, or why not) is in the audit log.");

    public static async Task<string> DescribeIssueAsync(AppDbContext db, string target) =>
        await db.Proposals.AsNoTracking().Where(p => p.Type == IssueAction && p.Target == target).OrderByDescending(p => p.Id)
            .Select(p => p.Payload).FirstOrDefaultAsync() is { } payload && Parse<GitHub.Draft>(payload) is { } d
            ? $"New issue: {d.Title}" : $"New issue ({target})";

    public static Task<string> DescribeNumberAsync(AppDbContext db, string target) => Task.FromResult($"GitHub issue #{target}");

    public static IReadOnlyList<string> IssueDetails(Proposal p) => Parse<GitHub.Draft>(p.Payload) is { } d
        ? [d.Title, $"Labels: {string.Join(", ", d.Labels)}", .. d.Body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("<!--"))]
        : [];

    public static IReadOnlyList<string> CloseDetails(Proposal p) => Parse<Closing>(p.Payload) is { } c
        ? [c.Kind == "duplicate" ? $"Closed as a duplicate of #{c.Of}, with a comment saying so." : $"Closed as stale (no change for {StaleDays}+ days), with a comment saying so."]
        : [];

    public static Task AfterIssueAsync(IServiceProvider services, Proposal p) => GuardAsync(services, p, async () =>
    {
        var github = services.GetRequiredService<GitHub>();
        var draft = Parse<GitHub.Draft>(p.Payload)!;
        string? problem = null, url = null;
        if (!github.CanWrite) problem = NoToken;
        else if (await github.OpenIssuesAsync() is not { } open) problem = NoAnswer;
        else if (open.FirstOrDefault(i => SameIssue(i, draft, p.Target)) is { } same) problem = $"Already open as #{same.Number}: nothing created.";
        else if ((url = await github.CreateIssueAsync(draft)) is null) problem = "GitHub refused to create the issue (the token's rights?).";
        await ResultAsync(services, p, "github.created", url, problem);
    });

    public static Task AfterDoneAsync(IServiceProvider services, Proposal p) => GuardAsync(services, p, async () =>
    {
        var github = services.GetRequiredService<GitHub>();
        var n = int.Parse(p.Target);
        var board = github.CanWrite ? await github.BoardAsync() : null;
        var card = board?.Cards.FirstOrDefault(c => c.Issue == n);
        var problem = !github.CanWrite ? NoToken : board is null ? NoAnswer : card is null ? $"Issue #{n} isn't on the board."
            : !card.Closed ? $"Issue #{n} is open again: its card stays where it is." : null;
        if (problem is null && card!.Status != GitHub.Done && !await github.MoveToDoneAsync(board!, card)) problem = NoAnswer;
        await ResultAsync(services, p, "github.moved", $"issue {n} → {GitHub.Done}", problem);
    });

    /// The proposal's reason must still hold: stale = nobody changed it since; duplicate = the older one is open, same title.
    public static Task AfterCloseAsync(IServiceProvider services, Proposal p) => GuardAsync(services, p, async () =>
    {
        var github = services.GetRequiredService<GitHub>();
        var n = int.Parse(p.Target);
        var why = Parse<Closing>(p.Payload)!;
        var issue = github.CanWrite ? await github.IssueAsync(n) : null;
        var roadmap = issue is null ? null : await github.RoadmapItemsAsync();
        var of = why is { Kind: "duplicate", Of: { } older } && roadmap is not null ? await github.IssueAsync(older) : null;
        var problem = !github.CanWrite ? NoToken : issue is null || roadmap is null ? NoAnswer
            : issue.Closed ? $"Issue #{n} is already closed."
            : roadmap.Contains(n) ? $"The roadmap (#{GitHub.Roadmap}) mentions #{n}: not closed."
            : why.Kind == "stale" && issue.UpdatedAt >= DateTime.UtcNow.AddDays(-StaleDays) ? $"Issue #{n} changed since the proposal: not closed."
            : why.Kind == "duplicate" && (of is null || of.Closed || Plain(of.Title) != Plain(issue.Title))
                ? $"#{why.Of} is closed, gone or has another title now: #{n} isn't closed as its duplicate." : null;
        var comment = why.Kind == "duplicate"
            ? $"Closed as a duplicate of #{why.Of}. Proposed by the Coder agent, approved in the LoopCasts admin."
            : $"Closed: nobody changed it for {StaleDays}+ days and the roadmap doesn't mention it. Proposed by the Coder agent, approved in the LoopCasts admin. Reopen it if it still matters.";
        if (problem is null && !await github.CloseIssueAsync(n, comment)) problem = NoAnswer;
        await ResultAsync(services, p, "github.closed", issue?.Url, problem);
    });

    /// Like AfterMarkPaidAsync: the approval is saved already, so an unexpected answer from GitHub is logged and audited,
    /// never a 500 for the approver.
    private static async Task GuardAsync(IServiceProvider services, Proposal p, Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex)
        {
            services.GetRequiredService<ILogger<Approvals>>().LogError(ex, "Proposal {Id} ({Type}) failed on GitHub", p.Id, p.Type);
            var db = services.GetRequiredService<AppDbContext>();
            db.ChangeTracker.Clear();
            await Audit.WriteAsync(db, "system", "proposal.failed", $"proposal {p.Id}", "GitHub answered something unexpected: nothing more done. The details are in the site log.");
        }
    }

    /// The audit line for what happened on GitHub (its link), or proposal.failed with why. Never the token.
    private static async Task ResultAsync(IServiceProvider services, Proposal p, string action, string? result, string? problem)
    {
        var db = services.GetRequiredService<AppDbContext>();
        if (problem is null) await Audit.WriteAsync(db, p.DecidedBy ?? "system", action, $"{p.Type} {p.Target}", result ?? "done");
        else
        {
            services.GetRequiredService<ILogger<Approvals>>().LogWarning("Proposal {Id} ({Type}): {Problem}", p.Id, p.Type, problem);
            await Audit.WriteAsync(db, "system", "proposal.failed", $"proposal {p.Id}", problem);
        }
    }

    private static T? Parse<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"Failed \((\w+)\)")]
    private static partial Regex FailedWith();

    [GeneratedRegex(@"[^\s@<>()]+@[^\s@<>()]+\.[^\s@<>()]+")]
    private static partial Regex Email();
}
