using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #105/#129: what Admin › Office shows, as one JSON that the page polls every few seconds: the swimlane board (a row
/// per department with its agents' lights, a card per open item or proposal of today) and the agents for the side panel.
/// Everyone on the staff sees the whole board. Instructions, runs and links only where the viewer may open the page
/// (StaffService.MayOpen). No names of customers, no e-mails: references only.
/// </summary>
public class Office
{
    private readonly AppDbContext _db;
    private readonly AgentRunner _runner;
    private readonly StaffService _staff;

    public Office(AppDbContext db, AgentRunner runner, StaffService staff) => (_db, _runner, _staff) = (db, runner, staff);

    public record Run(DateTime At, string Result, int Proposals);
    /// #134: Now = what it is doing while it runs (its latest log line), LastLog = what its last finished run did.
    public record Agent(string Key, string Name, string Owner, string State, DateTime? LastRunAt,
        int Pending, string? Instructions, List<Run> Runs, string? Link, string? Now = null, List<string>? LastLog = null);
    /// #146: People = who is online now or when they were last seen (names only, as on the rows). Only for an Admin:
    /// when colleagues work is working-time data, the other departments see the rows without it.
    public record View(List<Agent> Agents, List<Column> Columns, List<Lane> Lanes, List<Presence> People);
    /// #160: a person who works as an AI agent shows its check-ins: Online = checking in now, LastSeen = the last one.
    public record Presence(string Name, bool Online, DateTime? LastSeen, bool Agent = false);

    // #129: the swimlane board. A card is one item (a ticket, a course, an order...): its key stays the same while it
    // moves from To do to Done, so the page can animate the move. Labels are references only, never customer data.
    public record Column(string Key, string Name);
    public record Light(string Key, string Name, string State);   // an agent: running / failing / paused / idle
    /// #134: Since = since when it waits (UTC; a ticket: the customer's last message, a proposal: when it was made);
    /// Late = waiting longer than Approvals.LateAfter. #145: DoneAt = when it was done (a decision, an answer, a send).
    public record Card(string Key, string Label, string Column, bool Failed, string Detail, string? Link,
        DateTime? Since = null, bool Late = false, DateTime? DoneAt = null);
    /// #134: People = who is in charge of the row (its department's staff; none of its own = the Admins).
    public record Lane(string Key, string Name, string? Link, List<Light> Agents, List<Card> Cards, Dictionary<string, int> More,
        List<string> People);

    public static readonly List<Column> Columns =
        [new("todo", "To do"), new("working", "Agent working"), new("waiting", "Waiting for a human"), new("done", "Done today")];
    public const int Cap = 8;   // cards per cell; the rest is counted in More

    /// The lanes from loose cards. One card
    /// per key: open work wins (waiting > working > todo > done), and a failure anywhere makes it red. The runner doesn't
    /// say which item an agent holds, so while one of the lane's agents runs, the lane's whole To do is "Agent working".
    public static List<Lane> Board(List<(string Lane, Card Card)> cards, List<(string Lane, Light Light)> lights, Func<string, string?> link,
        Func<string?, List<string>>? people = null)
    {
        string[] order = ["waiting", "working", "todo", "done"];
        return Rows.Select(r =>
        {
            var agents = lights.Where(l => l.Lane == r.Key).Select(l => l.Light).ToList();
            var busy = agents.Any(a => a.State == "running");
            var cells = cards.Where(c => c.Lane == r.Key)
                .Select(c => busy && c.Card.Column == "todo" ? c.Card with { Column = "working" } : c.Card)
                .GroupBy(c => c.Key).Select(g =>
                {
                    // the item waits since its earliest part (a ticket's customer, before the draft for it was made)
                    var top = g.MinBy(c => Array.IndexOf(order, c.Column))! with { Since = g.Min(c => c.Since), Late = g.Any(c => c.Late),
                        DoneAt = g.Max(c => c.DoneAt) };
                    return g.FirstOrDefault(c => c.Failed) is { } bad ? top with { Failed = true, Detail = bad.Detail } : top;
                })
                // red first, then what waits longest (#134): the cap never hides a failure or the oldest; Done: the newest
                // first (#145), so what was just approved is on the board for the arm to carry (stable: else source order)
                .OrderByDescending(c => c.Failed).ThenBy(c => c.Since ?? DateTime.MaxValue).ThenByDescending(c => c.DoneAt)
                .GroupBy(c => c.Column).ToList();
            return new Lane(r.Key, r.Name, r.Page is { } page ? link(page) : null, agents,
                cells.SelectMany(g => g.Take(Cap)).ToList(), cells.Where(g => g.Count() > Cap).ToDictionary(g => g.Key, g => g.Count() - Cap),
                people?.Invoke(r.Department) ?? []);
        }).ToList();
    }

