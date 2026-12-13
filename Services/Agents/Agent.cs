using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104 (ADR 0006), #196 (ADR 0010): an automatic check lives in the app as code. Name, the department whose board gets
/// its cases, what it checks (Checks, one line for Admin › Automatic checks), Instructions (the style of its texts, code
/// only: nobody edits them), a trigger and the ONLY catalogue actions it may open a case for. Run is ordinary C# that
/// decides every step; no AI picks what happens. The AI agents are the Hermes profiles; a check only opens cases for them.
/// Add a check = one file like ContentAgent.cs + one line in AgentRunner.All + tests.
/// </summary>
public record AgentDef(string Key, string Name, string Department, string Checks, string Instructions,
    AgentTrigger Trigger, string[] Actions, Func<AgentContext, Task> Run);

/// When an agent runs: every day at a Brussels time, and/or when the site raises one of its app events (AgentRunner.Raise),
/// and/or (#138) every minute as long as WhileWork finds work for it.
public record AgentTrigger(TimeOnly? DailyAt = null, string[]? OnEvents = null, Func<AppDbContext, Task<bool>>? WhileWork = null)
{
    public bool Listens(string appEvent) => OnEvents?.Contains(appEvent) == true;

    // #196: Admin › Automatic checks says when in words; an event without words shows as "on X"
    private static readonly Dictionary<string, string> Words = new()
    {
        [ContentAgent.CourseChanged] = "a course changes", [FinanceAgent.StripeSynced] = "a Stripe sync ran",
        [SecurityAgent.StaffChanged] = "staff access changes", [CoderAgent.AgentFailed] = "a check fails",
        [CoderAgent.SecurityHigh] = "the security check finds something high", [CoderAgent.StripeSyncFailed] = "a Stripe sync fails",
    };

    public override string ToString() => string.Join(" + ", new[]
    {
        DailyAt is { } at ? $"daily {at:HH:mm}" : null,
        OnEvents is { Length: > 0 } e
            ? e.All(Words.ContainsKey) ? $"when {string.Join(" or ", e.Select(x => Words[x]))}" : $"on {string.Join(", ", e)}"
            : null,
        WhileWork is not null ? "every minute while work waits" : null,
    }.Where(t => t is not null));
}

/// Daily schedule in Brussels time. The site may sleep (Azure F1 has no "Always On"): a run that was due while it
/// slept happens on the first check after it wakes up, never twice for the same day.
public static class Schedule
{
    private static readonly TimeZoneInfo Brussels = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");

    /// The latest moment (UTC) at or before now when the agent should have started.
    /// ponytail: times that don't exist on a DST night (02:00-03:00) would throw; agents run at office hours.
    public static DateTime LastSlotUtc(TimeOnly at, DateTime nowUtc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Brussels);
        var slot = DateOnly.FromDateTime(local).ToDateTime(at);
        if (slot > local) slot = slot.AddDays(-1);
        return TimeZoneInfo.ConvertTimeToUtc(slot, Brussels);
    }

    public static DateTime NextSlotUtc(TimeOnly at, DateTime nowUtc)
    {
        var last = TimeZoneInfo.ConvertTimeFromUtc(LastSlotUtc(at, nowUtc), Brussels);
        return TimeZoneInfo.ConvertTimeToUtc(DateOnly.FromDateTime(last).AddDays(1).ToDateTime(at), Brussels);
    }

    /// #102: today's date in Brussels, and the UTC moment a Brussels day starts.
    public static DateOnly Today(DateTime nowUtc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Brussels));
    public static DateTime StartUtc(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Brussels);

    /// Due = no scheduled run has started since the latest slot.
    public static bool Due(TimeOnly at, DateTime? lastScheduledStartUtc, DateTime nowUtc) =>
        lastScheduledStartUtc is null || lastScheduledStartUtc < LastSlotUtc(at, nowUtc);
}

/// <summary>
/// What an agent's code gets for one run: the database to READ, and a few doors. OpenCaseAsync only for the agent's
/// own actions, and only as a case for its department (#159). TextAsync = template + optional AI polish. ReadMcpAsync = allowlisted
/// read tools. ReportAsync (#99) = a report by e-mail to the people who manage the agent: it changes nothing.
/// ReadGitHubAsync (#106) = the repo and board, read only. Signal (#106) = an app event for the agents that listen.
/// Everything it does ends up in the run's log or the audit log.
/// </summary>
public class AgentContext
{
    private readonly Approvals _approvals;
    private readonly TextPolish _polish;
    private readonly McpReader _mcp;
    private readonly N8nNotifier _n8n;
    private readonly List<string> _log = [];

