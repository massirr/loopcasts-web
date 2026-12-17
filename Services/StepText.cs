using System.Text.RegularExpressions;

namespace LoopCastsWeb.Services;

/// <summary>
/// Makes the site's and the agents' step texts readable (timelines, step lists, questions, requests): a hand-off
/// "New → Content: …" becomes a short move line, inline numbered points "(1) … (2) …" become a real list, long runs
/// of sentences become short paragraphs, and a closing "Ticket T-79, from the form." becomes a quiet reference line.
/// Pure text in, structure out: the partial `_StepText` renders it and Razor still encodes every piece.
/// </summary>
public static partial class StepText
{
    public abstract record Block;
    public sealed record Paragraph(string Text) : Block;
    public sealed record List(IReadOnlyList<string> Items, bool Numbered) : Block;
    public sealed record Parsed(string? Move, IReadOnlyList<Block> Blocks, string? Reference);

    /// A paragraph longer than this is split at sentence ends (sentences grouped up to about this length).
    public const int ParagraphMax = 220;

    public static Parsed Parse(string? text)
    {
        var rest = (text ?? "").Replace("\r\n", "\n").Trim();

        string? move = null;
        if (Move().Match(rest) is { Success: true } m)
        {
            move = $"{m.Groups["from"].Value.Trim()} → {m.Groups["to"].Value.Trim()}";
            rest = rest[m.Length..].TrimStart();
        }

        string? reference = null;
        if (Reference().Match(rest) is { Success: true } r && r.Index > 0)
        {
            reference = r.Groups["ref"].Value.Trim();
            rest = rest[..r.Index].TrimEnd();
        }

        var blocks = new List<Block>();
        foreach (var chunk in Chunks().Split(rest).Select(c => c.Trim()).Where(c => c.Length > 0))
            blocks.AddRange(ChunkBlocks(chunk));
        return new(move, blocks, reference);
    }

    /// One chunk (text between blank lines): runs of bullet lines or numbered lines become lists (a lead line above
    /// them stays a paragraph); every other line is read on its own: inline points, else short paragraphs.
    private static IEnumerable<Block> ChunkBlocks(string chunk)
    {
        var lines = chunk.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var result = new List<Block>();
        for (var i = 0; i < lines.Count;)
        {
            var marker = Bullet().IsMatch(lines[i]) ? Bullet() : NumberedLine().IsMatch(lines[i]) ? NumberedLine() : null;
            var run = marker is null ? 0 : lines.Skip(i).TakeWhile(l => marker.IsMatch(l)).Count();
            if (run >= 2)
            {
                result.Add(new List(lines.Skip(i).Take(run).Select(l => marker!.Replace(l, "")).ToList(), Numbered: marker == NumberedLine()));
                i += run;
            }
            else result.AddRange(LineBlocks(lines[i++]));
        }
        return result;
    }

    private static IEnumerable<Block> LineBlocks(string line)
    {
        if (InlinePoints(line) is not { } points) return Paragraphs(line);
        var result = new List<Block>();
        if (points.Lead.Length > 0) result.AddRange(Paragraphs(points.Lead));
        // a closing sentence after the last point's question ("… right away? I will wait.") is not part of it
        var last = points.Items[^1];
        var q = last.LastIndexOf("? ", StringComparison.Ordinal);
        string? after = null;
        if (q > 0 && char.IsUpper(last[q + 2]) && !last[(q + 2)..].Contains('?'))
        {
            after = last[(q + 2)..].Trim();
            points.Items[^1] = last[..(q + 1)];
        }
        result.Add(new List(points.Items, Numbered: true));
        if (after is not null) result.AddRange(Paragraphs(after));
        return result;
    }

    /// "(1) a (2) b" → lead + [a, b]; also "1) a 2) b". Only a run 1, 2, 3, … counts,
    /// so "(id 1) … (id 4)" in a sentence is never a list.
    private static (string Lead, List<string> Items)? InlinePoints(string text)
    {
        foreach (var marker in new[] { ParenPoint(), BarePoint() })
        {
            var hits = new List<Match>();
            foreach (Match m in marker.Matches(text))
                if (int.Parse(m.Groups["n"].Value) == hits.Count + 1) hits.Add(m);
            if (hits.Count < 2) continue;
            var items = new List<string>();
            for (var i = 0; i < hits.Count; i++)
            {
                var start = hits[i].Index + hits[i].Length;
                var end = i + 1 < hits.Count ? hits[i + 1].Index : text.Length;
                items.Add(text[start..end].Trim());
            }
            return (text[..hits[0].Index].Trim(), items);
        }
        return null;
    }

    /// Long text → short paragraphs at sentence ends (a period, ? or ! followed by a capital), never mid-sentence.
    private static List<Block> Paragraphs(string text)
    {
        if (text.Length <= ParagraphMax) return [new Paragraph(text)];
        var result = new List<Block>();
        var current = "";
        foreach (var sentence in SentenceEnd().Split(text))
        {
            if (current.Length > 0 && current.Length + sentence.Length > ParagraphMax)
            {
                result.Add(new Paragraph(current));
                current = "";
            }
            current = current.Length == 0 ? sentence : $"{current} {sentence}";
        }
        if (current.Length > 0) result.Add(new Paragraph(current));
        return result;
    }

    [GeneratedRegex(@"^(?<from>[A-Z][\w ]{0,30}?) → (?<to>[A-Z][\w ()]{0,40}?):\s")]
    private static partial Regex Move();
    [GeneratedRegex(@"(?:^|\s)(?<ref>(?:Ticket|Case|Order|Task) [A-Z]?-?\d+,[^.]{1,40}\.)$")]
    private static partial Regex Reference();
    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex Chunks();
    [GeneratedRegex(@"^(?:[-•*]\s+)")]
    private static partial Regex Bullet();
    [GeneratedRegex(@"^\d{1,2}[.)]\s+")]
    private static partial Regex NumberedLine();
    [GeneratedRegex(@"(?:^|(?<=\s))\((?<n>\d{1,2})\)\s+")]
    private static partial Regex ParenPoint();
    [GeneratedRegex(@"(?:^|(?<=\s))(?<n>\d{1,2})\)\s+")]
    private static partial Regex BarePoint();
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z""'(])")]
    private static partial Regex SentenceEnd();
}