    /// The board's rows (office.js draws them in this order) and the page each one links to. The coder agent (#106)
    /// works for IT, so its light sits in that row.
    public static readonly (string Key, string Name, string? Department, string? Page)[] Rows =
    [
        ("support", "Support", StaffService.Support, "/Admin/Tickets"),
        ("content", "Content", StaffService.Content, "/Admin/Courses"),
        ("marketing", "Marketing", StaffService.Marketing, "/Admin/Newsletter"),   // #87
        ("finance", "Finance", StaffService.Finance, "/Admin/Finance"),
        ("approvals", "Approvals", null, "/Admin/Approvals"),
        ("it", "IT and security", StaffService.IT, "/Admin/Audit"),
    ];

    /// A department's row; Admin decisions (an offboarding, #95) go to Approvals.
    public static string RowOf(string? department) => Rows.FirstOrDefault(r => r.Department == department && department != null).Key ?? "approvals";

    public async Task<View> LoadAsync(ClaimsPrincipal user, DateTime nowUtc)
    {
        var fresh = nowUtc.AddDays(-Approvals.DaysValid);   // older pending ones are expired (the inbox marks them)
        var pendingBy = await _db.Proposals.AsNoTracking().Where(p => p.Status == ProposalStatus.Pending && p.CreatedAt >= fresh)
            .Select(p => p.ProposedBy).ToListAsync();

        var seeAgents = StaffService.MayOpen(user, "/Admin/Agents");
        var agents = new List<Agent>();
        var statuses = await _runner.StatusAsync(_db, nowUtc);
        foreach (var s in statuses)
        {
            var stored = !seeAgents ? [] : await _db.AgentRuns.AsNoTracking().Where(r => r.Agent == s.Key)
                .OrderByDescending(r => r.Id).Take(3).ToListAsync();
            var runs = stored.Select(r => new Run(DateTime.SpecifyKind(r.StartedAt, DateTimeKind.Utc), AgentRunner.Describe(r), r.Proposals)).ToList();
            var lastLog = stored.FirstOrDefault(r => r.EndedAt != null)?.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(LogLines).ToList();   // the outcome is last
            agents.Add(new(s.Key, s.Name, s.Owner, s.State, s.LastRunAt, pendingBy.Count(by => by == $"agent: {s.Name}"),
                seeAgents ? s.Instructions : null, runs, seeAgents ? "/Admin/Agents" : null, seeAgents ? s.Now : null, lastLog));
        }

        // ponytail: the staff list costs ~20 small queries per poll; cache it for a minute if polls get heavy
        var staff = await _staff.ListAsync();   // with leavers: an offboarding card still finds its name
        var lights = statuses.Select(s => (RowOf(s.Department), new Light(s.Key, s.Name, s.State))).ToList();
        var people = !user.IsInRole(StaffService.Admin) ? [] : staff.Where(p => !p.AccessOff).Select(p =>
            Cases.Agents.FirstOrDefault(a => a.Email.Equals(p.User.Email, StringComparison.OrdinalIgnoreCase)) is { } agent
                ? new Presence(p.Name, Cases.CheckingIn(Cases.LastCheckIn(agent.Scope), nowUtc), Cases.LastCheckIn(agent.Scope), Agent: true)
                : new Presence(p.Name, StaffService.IsOnline(p.LastSeen, nowUtc), p.LastSeen is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null)).ToList();
        return new(agents, Columns, Board(await CardsAsync(user, nowUtc, staff), lights, page => LinkFor(user, page),
            department => PeopleOf(department, staff)), people);
    }

    public const int LogLines = 6;   // #134: what the agent panel shows of the last run

