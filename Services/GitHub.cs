using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LoopCastsWeb.Services;

/// <summary>
/// #106: the LoopCasts repo and board on GitHub, for the Coder agent (reads) and its approved proposals (writes).
/// GitHub:Repo = "owner/name" (appsettings; empty = GitHub off, e.g. in tests), GitHub:Project = the board's number.
/// Reads of the public repo work without a token; the board (GraphQL) and every write need GitHub:Token (secret:
/// user-secrets or App Service settings). The token only goes into the Authorization header: never logged or audited.
/// Every call that fails returns null/false and is logged without the token; the caller decides what that means.
/// </summary>
public partial class GitHub
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<GitHub> _logger;

    public GitHub(HttpClient http, IConfiguration config, ILogger<GitHub> logger) => (_http, _config, _logger) = (http, config, logger);

    public string? Repo => _config["GitHub:Repo"] is { } repo && repo.Split('/') is [{ Length: > 0 }, { Length: > 0 }] ? repo : null;
    public bool On => Repo is not null;
    public bool CanWrite => On && !string.IsNullOrEmpty(_config["GitHub:Token"]);
    private string Owner => Repo!.Split('/')[0];

    /// The roadmap issue (#103): items it mentions are never closed by an agent.
    public const int Roadmap = 103;
    public const string Done = "Done";

    public record Issue(int Number, string Title, string Body, DateTime UpdatedAt, string Url, bool Closed, string[] Labels);
    public record Card(string ItemId, int Issue, bool Closed, string? Status);
    public record Board(string ProjectId, string StatusFieldId, string DoneOptionId, List<Card> Cards);
    /// A new issue as the Coder agent proposes it (the proposal's payload). Source = what it came from (the target).
    public record Draft(string Title, string Body, string[] Labels);
    /// What the Coder agent sees in one run. Board = null without a token (GraphQL needs one).
    public record Snapshot(List<Issue> Open, HashSet<int> RoadmapItems, Board? Board, bool CanWrite);

    // ---- reads ---------------------------------------------------------------------------------------------------

    /// Open issues (not pull requests), newest first; at most 100 (ponytail: one page; page when the repo has more).
    public async Task<List<Issue>?> OpenIssuesAsync() =>
        On && await SendAsync(HttpMethod.Get, $"repos/{Repo}/issues?state=open&per_page=100") is JsonArray list ? Issues(list) : null;

    public async Task<Issue?> IssueAsync(int number) =>
        On && await SendAsync(HttpMethod.Get, $"repos/{Repo}/issues/{number}") is JsonObject o ? ToIssue(o) : null;

    /// The issue numbers the roadmap mentions (and the roadmap itself). Null = it couldn't be read: then nothing is closed.
    public async Task<HashSet<int>?> RoadmapItemsAsync() =>
        await IssueAsync(Roadmap) is { } roadmap
            ? [Roadmap, .. IssueRef().Matches(roadmap.Body).Select(m => int.Parse(m.Groups[1].Value))]
            : null;

    /// Issues from GitHub's REST answer or an MCP server's text (an array, or { "issues": [...] }). Null = not that shape.
    public static List<Issue>? ParseIssues(string? json)
    {
        try
        {
            return JsonNode.Parse(json ?? "") switch
            {
                JsonArray list => Issues(list),
                JsonObject { } o when o["issues"] is JsonArray list => Issues(list),
                _ => null,
            };
        }
        catch (JsonException) { return null; }
    }

    /// The open issues of a list. Null when one entry can't be read (another shape): no list is safer than a wrong one,
    /// because "stale" and "duplicate" are decided on it (then the MCP text falls back to the REST API).
    private static List<Issue>? Issues(JsonArray list)
    {
        var issues = new List<Issue>();
        foreach (var node in list)
        {
            if (node is not JsonObject o) return null;
            if (o["pull_request"] is not null) continue;
            if (ToIssue(o) is not { } issue) return null;
            if (!issue.Closed) issues.Add(issue);
        }
        return issues;
    }

    /// Null = not an issue we can read: no number, title or date (without a date "stale" can't be told).
    private static Issue? ToIssue(JsonObject o)
    {
        try
        {
            if (o["number"]?.GetValue<int>() is not { } number || o["title"]?.GetValue<string>() is not { } title
                || !DateTime.TryParse((o["updated_at"] ?? o["updatedAt"])?.GetValue<string>(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var updated))
                return null;
            var labels = (o["labels"] as JsonArray ?? []).Select(l => l is JsonObject lo ? lo["name"]?.GetValue<string>() : l?.GetValue<string>())
                .OfType<string>().ToArray();
            return new(number, title, o["body"]?.GetValue<string>() ?? "", updated,
                (o["html_url"] ?? o["url"])?.GetValue<string>() ?? "", o["state"]?.GetValue<string>()?.ToLowerInvariant() == "closed", labels);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return null; }   // a field of another type
    }

    /// The board's cards with their Status (needs the token). Null = no token, no board or no answer.
    public async Task<Board?> BoardAsync()
    {
        if (!CanWrite || !int.TryParse(_config["GitHub:Project"], out var project)) return null;
        const string query = """
            query($owner: String!, $number: Int!, $after: String) { user(login: $owner) { projectV2(number: $number) {
              id field(name: "Status") { ... on ProjectV2SingleSelectField { id options { id name } } }
              items(first: 100, after: $after) { pageInfo { hasNextPage endCursor } nodes { id
                fieldValueByName(name: "Status") { ... on ProjectV2ItemFieldSingleSelectValue { name } }
                content { ... on Issue { number state repository { nameWithOwner } } } } } } } }
            """;
        Board? board = null;
        string? after = null;
        for (var page = 0; page < 5; page++)   // ponytail: 500 cards at most
        {
            var data = await GraphQlAsync(query, new { owner = Owner, number = project, after });
            if (data?["user"]?["projectV2"] is not JsonObject p) return null;
            var done = (p["field"]?["options"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(o => o["name"]?.GetValue<string>() == Done);
            if (done is null) return null;   // a board without a "Done" column: nothing to move
            board ??= new(p["id"]!.GetValue<string>(), p["field"]!["id"]!.GetValue<string>(), done["id"]!.GetValue<string>(), []);
            foreach (var item in (p["items"]?["nodes"] as JsonArray ?? []).OfType<JsonObject>())
                if (item["content"] is JsonObject c && c["number"] is not null
                    && c["repository"]?["nameWithOwner"]?.GetValue<string>()?.Equals(Repo, StringComparison.OrdinalIgnoreCase) == true)
                    board.Cards.Add(new(item["id"]!.GetValue<string>(), c["number"]!.GetValue<int>(),
                        c["state"]?.GetValue<string>() == "CLOSED", item["fieldValueByName"]?["name"]?.GetValue<string>()));
            if (p["items"]?["pageInfo"]?["hasNextPage"]?.GetValue<bool>() != true) break;
            after = p["items"]!["pageInfo"]!["endCursor"]?.GetValue<string>();
        }
        return board;
    }

    /// One run's view: open issues (from an MCP server's text when given and readable, else the REST API), the roadmap
    /// and the board. Null = GitHub off or the issues couldn't be read (then the duplicate guard can't work: no proposals).
    public async Task<Snapshot?> SnapshotAsync(string? mcpIssues)
    {
        if (!On) return null;
        var open = ParseIssues(mcpIssues) ?? await OpenIssuesAsync();
        var roadmap = await RoadmapItemsAsync();
        return open is null || roadmap is null ? null : new(open, roadmap, await BoardAsync(), CanWrite);
    }

    // ---- writes (only from an approved proposal, Approvals) ---------------------------------------------------------

    /// The new issue's link, or null.
    public async Task<string?> CreateIssueAsync(Draft draft) =>
        CanWrite && await SendAsync(HttpMethod.Post, $"repos/{Repo}/issues", new { title = draft.Title, body = draft.Body, labels = draft.Labels })
            is JsonObject o ? o["html_url"]?.GetValue<string>() : null;

    /// Comments why, then closes it as "not planned".
    public async Task<bool> CloseIssueAsync(int number, string comment) =>
        CanWrite
        && await SendAsync(HttpMethod.Post, $"repos/{Repo}/issues/{number}/comments", new { body = comment }) is not null
        && await SendAsync(HttpMethod.Patch, $"repos/{Repo}/issues/{number}", new { state = "closed", state_reason = "not_planned" }) is not null;

    public async Task<bool> MoveToDoneAsync(Board board, Card card)
    {
        const string mutation = """
            mutation($p: ID!, $i: ID!, $f: ID!, $o: String!) { updateProjectV2ItemFieldValue(input: {
              projectId: $p, itemId: $i, fieldId: $f, value: { singleSelectOptionId: $o } }) { projectV2Item { id } } }
            """;
        return CanWrite && await GraphQlAsync(mutation, new { p = board.ProjectId, i = card.ItemId, f = board.StatusFieldId, o = board.DoneOptionId }) is not null;
    }

    // ---- HTTP ---------------------------------------------------------------------------------------------------------

    private async Task<JsonNode?> GraphQlAsync(string query, object variables) =>
        await SendAsync(HttpMethod.Post, "graphql", new { query, variables }) is JsonObject o && o["errors"] is null ? o["data"] : null;

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("LoopCastsWeb");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (_config["GitHub:Token"] is { Length: > 0 } token) request.Headers.Authorization = new("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await _http.SendAsync(request);
            if (response.IsSuccessStatusCode) return JsonNode.Parse(await response.Content.ReadAsStringAsync());
            _logger.LogWarning("GitHub {Method} {Path}: {Status}", method, path.Split('?')[0], (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning("GitHub {Method} {Path} failed ({Error})", method, path.Split('?')[0], ex.GetType().Name);
        }
        return null;
    }

    [GeneratedRegex(@"#(\d+)\b")]
    private static partial Regex IssueRef();
}
