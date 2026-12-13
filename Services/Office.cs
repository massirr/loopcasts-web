using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #162: Marieke's home, Admin › Office, as one JSON the page polls every few seconds. The board has one card per case
/// (#159): a column per stage, a row per agent (the orchestrator's New cases, then each department with its agent), so a
/// hand-off moves the card to another row and the arm carries it. Above it "Waiting for you" (the gate, ADR 0008) and
/// beside it the latest steps of every case. Admin only (StaffService.PageDepartments): case titles may quote a customer.
/// Five small queries a poll: the pauses, the cases, the gate requests, the agents' questions (#197) and the latest
/// steps (one more for the requests' case titles when something waits).
/// </summary>
public class Office(AppDbContext db)
{
    public record Column(string Key, string Name);
    /// The row's agent: working (holds a case), idle (checking in), paused, or away (no check-in for 2 minutes).
    public record Light(string Key, string Name, string State, string Link);
    /// Who = who has it now; Since = since when it is in this stage and with them (UTC); Late = in this stage more than a day.
    public record Card(string Key, string Ref, string Title, string Column, string Who, string Link, DateTime Since, bool Late,
        DateTime? DoneAt = null);
    public record Lane(string Key, string Name, Light Agent, List<Card> Cards, Dictionary<string, int> More);
    /// A gate request: what, about which case, since when, and where Marieke decides it.
    /// Id = the request's id, or for a question (#197) its case's id; Key tells them apart (the page keeps focus by it).
    public record Request(int Id, string What, string? Case, DateTime Since, bool Late, string Link, string Key);
    /// One step of a case (CaseEvent): the id tells the page which steps are new since its last poll.
    public record Step(int Id, DateTime At, string Who, string? WhoLink, string Kind, string Case, string Title, string Text, string Link);
    public record View(List<Column> Columns, List<Lane> Lanes, List<Request> Waiting, List<Step> Feed);

    public static readonly List<Column> Columns =
    [
        .. new[] { CaseStage.New, CaseStage.WithDepartment, CaseStage.Working, CaseStage.WaitingForMarieke }
            .Select(s => new Column(s.ToString(), Cases.Label(s))),
        new(nameof(CaseStage.Done), "Done today"),
    ];
    public const int Cap = 4, FeedSize = 12;   // cards per cell, one per line in 3D (office.js LINES; the rest is "N more"); steps

    /// The rows, top to bottom: the orchestrator (New cases), then each department in Cases.Agents order.
    public static string RowOf(string? department) => department?.ToLowerInvariant() ?? "triage";
    public static string RowName(Cases.AgentInfo a) => a.Department ?? "Triage";

