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
/// #105: what the live 3D office (Admin › Office) shows, as one JSON that the page polls every few seconds.
/// Everyone on the staff sees the whole office: rooms with their open work COUNTS, the people at their desks, the
/// agents and their state. Instructions, runs and links only where the viewer may open the page (StaffService.MayOpen).
/// No names of customers, no e-mails: counts and staff names only.
/// </summary>
public class Office
{
    private readonly AppDbContext _db;
    private readonly AgentRunner _runner;
    private readonly StaffService _staff;

    public Office(AppDbContext db, AgentRunner runner, StaffService staff) => (_db, _runner, _staff) = (db, runner, staff);

    public record Room(string Key, string Name, int Open, string Work, string? Link);
    public record Person(string Name, string Room, int Waiting);
    public record Run(DateTime At, string Result, int Proposals);
    public record Agent(string Key, string Name, string Owner, string Room, string DataRoom, string State, DateTime? LastRunAt,
        int Pending, string? Instructions, List<Run> Runs, string? Link);
    public record View(List<Room> Rooms, List<Person> People, List<Agent> Agents, List<Column> Columns, List<Lane> Lanes);

    // #129: the swimlane board. A card is one item (a ticket, a course, an order...): its key stays the same while it
    // moves from To do to Done, so the page can animate the move. Labels are references only, never customer data.
    public record Column(string Key, string Name);
    public record Light(string Key, string Name, string State);   // an agent: running / failing / paused / idle
    public record Card(string Key, string Label, string Column, bool Failed, string Detail, string? Link);
    public record Lane(string Key, string Name, string? Link, List<Light> Agents, List<Card> Cards, Dictionary<string, int> More);

    public static readonly List<Column> Columns =
        [new("todo", "To do"), new("working", "Agent working"), new("waiting", "Waiting for a human"), new("done", "Done today")];
    public const int Cap = 8;   // cards per cell; the rest is counted in More

    /// The lanes (the rooms without reception and coder: the coder agent's light sits in IT) from loose cards. One card
    /// per key: open work wins (waiting > working > todo > done), and a failure anywhere makes it red. The runner doesn't
    /// say which item an agent holds, so while one of the lane's agents runs, the lane's whole To do is "Agent working".
    public static List<Lane> Board(List<(string Lane, Card Card)> cards, List<(string Lane, Light Light)> lights, Func<string, string?> link)
    {
        string[] order = ["waiting", "working", "todo", "done"];
        return Rooms.Where(r => r.Key is not ("reception" or "coder")).Select(r =>
        {
            var agents = lights.Where(l => l.Lane == r.Key).Select(l => l.Light).ToList();
            var busy = agents.Any(a => a.State == "running");
            var cells = cards.Where(c => c.Lane == r.Key)
                .Select(c => busy && c.Card.Column == "todo" ? c.Card with { Column = "working" } : c.Card)
                .GroupBy(c => c.Key).Select(g =>
                {
                    var top = g.MinBy(c => Array.IndexOf(order, c.Column))!;
                    return g.FirstOrDefault(c => c.Failed) is { } bad ? top with { Failed = true, Detail = bad.Detail } : top;
                })
                .OrderByDescending(c => c.Failed)   // red first: the cap never hides a failure (stable: else source order)
                .GroupBy(c => c.Column).ToList();
            return new Lane(r.Key, r.Name, r.Page is { } page ? link(page) : null, agents,
                cells.SelectMany(g => g.Take(Cap)).ToList(), cells.Where(g => g.Count() > Cap).ToDictionary(g => g.Key, g => g.Count() - Cap));
        }).ToList();
    }

    /// The rooms (office.js draws them in this order) and the page each one links to. Coder = the coder agent (#106).
    public static readonly (string Key, string Name, string? Department, string? Page)[] Rooms =
    [
        ("reception", "Reception", null, "/Admin/Orders"),
        ("support", "Support", StaffService.Support, "/Admin/Tickets"),
        ("content", "Content", StaffService.Content, "/Admin/Courses"),
        ("marketing", "Marketing", StaffService.Marketing, "/Admin/Newsletter"),   // #87
        ("finance", "Finance", StaffService.Finance, "/Admin/Finance"),
        ("approvals", "Approvals", null, "/Admin/Approvals"),
        ("it", "IT and security", StaffService.IT, "/Admin/Audit"),
        ("coder", "Coder", null, null),
    ];

