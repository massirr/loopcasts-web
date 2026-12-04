using System.Collections.Concurrent;
using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: runs the in-app agents, like ExpireAccountsService runs the account expiry. Checks every minute which daily
/// agents are due; app events (Raise) and "Run now" start a run too. Every run is stored (AgentRun). The runs of one
/// agent never overlap, and a failing agent never stops the others or the site.
/// Singleton: it is the one place that knows which agent is running right now.
/// </summary>
public class AgentRunner : BackgroundService
{
    /// Every agent of the site. Add a new one here (and its own file + tests).
    public static readonly AgentDef[] All = [ContentAgent.Definition, CustomerServiceAgent.Definition, FinanceAgent.Definition,
        SecurityAgent.Definition, CoderAgent.Definition, MarketingAgent.Definition];

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AgentRunner> _logger;
    // ponytail: in-memory "is running" works for ONE app instance (Azure F1); a lock row in the db if it ever scales out
    private readonly ConcurrentDictionary<string, byte> _running = new();
    // #98: an event that came while the agent was busy (a second ticket during the first one's run): one more run after
    private readonly ConcurrentDictionary<string, string> _again = new();
    private readonly ConcurrentDictionary<string, string> _now = new();   // #134: a running agent's latest log line

    public AgentRunner(IServiceScopeFactory scopes, ILogger<AgentRunner> logger) => (_scopes, _logger) = (scopes, logger);

    public static AgentDef? Find(string key) => All.FirstOrDefault(a => a.Key == key);

    /// Pause, resume and run now: Admin, or the agent's own department. Instructions: Admin only.
    public static bool MayManage(ClaimsPrincipal user, AgentDef agent) =>
        user.IsInRole(StaffService.Admin) || user.IsInRole(agent.Department);

