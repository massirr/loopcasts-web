using System.Text.RegularExpressions;

namespace LoopCastsWeb.Tests;

/// The docs an agent reads must match the repo and stay small (#35, docs/analysis/context-budget.md).
/// A renamed file or a growing CLAUDE.md fails CI instead of silently costing tokens or sending agents to the wrong place.
public class DocsTests
{
    private static readonly string Root = PublicApiTests.RepoRoot();

    [Theory]
    [InlineData("CLAUDE.md")]
    [InlineData("docs/handover.md")]
    public void LoadedByDefault_StaysUnder60Lines(string file)
    {
        Assert.InRange(File.ReadAllLines(Path.Combine(Root, file)).Length, 1, 60);
    }

    // `Services/ViesClient.cs`, `docs/log/` ... must exist. Skipped: templates (<issue>), URLs, ../ (outside the repo),
    // and screenshots (a handover may ask for one that isn't taken yet).
    [Theory]
    [InlineData("CLAUDE.md")]
    [InlineData("docs/architecture.md")]
    [InlineData("docs/handover.md")]
    public void PathsInDocs_Exist(string file)
    {
        var missing = Regex.Matches(File.ReadAllText(Path.Combine(Root, file)), "`([^`]+)`")
            .Select(m => m.Groups[1].Value)
            .Where(p => Regex.IsMatch(p, @"^[\w.][\w./-]*(/|\.(cs|cshtml|md|json|yml|mjs|csv))$") && !p.StartsWith("..") && p.Contains('/'))
            .Where(p => !File.Exists(Path.Combine(Root, p)) && !Directory.Exists(Path.Combine(Root, p)))
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]   // #93: the client → tools table in docs/mcp.md is the code's map (Api/McpScopes.cs), row for row
    public void McpDoc_ClientTable_MatchesTheCode()
    {
        var rows = File.ReadAllLines(Path.Combine(Root, "docs", "mcp.md"))
            .Select(l => Regex.Match(l, @"^\| `([a-z-]+)` \| (`[a-z_]+`(?:, `[a-z_]+`)*) \|$"))
            .Where(m => m.Success && LoopCastsWeb.Api.McpScopes.Tools.ContainsKey(m.Groups[1].Value))
            .ToDictionary(m => m.Groups[1].Value, m => Regex.Matches(m.Groups[2].Value, "`([a-z_]+)`").Select(t => t.Groups[1].Value).ToArray());

        Assert.Equal(LoopCastsWeb.Api.McpScopes.Tools.Keys.Order(), rows.Keys.Order());
        Assert.All(LoopCastsWeb.Api.McpScopes.Tools, scope => Assert.Equal(scope.Value, rows[scope.Key]));
    }

    [Fact]
    public void Specs_OnlyTheActiveOneOutsideDone()
    {
        var active = Directory.GetFiles(Path.Combine(Root, "docs", "specs"), "*.md")
            .Select(Path.GetFileName)
            .Where(f => f != "_template.md" && !f!.StartsWith("._"))
            .ToList();

        Assert.True(active.Count <= 1, $"Move merged specs to docs/specs/done/: {string.Join(", ", active)}");
    }

    // Skill spec-close ticks every criterion before the move (#51). ponytail: specs closed before #51 are
    // grandfathered by name instead of rewritten; the list only shrinks.
    private static readonly string[] ClosedBefore51 =
        ["1-customer-login.md", "22-chat-assistant.md", "33-vat-number-check.md", "35-context-budget.md", "43-public-launch-handover.md"];

    [Fact]
    public void DoneSpecs_HaveNoUntickedCriteria()
    {
        var unticked = Directory.GetFiles(Path.Combine(Root, "docs", "specs", "done"), "*.md")
            .Where(f => !Path.GetFileName(f).StartsWith("._") && !ClosedBefore51.Contains(Path.GetFileName(f)))
            .Where(f => File.ReadAllLines(f).Any(l => Regex.IsMatch(l, @"^\s*(-|\d+\.)\s+\[ \]")))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(unticked.Count == 0, $"Tick the criteria (skill spec-close) in: {string.Join(", ", unticked)}");
    }

    [Fact]   // #142: someone new finds the way in on the login page; there is still no free sign-up
    public void LoginPage_OffersBothWaysIn_RegisterStaysAdminOnly()
    {
        var login = File.ReadAllText(Path.Combine(Root, "Areas/Identity/Pages/Account/Login.cshtml"));
        Assert.Contains("asp-page=\"/Pricing\"", login);                  // new customer: the account comes with the payment
        Assert.Contains("asp-route-first=\"1\">Set your password", login);   // invited staff / paid, no password yet
        Assert.Contains("AuthorizeAreaPage(\"Identity\", \"/Account/Register\", \"AdminOnly\")",
            File.ReadAllText(Path.Combine(Root, "Program.cs")));
    }

    // #144: card actions line up through ONE rule in site.css, not a copy per page (Pricing had its own since #18)
    [Theory]
    [InlineData("Pages/Pricing.cshtml")]
    [InlineData("Pages/My.cshtml")]
    [InlineData("Pages/Admin/Agents.cshtml")]
    [InlineData("Pages/Admin/_RequestCard.cshtml")]   // #189: the Approvals card (also on the case page)
    [InlineData("Pages/Admin/People.cshtml")]
    [InlineData("Pages/Admin/Customer.cshtml")]
    public void CardGrid_ActionsUseTheSharedCardFoot(string page)
    {
        // a real class attribute (not a comment), and the one rule in site.css (spacing may change, the rule may not)
        Assert.Matches(@"class=""[^""]*\bcard-foot\b", File.ReadAllText(Path.Combine(Root, page)));
        Assert.Matches(@"\.card-foot\s*\{\s*margin-top:\s*auto", File.ReadAllText(Path.Combine(Root, "wwwroot/css/site.css")));
        var isolated = Path.Combine(Root, page + ".css");
        if (File.Exists(isolated)) Assert.DoesNotContain("margin-top: auto", File.ReadAllText(isolated));
    }
}