    /// A department's room; an Admin without a department sits by Approvals (they decide for everyone).
    public static string RoomOf(string? department) => Rooms.FirstOrDefault(r => r.Department == department && department != null).Key ?? "approvals";

    public static string HomeOf(AgentDef agent) => agent.Key == "coder" ? "coder" : RoomOf(agent.Department);

    /// Where an agent walks while it works: the room of its data. The course catalogue is what customers see.
    /// The customer service agent reads the customer's plans and invoices (the orders desk) for its drafts.
    private static readonly Dictionary<string, string> DataRooms = new() { ["content"] = "reception", ["customer-service"] = "reception" };

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    public async Task<View> LoadAsync(ClaimsPrincipal user, DateTime nowUtc)
    {
        var fresh = nowUtc.AddDays(-Approvals.DaysValid);   // older pending ones are expired (the inbox marks them)
        var pending = await _db.Proposals.AsNoTracking().Where(p => p.Status == ProposalStatus.Pending && p.CreatedAt >= fresh)
            .Select(p => new { p.Department, p.ProposedBy }).ToListAsync();
        int Waiting(string? department) => department is null ? pending.Count : pending.Count(p => p.Department == department);

        // The work each room has open (the same rules as the dashboard and the pages they link to)
        List<Finance.Mismatch> mismatches;
        var own = new Dictionary<string, (int N, string Text)>
        {
            ["reception"] = (await _db.Orders.CountAsync(o => !o.IsPaid), "order(s) waiting for payment"),
            ["support"] = (await _db.Tickets.CountAsync(t => t.Status == TicketStatus.New), "ticket(s) waiting for us"),
            ["content"] = (await CourseCatalogue.WithoutLessons(_db.Courses).CountAsync(), "course(s) without lessons"),
            ["finance"] = ((mismatches = await Finance.MismatchesAsync(_db)).Count, "Stripe mismatch(es)"),
            ["approvals"] = (pending.Count, "proposal(s) waiting"),
        };
        var rooms = Rooms.Select(r =>
        {
            var parts = new List<(int N, string Text)>();
            if (own.TryGetValue(r.Key, out var work)) parts.Add(work);
            if (r.Department is not null) parts.Add((Waiting(r.Department), "approval(s) waiting"));
            var open = parts.Where(p => p.N > 0).ToList();
            return new Room(r.Key, r.Name, open.Sum(p => p.N),
                open.Count == 0 ? "Nothing open" : string.Join(", ", open.Select(p => $"{p.N} {p.Text}")),
                r.Page is { } page && StaffService.MayOpen(user, page) ? page : null);
        }).ToList();

        var staff = await _staff.ListAsync();
        var people = staff.Where(p => !p.AccessOff).Select(p =>
        {
            var department = p.Roles.FirstOrDefault(r => r != StaffService.Admin);
            return new Person(p.Name, RoomOf(department), Waiting(department));
        }).ToList();

        var seeAgents = StaffService.MayOpen(user, "/Admin/Agents");
        var agents = new List<Agent>();
        var statuses = await _runner.StatusAsync(_db, nowUtc);
        foreach (var s in statuses)
        {
            var def = AgentRunner.Find(s.Key)!;
            var runs = !seeAgents ? [] : (await _db.AgentRuns.AsNoTracking().Where(r => r.Agent == s.Key)
                    .OrderByDescending(r => r.Id).Take(3).ToListAsync())
                .Select(r => new Run(DateTime.SpecifyKind(r.StartedAt, DateTimeKind.Utc), AgentRunner.Describe(r), r.Proposals)).ToList();
            var home = HomeOf(def);
            agents.Add(new(s.Key, s.Name, s.Owner, home, DataRooms.GetValueOrDefault(s.Key, home), s.State, s.LastRunAt,
                pending.Count(p => p.ProposedBy == $"agent: {s.Name}"), seeAgents ? s.Instructions : null, runs,
                seeAgents ? "/Admin/Agents" : null));
        }

        var lights = statuses.Select(s => (RoomOf(s.Department), new Light(s.Key, s.Name, s.State))).ToList();
        return new(rooms, people, agents, Columns, Board(await CardsAsync(user, nowUtc, mismatches, staff), lights, page => LinkFor(user, page)));
    }

