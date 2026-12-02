using System.Net.Http.Json;
using System.Text.Json;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #104: optional AI polish. ONE short Claude call that only rewrites an agent's template text in the agent's style
/// (its instructions). The code already decided what happens; the AI never picks an action.
/// No key (Anthropic:ApiKey), a timeout, an error, a refusal or an odd answer → the template text, so a run never
/// fails because of AI. Plain REST like StripeService (no SDK package).
/// </summary>
public class TextPolish
{
    public const string DefaultModel = "claude-opus-5-5";   // Anthropic:Model overrides it (a cheaper model is fine)

    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<TextPolish> _logger;

    public TextPolish(HttpClient http, IConfiguration config, ILogger<TextPolish> logger) =>
        (_http, _config, _logger) = (http, config, logger);

    public bool On => !string.IsNullOrEmpty(_config["Anthropic:ApiKey"]);

    public async Task<string> PolishAsync(string template, string style, int maxLength = 1000)
    {
        if (!On) return template;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
            {
                Content = JsonContent.Create(new
                {
                    model = _config["Anthropic:Model"] ?? DefaultModel,
                    max_tokens = 2048,
                    system = "You rewrite one short text for LoopCasts BV, a small company selling video courses. "
                        + "Keep every fact, number, title and link exactly as given and add no new facts. "
                        + "Answer with the rewritten text only, in the language of the text.\n\n"
                        + "How this agent writes:\n" + style,
                    messages = new[] { new { role = "user", content = template } },
                    output_config = new { effort = "low" },   // a rewrite needs little thinking
                    fallbacks = "default",                     // a declined request is retried on a fallback model
                }),
            };
            request.Headers.Add("x-api-key", _config["Anthropic:ApiKey"]);
            request.Headers.Add("anthropic-version", "2026-10-21");
            request.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");

            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Text polish: Claude answered {Status}; using the template", (int)response.StatusCode);
                return template;
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (json.RootElement.GetProperty("stop_reason").GetString() != "end_turn") return template;   // refusal, cut off
            var text = string.Concat(json.RootElement.GetProperty("content").EnumerateArray()
                .Where(b => b.GetProperty("type").GetString() == "text")
                .Select(b => b.GetProperty("text").GetString())).Trim();
            return text.Length > 0 && text.Length <= maxLength ? text : template;
        }
        catch (Exception ex)   // any failure (timeout, network, unexpected JSON) = the template; never the key in logs
        {
            _logger.LogWarning("Text polish failed ({Error}); using the template", ex.GetType().Name);
            return template;
        }
    }
}