    /// #134: who is in charge of a department's row: its own staff, or the Admins when it has nobody (Finance is
    /// Marieke, an Admin) and for the Approvals row (Admin decisions). Someone whose access is off isn't in charge.
    public static List<string> PeopleOf(string? department, List<StaffService.Person> everyone)
    {
        var staff = everyone.Where(p => !p.AccessOff).ToList();
        var own = department is null ? [] : staff.Where(p => p.Roles.Contains(department)).Select(p => p.Name).ToList();
        return own.Count > 0 ? own : staff.Where(p => p.Roles.Contains(StaffService.Admin)).Select(p => p.Name).ToList();
    }

    /// A page (with its query) only for someone who may open it.
    private static string? LinkFor(ClaimsPrincipal user, string? page) => page is not null && StaffService.MayOpen(user, page.Split('?')[0]) ? page : null;

    /// #129: every open item and every proposal of today as a loose card (Board merges them). "Today" = the Brussels day.
    private async Task<List<(string Lane, Card Card)>> CardsAsync(ClaimsPrincipal user, DateTime nowUtc, List<StaffService.Person> staff)
    {
        var since = Schedule.StartUtc(Schedule.Today(nowUtc));
        var cards = new List<(string Lane, Card Card)>();
        // SQLite gives times back without "UTC" on them: say so, or a browser reads them as local time
        static DateTime? Utc(DateTime? at) => at is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null;
        Card New(string key, string label, string column, bool failed, string detail, string? link, DateTime? waiting, DateTime? done = null) =>
            new(key, label, column, failed, detail, link, Utc(waiting), waiting is { } x && Approvals.IsLate(x, nowUtc), Utc(done));
        void Add(string lane, string key, string label, string column, string detail, string? page, bool failed = false,
            DateTime? waiting = null, DateTime? done = null) =>
            cards.Add((lane, New(key, label, column, failed, detail, LinkFor(user, page), waiting, done)));

        // Support: a new question is To do, unless the support rules say a person must answer it (#98: no draft then)
        foreach (var t in await _db.Tickets.AsNoTracking().Include(t => t.Messages).Where(t => t.Status == TicketStatus.New)
                     .OrderBy(t => t.WaitingSince).ToListAsync())
        {
            var why = CustomerServiceAgent.Assess(t).NeedsPerson;
            Add("support", $"ticket:{t.Id}", t.Reference, why is null ? "todo" : "waiting",
                why is null ? "New question" : $"Needs a person: {why}", $"/Admin/Ticket?id={t.Id}", waiting: t.WaitingSince);
        }
        foreach (var t in await _db.Tickets.Where(t => t.Messages.Any(m => m.FromStaff && m.At >= since))
                     .Select(t => new { t.Id, At = t.Messages.Where(m => m.FromStaff).Max(m => m.At) }).ToListAsync())
            Add("support", $"ticket:{t.Id}", new Ticket { Id = t.Id }.Reference, "done", "Answered today", $"/Admin/Ticket?id={t.Id}", done: t.At);

        foreach (var c in await CourseCatalogue.WithoutLessons(_db.Courses).Select(c => new { c.Id, c.Title }).ToListAsync())
            Add("content", $"course:{c.Id}", c.Title, "todo", "No lessons yet", $"/Admin/Course?id={c.Id}");
        // #138: approved outlines the content agent writes, a lesson a minute: the course it is on = working, the rest wait
        var paused = await _db.AgentSettings.AnyAsync(s => s.Agent == ContentAgent.Definition.Key && s.Paused);
        var writing = await ContentAgent.ToWrite(_db).Select(c => new { c.Id, c.Title, All = c.Videos.Count,
            Written = c.Videos.Count(v => v.Status == VideoStatus.Live) }).ToListAsync();
        foreach (var (c, i) in writing.Select((c, i) => (c, i)))
            Add("content", $"course:{c.Id}", c.Title, i == 0 && !paused ? "working" : "todo", $"{c.Written} of {c.All} lessons written",
                $"/Admin/Course?id={c.Id}");

        // Finance: a Stripe payment without invoice is its order (#99); the other mismatches have no order, their text
        // (amounts, invoice numbers) stays on Admin › Finance and only gives the card a stable key
        var mismatches = await Finance.MismatchesAsync(_db);
        var paymentIds = mismatches.Select(m => m.StripeId).OfType<string>().ToList();
        var orderOf = await _db.Orders.AsNoTracking().Where(o => o.PaymentId != null && paymentIds.Contains(o.PaymentId))
            .ToDictionaryAsync(o => o.PaymentId!, o => o.Id);
        foreach (var m in mismatches)
            if (m.StripeId is { } paid && orderOf.TryGetValue(paid, out var order))
                Add("finance", $"order:{order}", $"Order {order}", "todo", Finance.Label(m.Problem), "/Admin/Finance");
            else
                Add("finance", $"mismatch:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(m.Text)))[..10]}",
                    Finance.Label(m.Problem), "todo", "See Admin › Finance", "/Admin/Finance");

        foreach (var sent in await _db.SentNewsletters.AsNoTracking().Where(n => n.SentAt >= since).Select(n => n.SentAt).ToListAsync())
        {
            var month = Schedule.Today(sent).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            Add("marketing", $"newsletter:{month}", $"Newsletter {month}", "done", "Sent today", "/Admin/Newsletter", done: sent);
        }

        // Proposals: pending = waiting for a human; decided today = done; a failed approval stays red in Waiting, an
        // approved one whose follow-up failed (the audit log says so, #99) is red in Done
        var fresh = nowUtc.AddDays(-Approvals.DaysValid);
        var proposals = await _db.Proposals.AsNoTracking()
            .Where(p => (p.Status == ProposalStatus.Pending && p.CreatedAt >= fresh) || (p.DecidedAt >= since &&
                (p.Status == ProposalStatus.Approved || p.Status == ProposalStatus.Rejected || p.Status == ProposalStatus.Failed)))
            .OrderBy(p => p.CreatedAt)   // without Payload (draft texts): not needed here
            .Select(p => new Proposal { Id = p.Id, Type = p.Type, Target = p.Target, Department = p.Department, Status = p.Status,
                CreatedAt = p.CreatedAt, DecidedAt = p.DecidedAt })
            .ToListAsync();
        var followUpFailed = (await _db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == "proposal.failed" && a.Actor == "system" && a.At >= since).Select(a => a.Target).ToListAsync()).ToHashSet();
        var courseIds = proposals.Where(p => p.Type.StartsWith("course.")).Select(p => int.TryParse(p.Target, out var id) ? id : 0).ToList();
        var titles = await _db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id.ToString(), c => c.Title);
        foreach (var p in proposals)
        {
            var name = Approvals.Catalogue.TryGetValue(p.Type, out var action) ? action.Title : p.Type;
            var (key, label) = p.Type switch
            {
                "ticket.reply" => ($"ticket:{p.Target}", $"T-{p.Target}"),
                "course.publish" or "course.lessons" => ($"course:{p.Target}", titles.GetValueOrDefault(p.Target, $"Course {p.Target}")),
                "order.markpaid" => ($"order:{p.Target}", $"Order {p.Target}"),
                MarketingAgent.SendAction => ($"newsletter:{p.Target}", $"Newsletter {p.Target}"),
                "staff.offboard" => ($"proposal:{p.Id}", Approvals.MayDecide(user, p)   // a leaver's name only for who decides
                    ? staff.FirstOrDefault(s => s.User.Id == p.Target)?.Name ?? "An employee" : "An employee"),
                CoderAgent.DoneAction or CoderAgent.CloseAction => ($"issue:{p.Target}", $"Issue #{p.Target}"),
                _ => ($"proposal:{p.Id}", name),   // a customer's account (no name on the board), a new GitHub issue
            };
            var (column, detail, failed) = p.Status switch
            {
                ProposalStatus.Pending => ("waiting", $"{name}: waiting for approval", false),
                ProposalStatus.Failed => ("waiting", $"{name}: it failed when approved, see Approvals", true),
                ProposalStatus.Rejected => ("done", $"{name}: rejected", false),
                _ when followUpFailed.Contains($"proposal {p.Id}") => ("done", $"{name}: approved, but what had to follow failed (Audit log)", true),
                _ => ("done", $"{name}: approved", false),
            };
            // waiting for a person: a pending one since it was made, a failed one since it failed (#134)
            var waiting = column != "waiting" ? (DateTime?)null : p.Status == ProposalStatus.Pending ? p.CreatedAt : p.DecidedAt;
            cards.Add((RowOf(p.Department), New(key, label, column, failed, detail,
                Approvals.MayDecide(user, p) ? LinkFor(user, "/Admin/Approvals") : null, waiting, column == "done" ? p.DecidedAt : null)));   // their inbox only lists their own
        }
        return cards;
    }
}