    /// A page (with its query) only for someone who may open it.
    private static string? LinkFor(ClaimsPrincipal user, string? page) => page is not null && StaffService.MayOpen(user, page.Split('?')[0]) ? page : null;

    /// #129: every open item and every proposal of today as a loose card (Board merges them). "Today" = the Brussels day.
    private async Task<List<(string Lane, Card Card)>> CardsAsync(ClaimsPrincipal user, DateTime nowUtc,
        List<Finance.Mismatch> mismatches, List<StaffService.Person> staff)
    {
        var since = Schedule.StartUtc(Schedule.Today(nowUtc));
        var cards = new List<(string Lane, Card Card)>();
        void Add(string lane, string key, string label, string column, string detail, string? page, bool failed = false) =>
            cards.Add((lane, new(key, label, column, failed, detail, LinkFor(user, page))));

        // Support: a new question is To do, unless the support rules say a person must answer it (#98: no draft then)
        foreach (var t in await _db.Tickets.AsNoTracking().Include(t => t.Messages).Where(t => t.Status == TicketStatus.New)
                     .OrderBy(t => t.WaitingSince).ToListAsync())
        {
            var why = CustomerServiceAgent.Assess(t).NeedsPerson;
            Add("support", $"ticket:{t.Id}", t.Reference, why is null ? "todo" : "waiting",
                why is null ? "New question" : $"Needs a person: {why}", $"/Admin/Ticket?id={t.Id}");
        }
        foreach (var t in await _db.Tickets.Where(t => t.Messages.Any(m => m.FromStaff && m.At >= since)).Select(t => new Ticket { Id = t.Id }).ToListAsync())
            Add("support", $"ticket:{t.Id}", t.Reference, "done", "Answered today", $"/Admin/Ticket?id={t.Id}");

        foreach (var c in await CourseCatalogue.WithoutLessons(_db.Courses).Select(c => new { c.Id, c.Title }).ToListAsync())
            Add("content", $"course:{c.Id}", c.Title, "todo", "No lessons yet", $"/Admin/Course?id={c.Id}");

        // Finance: a Stripe payment without invoice is its order (#99); the other mismatches have no order, their text
        // (amounts, invoice numbers) stays on Admin › Finance and only gives the card a stable key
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
            Add("marketing", $"newsletter:{month}", $"Newsletter {month}", "done", "Sent today", "/Admin/Newsletter");
        }

        // Proposals: pending = waiting for a human; decided today = done; a failed approval stays red in Waiting, an
        // approved one whose follow-up failed (the audit log says so, #99) is red in Done
        var fresh = nowUtc.AddDays(-Approvals.DaysValid);
        var proposals = await _db.Proposals.AsNoTracking()
            .Where(p => (p.Status == ProposalStatus.Pending && p.CreatedAt >= fresh) || (p.DecidedAt >= since &&
                (p.Status == ProposalStatus.Approved || p.Status == ProposalStatus.Rejected || p.Status == ProposalStatus.Failed)))
            .OrderBy(p => p.CreatedAt)   // without Payload (draft texts): not needed here
            .Select(p => new Proposal { Id = p.Id, Type = p.Type, Target = p.Target, Department = p.Department, Status = p.Status })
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
            cards.Add((RoomOf(p.Department), new(key, label, column, failed, detail,
                Approvals.MayDecide(user, p) ? LinkFor(user, "/Admin/Approvals") : null)));   // their inbox only lists their own
        }
        return cards;
    }
}
