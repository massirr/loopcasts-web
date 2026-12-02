using LoopCastsWeb.Data;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104 (ADR 0006): an agent lives in the app as code. Name, department, owner, instructions (Admin can edit them),
/// a trigger and the ONLY catalogue actions it may propose. Run is ordinary C# that decides every step; no AI
/// picks what happens. Add an agent = one file like ContentAgent.cs + one line in AgentRunner.All + tests.
/// </summary>
public record AgentDef(string Key, string Name, string Department, string Owner, string Instructions,
    AgentTrigger Trigger, string[] Actions, Func<AgentContext, Task> Run);

/// When an agent runs: every day at a Brussels time, and/or when the site raises an app event (AgentRunner.Raise).
public record AgentTrigger(TimeOnly? DailyAt = null, string? OnEvent = null)
{
    public override string ToString() => string.Join(" + ", new[]
    {
        DailyAt is { } at ? $"daily {at:HH:mm}" : null,
        OnEvent is { } e ? $"on {e}" : null,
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

    /// Due = no scheduled run has started since the latest slot.
    public static bool Due(TimeOnly at, DateTime? lastScheduledStartUtc, DateTime nowUtc) =>
        lastScheduledStartUtc is null || lastScheduledStartUtc < LastSlotUtc(at, nowUtc);
}

/// <summary>
/// What an agent's code gets for one run: the database to READ, and three doors. ProposeAsync only for the agent's
/// own actions, and only as a proposal (#91). TextAsync = template + optional AI polish. ReadMcpAsync = allowlisted
/// read tools. Everything it does ends up in the run's log or the audit log.
/// </summary>
public class AgentContext
{
    private readonly Approvals _approvals;
    private readonly TextPolish _polish;
    private readonly McpReader _mcp;
    private readonly List<string> _log = [];

    public AgentContext(AgentDef agent, string instructions, AppDbContext db, Approvals approvals, TextPolish polish,
        McpReader mcp, DateTime nowUtc)
    {
        (Agent, Instructions, Db, NowUtc) = (agent, instructions, db, nowUtc);
        (_approvals, _polish, _mcp) = (approvals, polish, mcp);
    }

    public AgentDef Agent { get; }
    public string Instructions { get; }
    public AppDbContext Db { get; }
    public DateTime NowUtc { get; }
    /// #100: a demo run. The agent's code runs as usual, but a proposal is only written to the run's log.
    public bool DryRun { get; init; }
    public int Handled { get; set; }
    public int Proposals { get; private set; }
    public string ProposedBy => $"agent: {Agent.Name}";

    public void Log(string line) => _log.Add(line);

    /// The run's log, short (one line per step); the newest lines are kept when it gets long.
    public string LogText
    {
        get
        {
            var text = string.Join("\n", _log);
            return text.Length <= 4000 ? text : "…" + text[^3999..];
        }
    }

    /// Ask for a change. Refused (and audit-logged) when the action isn't in this agent's list.
    public async Task<Approvals.Outcome> ProposeAsync(string type, string target, string payload, string reason)
    {
        if (!Agent.Actions.Contains(type))
        {
            const string problem = "Not one of this agent's allowed actions.";
            await Audit.WriteAsync(Db, ProposedBy, "agent.refused", $"{type} {target}", problem);
            Log($"Refused {type} {target}: {problem}");
            return new(problem);
        }
        if (DryRun)   // the same check as a real proposal, then only the log
        {
            if (await _approvals.ProblemAsync(type, target, payload, reason, ProposedBy) is { } problem)
            {
                Log($"Dry run, would be refused {type} {target}: {problem}");
                return new(problem);
            }
            var details = Approvals.Catalogue[type].Details?.Invoke(new Proposal { Type = type, Target = target, Payload = payload });
            Log($"Dry run, would propose {type} {target}: {reason}" + (details is { Count: > 0 } ? $" [{string.Join("; ", details)}]" : ""));
            return new(null, "Dry run: nothing proposed.");
        }
        var outcome = await _approvals.ProposeAsync(type, target, payload, reason, ProposedBy);
        if (outcome.Created) Proposals++;
        Log($"{type} {target}: {outcome.Error ?? outcome.Done}");
        return outcome;
    }

    /// The template text, rewritten in this agent's style when the AI polish is on. Never fails.
    /// Callers pass no personal data (customer names, e-mails) in the template.
    public Task<string> TextAsync(string template, int maxLength = 1000) => _polish.PolishAsync(template, Instructions, maxLength);

    /// Text of an allowlisted MCP read tool, or null (not configured, not allowed, failed). Audit-logged.
    public Task<string?> ReadMcpAsync(string server, string tool, IReadOnlyDictionary<string, object?>? args = null) =>
        _mcp.ReadAsync(ProposedBy, server, tool, args);
}
