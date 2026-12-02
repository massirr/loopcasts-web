using System.Security.Claims;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Services;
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
        ["customer-service"] = ["list_courses", "list_members"],
        ["finance"] = ["list_courses", "income_summary"],
        ["content"] = ["list_courses", "courses_without_lessons", "propose_publish_course", "add_course", "add_video"],
        ["marketing"] = ["list_courses"],
        ["security"] = ["list_courses"],
        ["coder"] = ["list_courses"],
    };

    public const string ScopeClaim = "mcp_scope";

    /// The scope whose key was sent (constant-time compare), or null = 401. Mcp:Key from #84 still works as the
    /// content key, so a client connected before #93 keeps working.
    public static string? ScopeFor(string sentKey, IConfiguration config)
    {
        foreach (var scope in Tools.Keys)
            if (AutomationApi.SecretMatches(sentKey, config[$"Mcp:Clients:{scope}:Key"])) return scope;
        return AutomationApi.SecretMatches(sentKey, config["Mcp:Key"]) ? "content" : null;
    }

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
                    var args = Arguments(context.Params?.Arguments);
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

    /// /mcp: the key header decides the scope; no or a wrong key = 401.
    public static void MapLoopCastsMcp(this WebApplication app) =>
        app.MapMcp("/mcp").AddEndpointFilter(async (context, next) =>
        {
            if (ScopeFor(context.HttpContext.Request.Headers[McpTools.KeyHeader].ToString(), app.Configuration) is not { } scope)
                return Results.Unauthorized();
            context.HttpContext.User = Principal(scope);
            return await next(context);
        });

    // The arguments for the audit log, short. The key is a header, never an argument.
    private static string Arguments(IDictionary<string, JsonElement>? args)
    {
        var text = args is { Count: > 0 } ? JsonSerializer.Serialize(args) : "{}";
        return text.Length <= 300 ? text : text[..300] + "…";
    }
}
