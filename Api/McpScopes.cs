using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;

namespace LoopCastsWeb.Api;

/// <summary>
/// #93: every outside AI client has its own key and a fixed list of tools, like the automatic checks (#104) have their
/// actions. A key is a setting, Mcp:Clients:&lt;scope&gt;:Key (user-secrets locally, Mcp__Clients__finance__Key
/// on Azure), or (#198, ADR 0011) made on Admin › Connections. The key decides the scope on the server; the client never says who it is.
/// A client sees only its tools; another tool is refused ("Forbidden") and audit-logged. Every call is audit-logged.
/// #159 (ADR 0008): one key per AI agent (agent-*), with the board tools and its department's own actions; the site's
/// checks decide every action, a paused agent or one over its daily limit is refused. Only the gate waits for Marieke.
/// </summary>
public static class McpScopes
{
    /// The work-board tools every department agent has (#159).
    private static readonly string[] Board = ["my_work", "case_details", "take", "accept_suggestion", "hand_off", "ask_marieke",
        "ask_question", "close"];   // #197: ask_question = a question for a person, not the gate

    /// Scope → its tools. ONE map: docs/mcp.md shows it as a table (DocsTests keeps them in sync).
    public static readonly Dictionary<string, string[]> Tools = new()
    {
        // Marieke's own assistant (Claude Desktop, #84): she is the human, so she publishes herself
        ["content"] = ["list_courses", "courses_without_lessons", "add_course", "add_video", "publish_course"],
        // #159: the AI agents. The orchestrator only triages; the others work their department's cases
        [Cases.Orchestrator] = ["my_work", "case_details", "hand_off"],
        ["agent-support"] = [.. Board, "customer_account", "reply_to_ticket", "recent_questions", "propose_faq", "resend_invoice"],
        ["agent-finance"] = [.. Board, "customer_account", "mark_order_paid", "income_summary"],
        ["agent-content"] = [.. Board, "list_courses", "courses_without_lessons", "add_video", "publish_course"],
        ["agent-marketing"] = [.. Board, "list_courses", "newsletter_stats", "send_newsletter"],
        ["agent-it"] = [.. Board, "security_signals"],
    };

    /// #95: the department that uses each client. When someone of it leaves, they knew the key: offboarding revokes it.
    /// An agent key belongs to its agent's department (the orchestrator's: Admin).
    public static readonly Dictionary<string, string> Department = Tools.Keys.ToDictionary(s => s,
        s => s == "content" ? StaffService.Content : Cases.Agent(s)?.Department ?? StaffService.Admin);

    /// The clients whose keys these departments could know (an Admin: all of them).
    public static List<string> ScopesKnownTo(IEnumerable<string> departments)
    {
        var mine = departments.ToList();
        return Tools.Keys.Where(s => mine.Contains(StaffService.Admin) || mine.Contains(Department[s])).ToList();
    }

    /// The key values set for a scope right now (the old Mcp:Key counts as content's, #93). Never logged.
    public static IEnumerable<string> ConfiguredKeys(string scope, IConfiguration config) =>
        new[] { config[KeySetting(scope)], scope == "content" ? config["Mcp:Key"] : null }.OfType<string>().Where(k => k.Length > 0);

