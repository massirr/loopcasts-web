using System.Security.Claims;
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
    public record View(List<Room> Rooms, List<Person> People, List<Agent> Agents);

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
        var own = new Dictionary<string, (int N, string Text)>
        {
            ["reception"] = (await _db.Orders.CountAsync(o => !o.IsPaid), "order(s) waiting for payment"),
            ["support"] = (await _db.Tickets.CountAsync(t => t.Status == TicketStatus.New), "ticket(s) waiting for us"),
            ["content"] = (await CourseCatalogue.WithoutLessons(_db.Courses).CountAsync(), "course(s) without lessons"),
            ["finance"] = ((await Finance.MismatchesAsync(_db)).Count, "Stripe mismatch(es)"),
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

        var people = (await _staff.ListAsync()).Where(p => !p.AccessOff).Select(p =>
        {
            var department = p.Roles.FirstOrDefault(r => r != StaffService.Admin);
            return new Person(p.Name, RoomOf(department), Waiting(department));
        }).ToList();

        var seeAgents = StaffService.MayOpen(user, "/Admin/Agents");
        var agents = new List<Agent>();
        foreach (var s in await _runner.StatusAsync(_db, nowUtc))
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
        return new(rooms, people, agents);
    }
}
