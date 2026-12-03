using LoopCastsWeb.Data;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: agents READ other MCP servers with the official C# SDK client (ModelContextProtocol, already installed).
/// The agent's code names the tool; no AI picks one. Only allowlisted servers and tools:
///   Agents:Mcp:&lt;server&gt;:Url, :Tools (read tools only, e.g. ["list_issues"]), :Key (secrets), :KeyHeader (optional;
///   empty = "Authorization: Bearer &lt;key&gt;"). No server configured = MCP reads off. Writing never goes through here:
///   a change is a proposal (#91). Every call, allowed or not, is in the audit log.
/// </summary>
public class McpReader
{
    private readonly IConfiguration _config;
    private readonly AppDbContext _db;
    private readonly ILoggerFactory _loggers;

    public McpReader(IConfiguration config, AppDbContext db, ILoggerFactory loggers) =>
        (_config, _db, _loggers) = (config, db, loggers);

    /// A server is set up (Url): the caller may try it before its own fallback, without an audit line for "not configured".
    public bool Configured(string server) => !string.IsNullOrEmpty(_config[$"Agents:Mcp:{server}:Url"]);

    public async Task<string?> ReadAsync(string actor, string server, string tool, IReadOnlyDictionary<string, object?>? args = null)
    {
        var section = _config.GetSection($"Agents:Mcp:{server}");
        var url = section["Url"];
        var allowed = section.GetSection("Tools").Get<string[]>() ?? [];
        var problem = string.IsNullOrEmpty(url) ? "This MCP server is not configured (MCP reads off)."
            : !allowed.Contains(tool) ? "Not an allowed read tool for this server." : null;

        if (problem is null)
        {
            try
            {
                var headers = new Dictionary<string, string>();
                if (section["Key"] is { Length: > 0 } key)
                {
                    if (section["KeyHeader"] is { Length: > 0 } header) headers[header] = key;
                    else headers["Authorization"] = $"Bearer {key}";
                }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var transport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(url!), Name = server, AdditionalHeaders = headers,
                }, _loggers);
                await using var client = await McpClient.CreateAsync(transport, loggerFactory: _loggers, cancellationToken: timeout.Token);
                var result = await client.CallToolAsync(tool, args ?? new Dictionary<string, object?>(), cancellationToken: timeout.Token);
                var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
                if (result.IsError != true)
                {
                    await Audit.WriteAsync(_db, actor, "mcp.read", $"{server}/{tool}", "ok");
                    return text;
                }
                problem = "The tool answered with an error.";
            }
            catch (Exception ex)   // server down, timeout, refused key: the agent goes on without this read
            {
                problem = $"MCP call failed ({ex.GetType().Name}).";
            }
        }
        await Audit.WriteAsync(_db, actor, "mcp.read", $"{server}/{tool}", problem);
        return null;
    }
}