    public AgentContext(AgentDef agent, string instructions, AppDbContext db, Approvals approvals, TextPolish polish,
        McpReader mcp, N8nNotifier n8n, DateTime nowUtc)
    {
        (Agent, Instructions, Db, NowUtc) = (agent, instructions, db, nowUtc);
        (_approvals, _polish, _mcp, _n8n) = (approvals, polish, mcp, n8n);
    }

    public AgentDef Agent { get; }
    public string Instructions { get; }
    public AppDbContext Db { get; }
    public DateTime NowUtc { get; }
    /// #100: a demo run. The agent's code runs as usual, but a proposal is only written to the run's log.
    public bool DryRun { get; init; }
    /// What started the run: "schedule", "event TicketNew", "run now: …" (#106: an event run may do less).
    public string Trigger { get; init; } = "";
    public int Handled { get; set; }
    public int Proposals { get; private set; }   // #159: cases opened (the run's column kept its name)
    public string Actor => Agent.Name;   // #196: the audit's "who", e.g. "Content check"
    /// The site's public address, for links in texts that leave the site (a newsletter, #102).
    public string SiteUrl => _n8n.BaseUrl;

    /// #134: each log line is also what the agent is doing right now (Admin › Office shows it while it runs).
    public Action<string>? OnLog { get; init; }

    public void Log(string line)
    {
        _log.Add(line);
        OnLog?.Invoke(line);
    }

    /// The run's log, short (one line per step); the newest lines are kept when it gets long.
    public string LogText
    {
        get
        {
            var text = string.Join("\n", _log);
            return text.Length <= 4000 ? text : "…" + text[^3999..];
        }
    }

    /// #159 (ADR 0008): an automatic check no longer proposes; it is a SOURCE of work. It opens a case for its department,
    /// once per subject ("course.lessons 61"), with its finding and suggestion as the first step; that department's AI
    /// agent decides what to do. The site's check runs first: no case for work that can't be done. Refused (and
    /// audit-logged) when the action isn't in this agent's list.
    public async Task<Approvals.Outcome> OpenCaseAsync(string type, string target, string payload, string reason)
    {
        if (!Agent.Actions.Contains(type))
        {
            const string problem = "Not one of this agent's allowed actions.";
            await Audit.WriteAsync(Db, Actor, "agent.refused", $"{type} {target}", problem);
            Log($"Refused {type} {target}: {problem}");
            return new(problem);
        }
        if (await _approvals.ProblemAsync(type, target, payload, reason, Actor) is { } refused)
        {
            Log($"{(DryRun ? "Dry run, no" : "No")} case for {type} {target}: {refused}");
            return new(refused);
        }
        var action = Approvals.Catalogue[type];
        var title = $"{action.Title}: {await action.Describe(Db, target)}";
        var details = action.Details?.Invoke(new Proposal { Type = type, Target = target, Payload = payload }) ?? [];
        if (DryRun)
        {
            Log($"Dry run, would open a case for {Agent.Department}: {title}" + (details.Count > 0 ? $" [{string.Join("; ", details)}]" : ""));
            return new(null, "Dry run: no case opened.");
        }
        var about = $"{type} {target}";
        if (await Db.Cases.AnyAsync(c => c.About == about && c.Stage != CaseStage.Done))
        {
            Log($"{title}: already on the board.");
            return new(null, "Already on the board.");
        }
        await Cases.OpenAsync(Db, about, title, Agent.Department,
            $"{Agent.Name}: {reason}" + (details.Count > 0 ? $" Suggestion: {string.Join("; ", details)}" : ""), Cases.Site, payload);
        await Db.SaveChangesAsync();
        Proposals++;
        Log($"Opened a case for {Agent.Department}: {title}");
        return new(null, "Case opened.", Created: true);
    }

    /// #163: a finding without an action of its own (a lockout, late actions): a case for this agent's department to
    /// look at, once per subject (also after it was closed); that department's AI agent decides what to tell Marieke.
    public async Task<bool> OpenNoteCaseAsync(string about, string title, string text)
    {
        if (await Db.Cases.AnyAsync(c => c.About == about)) { Log($"On the board already: {title}"); return false; }
        if (DryRun)
        {
            Log($"Dry run, would open a case for {Agent.Department}: {title}");
            return false;
        }
        await Cases.OpenAsync(Db, about, title, Agent.Department, $"{Agent.Name}: {text}");
        await Db.SaveChangesAsync();
        Proposals++;
        Log($"Opened a case for {Agent.Department}: {title}");
        return true;
    }