    public bool IsRunning(string key) => _running.ContainsKey(key);
    /// #134: what a running agent is doing right now (its latest log line); null when it isn't running or hasn't logged yet.
    public string? Now(string key) => _now.GetValueOrDefault(key);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await RunDueAsync(All, DateTime.UtcNow); }
            catch (Exception ex) { _logger.LogError(ex, "Agent schedule check failed"); }   // try again next minute
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// Starts every daily agent whose time has come and that hasn't run for it yet, and (#138) every agent that has
    /// work waiting (one after the other).
    public async Task RunDueAsync(IEnumerable<AgentDef> agents, DateTime nowUtc)
    {
        List<(AgentDef, string)> due = [];
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var agent in agents)
            {
                var last = agent.Trigger.DailyAt is null ? null : await db.AgentRuns
                    .Where(r => r.Agent == agent.Key && r.Trigger == "schedule").MaxAsync(r => (DateTime?)r.StartedAt);
                if (agent.Trigger.DailyAt is { } at && Schedule.Due(at, last, nowUtc)) due.Add((agent, "schedule"));
                else if (agent.Trigger.WhileWork is { } work && !IsRunning(agent.Key) && await work(db)) due.Add((agent, WorkTrigger));
            }
        }
        foreach (var (agent, trigger) in due) await RunOnceAsync(agent, trigger);
    }

    /// #138: the trigger of a run because work waits (WhileWork), once a minute.
    public const string WorkTrigger = "work waiting";

    /// An app event (e.g. "TicketCreated"): the agents that listen run in the background, each in its own scope, so
    /// the caller doesn't wait (`_ = runner.Raise(...)`). The issue that adds a listening agent raises its event.
    public Task Raise(string appEvent, IEnumerable<AgentDef>? agents = null) =>
        Task.WhenAll((agents ?? All).Where(a => a.Trigger.Listens(appEvent))
            .Select(a => Task.Run(() => RunOnceAsync(a, $"event {appEvent}"))));

    /// One run, stored from start to end. Null = it didn't start: paused, or this agent is already running.
    public async Task<AgentRun?> RunOnceAsync(AgentDef agent, string trigger, bool dryRun = false)
    {
        if (!_running.TryAdd(agent.Key, 0))
        {
            if (trigger.StartsWith("event ")) _again[agent.Key] = trigger;
            return null;
        }
        try
        {
            return await RunStoredAsync(agent, trigger, dryRun);
        }
        catch (Exception ex)   // the database itself failed (busy, full): log it; the other agents and the site go on
        {
            _logger.LogError(ex, "Agent {Agent} could not run", agent.Key);
            return null;
        }
        finally
        {
            _running.TryRemove(agent.Key, out _);
            _now.TryRemove(agent.Key, out _);
            if (_again.TryRemove(agent.Key, out var next)) _ = Task.Run(() => RunOnceAsync(agent, next));
        }
    }

    private async Task<AgentRun?> RunStoredAsync(AgentDef agent, string trigger, bool dryRun)
    {
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var setting = await db.AgentSettings.FindAsync(agent.Key);
        if (setting?.Paused == true) return null;

        var run = new AgentRun { Agent = agent.Key, Trigger = trigger, StartedAt = DateTime.UtcNow, Status = AgentRunStatus.Running };
        db.AgentRuns.Add(run);
        await db.SaveChangesAsync();

        // #106: signals go to the Coder agent only when GitHub is set up (else: tests and a local run stay quiet)
        var github = services.GetRequiredService<GitHub>();
        var context = new AgentContext(agent, setting?.Instructions ?? agent.Instructions, db,
            services.GetRequiredService<Approvals>(), services.GetRequiredService<TextPolish>(),
            services.GetRequiredService<McpReader>(), services.GetRequiredService<N8nNotifier>(), run.StartedAt)
            {
                DryRun = dryRun, Trigger = trigger, GitHub = github, OnSignal = e => { if (github.On) _ = Raise(e); },
                OnLog = line => _now[agent.Key] = line,
            };
        try
        {
            await agent.Run(context);
            run.Status = context.Handled == 0 && context.Proposals == 0 ? AgentRunStatus.NothingToDo : AgentRunStatus.Ok;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Agent {Agent} failed", agent.Key);
            db.ChangeTracker.Clear();   // drop whatever the failed run left half-done; then store the run itself
            db.AgentRuns.Update(run);
            context.Log($"Failed ({ex.GetType().Name}). The details are in the site log.");
            run.Status = AgentRunStatus.Failed;
        }
        (run.EndedAt, run.Handled, run.Proposals, run.Log) = (DateTime.UtcNow, context.Handled, context.Proposals, context.LogText);
        await db.SaveChangesAsync();
        // #106: a failed run becomes an issue proposal; raised after the save, because the Coder agent reads this run
        if (run.Status == AgentRunStatus.Failed && agent.Key != CoderAgent.Key) context.Signal(CoderAgent.AgentFailed);
        return run;
    }

    // ---- what people do in Admin › Agents (checked here, on the server, and audit-logged) ----
    public const int MaxInstructions = 2000;
    public record Result(string? Error, string? Done = null);

    public async Task<Result> SetPausedAsync(AppDbContext db, string key, bool paused, ClaimsPrincipal user)
    {
        if (Find(key) is not { } agent || !MayManage(user, agent)) return new("You can't change this agent.");
        (await SettingAsync(db, key)).Paused = paused;
        Audit.Add(db, Audit.Who(user), paused ? "agent.pause" : "agent.resume", key);
        await db.SaveChangesAsync();
        return new(null, paused ? $"{agent.Name} is paused: it doesn't run until someone resumes it." : $"{agent.Name} runs again.");
    }

    public async Task<Result> SetInstructionsAsync(AppDbContext db, string key, string? text, ClaimsPrincipal user)
    {
        if (Find(key) is not { } agent || !user.IsInRole(StaffService.Admin)) return new("Only an Admin changes an agent's instructions.");
        text = text?.Trim() ?? "";
        if (text.Length == 0) return new("Write the instructions, or keep the current ones.");
        if (text.Length > MaxInstructions) return new($"Keep the instructions under {MaxInstructions} characters.");
        (await SettingAsync(db, key)).Instructions = text == agent.Instructions ? null : text;   // the default = no copy
        Audit.Add(db, Audit.Who(user), "agent.instructions", key, $"{text.Length} characters");
        await db.SaveChangesAsync();
        return new(null, $"{agent.Name} uses the new instructions from its next run.");
    }

    /// Run now waits for the run (seconds), so the person sees what it did. Dry run (#100, demos): the same run, but
    /// proposals only go to its log (Recent runs).
    public async Task<Result> RunNowAsync(AppDbContext db, string key, ClaimsPrincipal user, bool dryRun = false)
    {
        if (Find(key) is not { } agent || !MayManage(user, agent)) return new("You can't run this agent.");
        if ((await db.AgentSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Agent == key))?.Paused == true)
            return new($"{agent.Name} is paused. Resume it first.");
        var who = Audit.Who(user);
        var run = await RunOnceAsync(agent, $"{(dryRun ? DryRunTrigger : "run now")}: {who}", dryRun);
        if (run is null) return new($"{agent.Name} is already running.");
        var done = Describe(run);
        await Audit.WriteAsync(db, who, dryRun ? "agent.dry-run" : "agent.run-now", key, done);
        return run.Status == AgentRunStatus.Failed ? new(done) : new(null, done);
    }

    public const string DryRunTrigger = "dry run";

    public static string Words(AgentRunStatus status) => status switch
    {
        AgentRunStatus.NothingToDo => "nothing to do",
        _ => status.ToString().ToLowerInvariant(),
    };

    public static string Describe(AgentRun run) => run.Status switch
    {
        AgentRunStatus.Failed => "The run failed. " + run.Log.Split('\n')[^1],
        AgentRunStatus.NothingToDo => "Nothing to do.",
        _ when run.Trigger.StartsWith(DryRunTrigger) => $"Dry run: {run.Handled} handled, nothing proposed. What it would propose is in its log under Recent runs.",
        _ => $"Done: {run.Handled} handled, {run.Proposals} new proposal{(run.Proposals == 1 ? "" : "s")}.",
    };

    private static async Task<AgentSetting> SettingAsync(AppDbContext db, string key) =>
        await db.AgentSettings.FindAsync(key) ?? db.AgentSettings.Add(new AgentSetting { Agent = key }).Entity;

    /// What Admin › Agents and the office view (#105) show for each agent.
    public record Status(string Key, string Name, string Department, string Owner, string Trigger, string State,
        bool Paused, DateTime? LastRunAt, string? LastResult, DateTime? NextRunAt, string Instructions, string? Now = null);

    public async Task<List<Status>> StatusAsync(AppDbContext db, DateTime nowUtc)
    {
        var settings = await db.AgentSettings.AsNoTracking().ToDictionaryAsync(s => s.Agent);
        var list = new List<Status>();
        foreach (var agent in All)
        {
            var setting = settings.GetValueOrDefault(agent.Key);
            var last = await db.AgentRuns.AsNoTracking().Where(r => r.Agent == agent.Key)
                .OrderByDescending(r => r.Id).FirstOrDefaultAsync();
            var paused = setting?.Paused == true;
            var state = IsRunning(agent.Key) ? "running" : paused ? "paused"
                : last?.Status == AgentRunStatus.Failed ? "failing" : "idle";
            DateTime? next = paused || agent.Trigger.DailyAt is not { } at ? null : Schedule.NextSlotUtc(at, nowUtc);
            // SQLite gives the time back without "UTC" on it; say so, or a browser (office view) reads it as local time
            DateTime? lastAt = last is null ? null : DateTime.SpecifyKind(last.StartedAt, DateTimeKind.Utc);
            list.Add(new(agent.Key, agent.Name, agent.Department, agent.Owner, agent.Trigger.ToString(), state, paused,
                lastAt, last is null ? null : Words(last.Status), next, setting?.Instructions ?? agent.Instructions, Now(agent.Key)));
        }
        return list;
    }
}
