using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #164: the chat's FAQ grows from tickets. The Support agent proposes a question and answer based on tickets from
/// 2+ different people (MCP propose_faq); it is public text in LoopCasts' name, so only Marieke decides (the gate,
/// action faq.add). Approved = a FaqEntry, served by /api/public/faq after n8n/knowledge/faq.md. Admin › Tickets removes one.
/// </summary>
public static partial class Faq
{
    public const string Action = "faq.add", Removed = "faq.removed";
    public const int MaxWaiting = 3;   // Marieke's inbox never fills up with FAQ requests
    public const int QuestionMax = 100;   // the whole question is the request's target and fits the Office card

    public record Draft(string Question, string Answer, int[] Tickets);

    public static Draft? Parse(string payload)
    {
        try { return JsonSerializer.Deserialize<Draft>(payload); }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    public static string OneLine(string text) => Spaces().Replace(text, " ").Trim();

    /// The proposal's target: the question (the same question is not asked twice at once).
    public static string Target(string question) => OneLine(question) is var q && q.Length > QuestionMax ? q[..QuestionMax] : q;

    [GeneratedRegex(@"[^\s@<>]+@[^\s@<>]+\.[a-z]{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex EmailAddress();

    /// #186: how many approved entries the public FAQ (and so every chat question) carries: the newest.
    public const int PublicMax = 30;

    public static async Task<string?> CheckAsync(AppDbContext db, Proposal p)
    {
        if (Parse(p.Payload) is not { Question: { } question, Answer: { } answer } d) return "Give a question and an answer.";
        var (q, a) = (OneLine(question), answer.Trim());
        if (q.Length is < 10 or > QuestionMax) return $"The question: 10 to {QuestionMax} characters.";
        if (a.Length is < 20 or > FaqEntry.AnswerMax) return $"The answer: 20 to {FaqEntry.AnswerMax} characters.";
        // the API serves it as markdown under the FAQ's headings: a line of its own may not start a new section
        if (a.Split('\n').Any(line => line.TrimStart().StartsWith('#'))) return "The answer may not start a line with #.";
        var both = $"{q} {a}";
        if (EmailAddress().IsMatch(both) || Tickets.Mask(both) != both)
            return "An FAQ entry is public: no e-mail address, card or bank number (point to /Contact instead).";
        // #186: the chat puts the FAQ inside <faq> tags in its instructions: an entry can't close them or add its own
        if (both.Contains('<') || both.Contains('>')) return "No < or > in an FAQ entry (the chat reads the FAQ between tags).";
        var ids = (d.Tickets ?? []).Distinct().ToList();
        var emails = await db.Tickets.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => t.Email.ToLower()).ToListAsync();
        if (emails.Count < ids.Count) return "One of those tickets doesn't exist.";
        if (emails.Distinct().Count() < 2) return "Base it on tickets from at least 2 different people.";
        var lower = q.ToLower();
        if (await db.FaqEntries.AnyAsync(f => f.Question.ToLower() == lower)) return "This question is in the FAQ already.";
        // a new request only (Id 0): at approval the request itself is one of the waiting ones
        if (p.Id == 0 && await db.Proposals.CountAsync(x => x.Type == Action && x.Status == ProposalStatus.Pending) >= MaxWaiting)
            return $"{MaxWaiting} FAQ entries already wait for Marieke: propose more after she decided.";
        return null;
    }

    public static Task<string> RunAsync(AppDbContext db, Proposal p, IServiceProvider _)
    {
        var d = Parse(p.Payload)!;
        db.FaqEntries.Add(new FaqEntry { Question = OneLine(d.Question), Answer = d.Answer.Trim(), AddedAt = DateTime.UtcNow, AddedBy = p.DecidedBy ?? "" });
        return Task.FromResult($"Added to the chat's FAQ: \"{OneLine(d.Question)}\"");
    }

    public static Task<string> DescribeAsync(AppDbContext _, string target) => Task.FromResult($"\"{target}\"");

    public static IReadOnlyList<string> Details(Proposal p) => Parse(p.Payload) is { } d
        ? [$"Question: {OneLine(d.Question)}", $"Answer: {d.Answer.Trim()}", $"Asked in {string.Join(", ", (d.Tickets ?? []).Select(t => $"T-{t}"))}"]
        : [];

    /// The approved entries as markdown, added after faq.md (oldest first: the file's order, then the newer ones).
    public static string Markdown(IReadOnlyList<FaqEntry> entries)
    {
        if (entries.Count == 0) return "";
        var text = new StringBuilder("\n\n## More answers from our support team\n");
        foreach (var e in entries) text.Append($"\n### {e.Question}\n{e.Answer}\n");
        return text.ToString();
    }

    /// What the FAQ file covers already: its headings.
    public static IEnumerable<string> Topics(string faqFile) =>
        Regex.Matches(faqFile, @"^##+ (.+)$", RegexOptions.Multiline).Select(m => m.Groups[1].Value.Trim());

    public static async Task<string?> RemoveAsync(AppDbContext db, int id, string who)
    {
        if (await db.FaqEntries.FindAsync(id) is not { } entry) return "This FAQ entry is gone already.";
        db.FaqEntries.Remove(entry);
        Audit.Add(db, who, Removed, id.ToString(), entry.Question);
        await db.SaveChangesAsync();
        return null;
    }
}
