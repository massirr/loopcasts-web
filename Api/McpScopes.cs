using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;

namespace LoopCastsWeb.Api;

/// <summary>
/// #93: every outside AI client has its own key and a fixed list of tools, like the in-app agents (#104) have their
/// actions. Keys live only in settings: Mcp:Clients:&lt;scope&gt;:Key (user-secrets locally, Mcp__Clients__finance__Key
/// on Azure); a new key = a settings change. The key decides the scope on the server; the client never says who it is.
/// A client sees only its tools; another tool is refused ("Forbidden") and audit-logged. Every call is audit-logged.
/// Writing goes through proposals (#91): a person of the right department approves.
/// </summary>
public static class McpScopes
{
    /// Scope → its tools. ONE map: docs/mcp.md shows it as a table (DocsTests keeps them in sync).
    /// Tools whose data doesn't exist yet come with their issue (tickets #96, reconciliation #97, newsletter #87, …).
    public static readonly Dictionary<string, string[]> Tools = new()
    {
        ["customer-service"] = ["list_courses", "list_members", "propose_disable_customer", "propose_ticket_reply"],
        ["finance"] = ["list_courses", "income_summary"],
        ["content"] = ["list_courses", "courses_without_lessons", "propose_publish_course", "add_course", "add_video"],
        ["marketing"] = ["list_courses", "propose_newsletter", "newsletter_stats"],
        ["security"] = ["list_courses", "propose_offboard_staff"],
        ["coder"] = ["list_courses"],
    };

    /// #95: the department that uses each client. When someone of it leaves, they knew the key: offboarding revokes it.
    public static readonly Dictionary<string, string> Department = new()
    {
        ["customer-service"] = StaffService.Support, ["finance"] = StaffService.Finance, ["content"] = StaffService.Content,
        ["marketing"] = StaffService.Marketing, ["security"] = StaffService.IT, ["coder"] = StaffService.IT,
    };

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
    /// at start-up when the set changed. A key's age = since the first entry of its unbroken run (the Security agent).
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
    private static readonly string[] PersonalTools = ["list_members", "propose_disable_customer", "propose_ticket_reply"];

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

    public static ClaimsPrincipal Principal(string scope) => new(new ClaimsIdentity([new Claim(ScopeClaim, scope)], "mcp-key"));

    public static string? Of(ClaimsPrincipal? user) => user?.FindFirst(ScopeClaim)?.Value;

    public static bool Allowed(string? scope, string tool) => scope is not null && Tools.GetValueOrDefault(scope, []).Contains(tool);

    /// Who proposes or acts, in the audit log and the approvals inbox: "mcp: finance".
    public static string Actor(string? scope) => $"mcp: {scope ?? "unknown"}";

    /// The MCP server: stateless HTTP (fits F1), tools from McpTools, scope filters on listing and calling tools.
    public static void AddLoopCastsMcp(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();   // the propose tools read the caller's scope from HttpContext.User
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
                        await Audit.WriteAsync(db, Actor(scope), "mcp.refused", tool, $"{args} → not in this client's scope");
                        return new CallToolResult
                        {
                            IsError = true,
                            Content = [new TextContentBlock { Text = $"Forbidden: {tool} is not one of this client's tools." }],
                        };
                    }
                    var result = await next(context, cancel);
                    // never the answer itself: list_members returns e-mails, and those don't belong in the audit log
                    await Audit.WriteAsync(db, Actor(scope), "mcp.call", tool, $"{args} → {(result.IsError == true ? "error" : "ok")}");
                    return result;
                });
            });
    }

    /// /mcp: the key header decides the scope; no, a wrong or a revoked key (#95, a leaver knew it) = 401.
    public static void MapLoopCastsMcp(this WebApplication app) =>
        app.MapMcp("/mcp").AddEndpointFilter(async (context, next) =>
        {
            var key = context.HttpContext.Request.Headers[McpTools.KeyHeader].ToString();
            if (ScopeFor(key, app.Configuration) is not { } scope) return Results.Unauthorized();
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var fingerprint = Fingerprint(key);
            if (await db.RevokedMcpKeys.AnyAsync(k => k.Fingerprint == fingerprint)) return Results.Unauthorized();
            context.HttpContext.User = Principal(scope);
            return await next(context);
        });

    // The arguments for the audit log, short. The key is a header, never an argument.
    private static string Arguments(IDictionary<string, JsonElement>? args, bool namesOnly)
    {
        var text = args is not { Count: > 0 } ? "{}"
            : namesOnly ? $"{{{string.Join(", ", args.Keys)}}}"
            : JsonSerializer.Serialize(args);
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