    /// Targets of this action that are on the board, or were closed this week: not opened again (a "no" isn't asked daily).
    public async Task<List<string>> AskedAsync(string type)
    {
        var weekAgo = NowUtc.AddDays(-Approvals.DaysValid);
        var prefix = type + " ";
        var abouts = await Db.Cases.Where(c => c.About.StartsWith(prefix) && (c.Stage != CaseStage.Done || c.ClosedAt >= weekAgo))
            .Select(c => c.About).ToListAsync();
        return abouts.Select(a => a[prefix.Length..]).ToList();
    }

    public const string ReportAction = "agent.report";

    /// True = a report with this subject was mailed before (each one goes out once).
    public Task<bool> ReportedAsync(string subject) =>
        Db.AuditEntries.AnyAsync(a => a.Action == ReportAction && a.Target == Agent.Key && a.Result == subject);

    /// #99: mails a report (no change, nothing to approve) via n8n to the staff who may manage this agent: its department
    /// and Admin, access on. Audit-logged once mailed; false (n8n not set up, dry run) = the next run tries again.
    public async Task<bool> ReportAsync(string subject, string text)
    {
        var roles = new[] { StaffService.Admin, Agent.Department };
        var staff = await (from ur in Db.UserRoles
                           join r in Db.Roles on ur.RoleId equals r.Id
                           join u in Db.Users on ur.UserId equals u.Id
                           where roles.Contains(r.Name!) && u.Email != null
                           select new { u.Email, u.LockoutEnd }).ToListAsync();
        // SQLite can't compare DateTimeOffset: the lockout (access off, #95) is checked here
        var to = staff.Where(s => s.LockoutEnd is null || s.LockoutEnd < DateTimeOffset.UtcNow).Select(s => s.Email!).Distinct().ToList();
        if (DryRun || to.Count == 0)
        {
            Log(DryRun ? $"Dry run, would mail \"{subject}\" to {to.Count} person(s)." : $"Nobody to mail \"{subject}\" to.");
            return false;
        }
        if (!await _n8n.AgentReportAsync(to, subject, text))
        {
            Log($"\"{subject}\" not mailed: n8n isn't set up or didn't answer. The next run tries again.");
            return false;
        }
        await Audit.WriteAsync(Db, Actor, ReportAction, Agent.Key, subject);
        Log($"Mailed \"{subject}\" to {to.Count} person(s).");
        return true;
    }

    /// The template text, rewritten in this agent's style when the AI polish is on. Never fails.
    /// Callers pass no personal data (customer names, e-mails) in the template.
    public Task<string> TextAsync(string template, int maxLength = 1000) => _polish.PolishAsync(template, Instructions, maxLength);

    /// Text of an allowlisted MCP read tool, or null (not configured, not allowed, failed). Audit-logged.
    public Task<string?> ReadMcpAsync(string server, string tool, IReadOnlyDictionary<string, object?>? args = null) =>
        _mcp.ReadAsync(Actor, server, tool, args);

    /// Set by the runner (#106): reads GitHub, and raises app events. Null (a test's own context) = off.
    public GitHub? GitHub { private get; init; }
    public Action<string>? OnSignal { private get; init; }

    /// #106: open issues (through GitHub's MCP server when Agents:Mcp:github is set, else the REST API), the roadmap and
    /// the board. Read only: an agent changes GitHub through a proposal. Null = GitHub off or not answering.
    public async Task<GitHub.Snapshot?> ReadGitHubAsync()
    {
        if (GitHub is not { On: true } github) return null;
        var mcp = _mcp.Configured("github") ? await ReadMcpAsync("github", "list_issues", new Dictionary<string, object?>
            { ["owner"] = github.Repo!.Split('/')[0], ["repo"] = github.Repo.Split('/')[1], ["state"] = "OPEN", ["perPage"] = 100 }) : null;
        return await github.SnapshotAsync(mcp);
    }

    /// #106: tell the agents that listen (e.g. the security check found something High → the Coder check). Not in a dry run.
    public void Signal(string appEvent)
    {
        if (!DryRun) OnSignal?.Invoke(appEvent);
    }
}