    public async Task<View> LoadAsync(DateTime nowUtc)
    {
        var paused = await db.AgentSettings.Where(s => s.Paused).Select(s => s.Agent).ToListAsync();
        var today = Dashboard.StartUtc(Dashboard.Today(nowUtc));
        var cases = await db.Cases.AsNoTracking().Where(c => c.Stage != CaseStage.Done || c.ClosedAt >= today)
            .Select(c => new { c.Id, c.Title, c.Stage, c.Department, c.Holder, c.Since, c.ClosedAt }).ToListAsync();

        var lanes = Cases.Agents.Select(a =>
        {
            var mine = cases.Where(c => RowOf(c.Department) == RowOf(a.Department)).Select(c => new Card($"case:{c.Id}", $"C-{c.Id}",
                c.Title, c.Stage.ToString(), Who(c.Stage, c.Holder, a), $"/Admin/Case/{c.Id}", Utc(c.Since),
                c.Stage != CaseStage.Done && Approvals.IsLate(c.Since, nowUtc), c.ClosedAt is { } at ? Utc(at) : null)).ToList();
            var state = LightState(paused.Contains(a.Scope) || paused.Contains(Cases.AllAgents), Cases.LastCheckIn(a.Scope),
                cases.Any(c => c.Stage == CaseStage.Working && c.Holder == a.Scope), nowUtc);
            // in a cell: the one that waits longest first; Done: the newest first (the cap keeps what just happened)
            var cells = mine.OrderBy(c => c.Column == nameof(CaseStage.Done) ? -c.DoneAt!.Value.Ticks : c.Since.Ticks)
                .GroupBy(c => c.Column).OrderBy(g => Columns.FindIndex(c => c.Key == g.Key)).ToList();   // left to right
            return new Lane(RowOf(a.Department), RowName(a), new Light(a.Scope, a.Name, state, $"/Admin/Agent/{a.Scope}"),
                cells.SelectMany(g => g.Take(Cap)).ToList(), cells.Where(g => g.Count() > Cap).ToDictionary(g => g.Key, g => g.Count() - Cap));
        }).ToList();

        var fresh = nowUtc.AddDays(-Approvals.DaysValid);   // older pending ones are expired (Approvals marks them)
        var requests = await db.Proposals.AsNoTracking()
            .Where(p => p.Status == ProposalStatus.Pending && Approvals.GateTypes.Contains(p.Type) && p.CreatedAt >= fresh).OrderBy(p => p.CreatedAt)
            .Select(p => new { p.Id, p.Type, p.CaseId, p.Target, p.CreatedAt }).ToListAsync();
        var ids = requests.Select(p => p.CaseId).OfType<int>().ToList();   // its case may be closed before today: not on the board
        var titles = ids.Count == 0 ? [] : await db.Cases.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title);
        var waiting = requests.Select(p => new Request(p.Id, Approvals.Catalogue[p.Type].Title,
            p.CaseId is { } id ? $"C-{id}{(titles.TryGetValue(id, out var t) ? $" {t}" : "")}"
                : p.Type == Faq.Action ? $"\"{p.Target}\"" : null,   // #164: no case of its own; the question says what it is
            Utc(p.CreatedAt), Approvals.IsLate(p.CreatedAt, nowUtc), $"/Admin/Approvals#prop-{p.Id}", $"request:{p.Id}")).ToList();
        // #197: a question an agent asked (ask_question) waits for an answer on its case page; no gate request of the case is pending
        var questions = await db.Cases.AsNoTracking()
            .Where(c => c.Stage == CaseStage.WaitingForMarieke && !db.Proposals.Any(p => p.CaseId == c.Id && p.Status == ProposalStatus.Pending))
            .Select(c => new { c.Id, c.Title, c.Since,
                Who = c.Events.Where(e => e.Kind == Cases.Question).OrderByDescending(e => e.Id).Select(e => e.Actor).FirstOrDefault() })
            .Where(q => q.Who != null).ToListAsync();
        waiting = [.. waiting.Concat(questions.Select(q => new Request(q.Id, $"Question from {Cases.ActorName(q.Who!)}", $"C-{q.Id} {q.Title}",
            Utc(q.Since), Approvals.IsLate(q.Since, nowUtc), $"/Admin/Case/{q.Id}#question", $"question:{q.Id}"))).OrderBy(w => w.Since)];

        var feed = (await db.CaseEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(FeedSize)
                .Join(db.Cases, e => e.CaseId, c => c.Id, (e, c) => new { e.Id, e.At, e.Actor, e.Kind, e.Text, e.CaseId, c.Title }).ToListAsync())
            .Select(e => new Step(e.Id, Utc(e.At), Cases.ActorName(e.Actor), Cases.Agent(e.Actor) is { } a ? $"/Admin/Agent/{a.Scope}" : null,
                e.Kind, $"C-{e.CaseId}", e.Title, Short(e.Text, 160), $"/Admin/Case/{e.CaseId}")).ToList();

        return new(Columns, lanes, waiting, feed);
    }

    /// Paused wins (Marieke stopped it); then away (its minute check stopped: the VM is off, or Hermes is); then working
    /// (it holds a case it took) or idle (it checks in, nothing to do).
    public static string LightState(bool paused, DateTime? lastCheckIn, bool holdsWork, DateTime nowUtc) =>
        paused ? "paused" : !Cases.CheckingIn(lastCheckIn, nowUtc) ? "away" : holdsWork ? "working" : "idle";

    /// Who has the case now, in a word for the card.
    private static string Who(CaseStage stage, string? holder, Cases.AgentInfo row) => stage switch
    {
        CaseStage.WaitingForMarieke => "Marieke",
        CaseStage.New => row.Name,
        _ => Cases.Agent(holder)?.Name ?? row.Name,
    };

    // SQLite gives times back without "UTC" on them: say so, or a browser reads them as local time
    private static DateTime Utc(DateTime at) => DateTime.SpecifyKind(at, DateTimeKind.Utc);

    private static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