    /// What the site stores of a revoked key: its SHA-256, never the key itself.
    public static string Fingerprint(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// #101: which keys are set: scope + the first 12 hex of the fingerprint (never the key), written to the audit log
    /// at start-up when the set changed. A key's age = since the first entry of its unbroken run (the Security check).
    /// ponytail: a key set before #101 counts from the first start-up with #101; a stored "set on" date would need a table
    public const string KeysAction = "mcp.keys";

    public static string KeySet(IConfiguration config) => string.Join(" ", Tools.Keys
        .SelectMany(s => ConfiguredKeys(s, config).Select(k => $"{s}:{Fingerprint(k)[..12]}")).Distinct().Order());

    public static async Task RecordKeysAsync(AppDbContext db, IConfiguration config)
    {
        var now = KeySet(config);
        var last = await db.AuditEntries.Where(a => a.Action == KeysAction).OrderByDescending(a => a.Id).Select(a => a.Result).FirstOrDefaultAsync();
        if (last == now || (last is null && now.Length == 0)) return;
        await Audit.WriteAsync(db, "system", KeysAction, "mcp", now);
    }

    public const string ScopeClaim = "mcp_scope";

    /// Tools whose arguments may name a customer (an e-mail, a search, a reason): the audit log keeps only the argument
    /// names, because it is append-only and an erased customer must not stay in it (#94).
    private static readonly string[] PersonalTools = ["reply_to_ticket", "hand_off", "ask_marieke", "ask_question", "close", "propose_faq"];

    /// The scope whose key was sent (constant-time compare), or null = 401. Mcp:Key from #84 still works as the
    /// content key, so a client connected before #93 keeps working.
    public static string? ScopeFor(string sentKey, IConfiguration config)
    {
        foreach (var scope in Tools.Keys)
            if (AutomationApi.SecretMatches(sentKey, config[KeySetting(scope)])) return scope;
        return AutomationApi.SecretMatches(sentKey, config["Mcp:Key"]) ? "content" : null;
    }

    /// Azure allows only letters, digits, "." and "_" in setting names: customer-service → Mcp:Clients:customer_service:Key.
    public static string KeySetting(string scope) => $"Mcp:Clients:{scope.Replace('-', '_')}:Key";

    /// #198: a key made on Admin › Connections also carries its name, so the audit log says which key called.
    public static ClaimsPrincipal Principal(string scope, string? keyName = null) => new(new ClaimsIdentity(
        keyName is null ? [new Claim(ScopeClaim, scope)] : [new Claim(ScopeClaim, scope), new Claim(KeyClaim, keyName)], "mcp-key"));

    public const string KeyClaim = "mcp_key";

    // ' (key "Marieke's Claude Desktop")' after an audit result; nothing for a key from the Azure settings
    private static string Via(ClaimsPrincipal? user) => user?.FindFirst(KeyClaim)?.Value is { } name ? $" (key \"{name}\")" : "";

    public static string? Of(ClaimsPrincipal? user) => user?.FindFirst(ScopeClaim)?.Value;

    public static bool Allowed(string? scope, string tool) => scope is not null && Tools.GetValueOrDefault(scope, []).Contains(tool);

    /// Who proposes or acts, in the audit log and the approvals inbox: "mcp: finance".
    public static string Actor(string? scope) => $"mcp: {scope ?? "unknown"}";

    /// The MCP server: stateless HTTP (fits F1), tools from McpTools, scope filters on listing and calling tools.
    public static void AddLoopCastsMcp(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();   // the propose tools read the caller's scope from HttpContext.User
        services.AddSingleton<AgentWakes>();   // #161: when the minute check starts an agent's model
        services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools([typeof(McpTools)])
            .WithRequestFilters(filters =>
            {
                filters.AddListToolsFilter(next => async (context, cancel) =>
                {
                    var result = await next(context, cancel);
                    var scope = Of(context.User);
                    result.Tools = result.Tools.Where(t => Allowed(scope, t.Name)).ToList();
                    return result;
                });
                filters.AddCallToolFilter(next => async (context, cancel) =>
                {
                    var scope = Of(context.User);
                    var tool = context.Params?.Name ?? "";
                    if (tool.Length > 100) tool = tool[..100] + "…";   // the client chooses the name: keep audit rows short
                    var db = context.Services!.GetRequiredService<AppDbContext>();
                    var args = Arguments(context.Params?.Arguments, PersonalTools.Contains(tool));
                    if (!Allowed(scope, tool))
                    {
                        await Audit.WriteAsync(db, Actor(scope), "mcp.refused", tool, $"{args} → not in this client's scope{Via(context.User)}");
                        return new CallToolResult
                        {
                            IsError = true,
                            Content = [new TextContentBlock { Text = $"Forbidden: {tool} is not one of this client's tools." }],
                        };
                    }
                    if (Cases.Agent(scope) is not null && await BrakeAsync(db, scope!, context.Services!) is { } brake)   // #159
                    {
                        await Audit.WriteAsync(db, Actor(scope), "mcp.refused", tool, $"{args} → {brake}{Via(context.User)}");
                        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = brake }] };
                    }
                    var result = await next(context, cancel);
                    // never the answer itself: list_members returns e-mails, and those don't belong in the audit log
                    await Audit.WriteAsync(db, Actor(scope), "mcp.call", tool, $"{args} → {(result.IsError == true ? "error" : "ok")}{Via(context.User)}");
                    return result;
                });
            });
    }

    /// #159: why an AI agent may not act now (null = it may): Marieke paused it (or all agents), or it reached its daily
    /// limit (the runaway guard). The refusal says what to do, so the agent stops instead of retrying.
    private static async Task<string?> BrakeAsync(AppDbContext db, string scope, IServiceProvider services)
    {
        if (await Cases.PausedAsync(db, scope)) return "Paused: Marieke paused this agent. Do nothing now; your cases wait until she switches you on.";
        var limit = Cases.DailyLimit(services.GetRequiredService<IConfiguration>());
        return await Cases.CallsTodayAsync(db, scope, DateTime.UtcNow) >= limit
            ? $"Daily limit reached ({limit} actions today). Stop now; your cases wait until tomorrow." : null;
    }

    /// /mcp: the key header decides the scope; no, a wrong or a revoked key (#95, a leaver knew it) = 401.
    /// #159: /api/agents/inbox = "anything for me?" for an agent key: the count only, and the check-in is noted.
    public static void MapLoopCastsMcp(this WebApplication app)
    {
        app.MapMcp("/mcp").AddEndpointFilter(async (context, next) =>
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            if (await CallerAsync(context.HttpContext, app.Configuration, db) is not { } caller) return Results.Unauthorized();
            context.HttpContext.User = caller;
            return await next(context);
        });
        // the agents ask every minute (a cron check in Hermes, hermes/inbox.sh): one key check and one small query.
        // wake = start the model now (#161, AgentWakes): only for new work, never when paused or over the daily limit
        app.MapGet("/api/agents/inbox", async (HttpContext http, AppDbContext db, AgentWakes wakes) =>
        {
            if (Of(await CallerAsync(http, app.Configuration, db)) is not { } scope || Cases.Agent(scope) is not { } agent)
                return Results.Unauthorized();
            var now = DateTime.UtcNow;
            Cases.CheckedIn(scope, now);
            if (await Cases.PausedAsync(db, scope))
            {
                wakes.Forget(scope);
                return Results.Ok(new { count = 0, paused = true, wake = false });
            }
            var inbox = (await Cases.Inbox(db, agent, now).OrderBy(c => c.Id)
                    .Select(c => new { c.Id, Last = c.Events.Where(e => e.Actor != scope).Max(e => (int?)e.Id) }).ToListAsync())
                .Select(c => $"{c.Id}:{c.Last}").ToList();
            var lastCall = inbox.Count > 0 ? await Cases.LastCallAsync(db, scope) : null;   // nothing waits: no query
            var unanswered = wakes.Unanswered(scope, now, lastCall);   // read before a wake moves its time
            var wake = inbox.Count > 0 && await Cases.CallsTodayAsync(db, scope, now) < Cases.DailyLimit(app.Configuration)
                && wakes.ShouldWake(scope, inbox, now, lastCall);
            // retry: its last run never called the site, so hermes/inbox.sh re-adds the tools before the next one (#206)
            return Results.Ok(new { count = inbox.Count, paused = false, wake, retry = wake && unanswered });
        });
    }

    /// #198: the key from X-LoopCasts-Mcp-Key, or from "Authorization: Bearer" (what Claude Desktop and n8n send).
    public static string SentKey(HttpRequest request) =>
        request.Headers[McpTools.KeyHeader].ToString() is { Length: > 0 } key ? key
        : request.Headers.Authorization.ToString() is var auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? auth["Bearer ".Length..].Trim() : "";

    /// Who is calling, or null = 401. A key from the Azure settings (#93), refused once revoked (#95); else a key made on
    /// Admin › Connections (#198), found by its SHA-256 (a random 32-byte key: the lookup leaks nothing) and not revoked.
    private static async Task<ClaimsPrincipal?> CallerAsync(HttpContext http, IConfiguration config, AppDbContext db)
    {
        var key = SentKey(http.Request);
        if (key.Length == 0) return null;
        var fingerprint = Fingerprint(key);
        if (ScopeFor(key, config) is { } scope)
            return await db.RevokedMcpKeys.AnyAsync(k => k.Fingerprint == fingerprint) ? null : Principal(scope);
        var made = await db.McpKeys.AsNoTracking().Where(k => k.Fingerprint == fingerprint && k.RevokedAt == null)
            .Select(k => new { k.Id, k.Scope, k.Name }).FirstOrDefaultAsync();
        if (made is null || !Tools.ContainsKey(made.Scope)) return null;
        var now = DateTime.UtcNow;   // "last used" to the minute: no write per call (review #198)
        await db.McpKeys.Where(k => k.Id == made.Id && (k.LastUsedAt == null || k.LastUsedAt < now.AddMinutes(-1)))
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now));
        return Principal(made.Scope, made.Name);
    }

    /// #198: a new key for ONE existing scope. The key is returned once and never stored: only its SHA-256.
    public const int KeyNameMax = 60;

    public static async Task<(string? Key, string? Error)> MakeKeyAsync(AppDbContext db, string? name, string? scope, string who)
    {
        name = name is null ? null : new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();   // one line in the audit log
        if (name is not { Length: > 0 and <= KeyNameMax })
            return (null, $"Give the key a name of 1 to {KeyNameMax} characters, like \"Marieke's Claude Desktop\".");
        if (scope is null || !Tools.ContainsKey(scope)) return (null, "Pick one of the scopes in the list.");
        var key = "lcmcp_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        db.McpKeys.Add(new McpKey { Name = name, Scope = scope, Fingerprint = Fingerprint(key), MadeBy = who, MadeAt = DateTime.UtcNow });
        Audit.Add(db, who, "mcp.key-made", scope, name);
        await db.SaveChangesAsync();
        return (key, null);
    }

    /// #198: revoked at once: the next call with the key gets 401. Already revoked or unknown = nothing happens.
    public static async Task<string> RevokeKeyAsync(AppDbContext db, int id, string who)
    {
        if (await db.McpKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == id && k.RevokedAt == null) is not { } key)
            return "That key is revoked already.";
        await db.McpKeys.Where(k => k.Id == id && k.RevokedAt == null).ExecuteUpdateAsync(s => s
            .SetProperty(k => k.RevokedAt, DateTime.UtcNow).SetProperty(k => k.RevokedBy, who));
        await Audit.WriteAsync(db, who, "mcp.key-revoked", key.Scope, key.Name);
        return $"Revoked: \"{key.Name}\" gets no answer from now on.";
    }

    // The arguments for the audit log, short. The key is a header, never an argument.
    private static string Arguments(IDictionary<string, JsonElement>? args, bool namesOnly)
    {
        var text = args is not { Count: > 0 } ? "{}"
            : namesOnly ? $"{{{string.Join(", ", args.Keys)}}}"
            : JsonSerializer.Serialize(args);
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
