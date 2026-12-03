using System.Security.Claims;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #105: the live office's JSON. Everyone sees every room's counts, the people and the agents; links and
/// instructions follow the viewer's pages; no e-mails or customer data in it.
public class OfficeTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private static ClaimsPrincipal As(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x@loopcasts.example"), new Claim(ClaimTypes.Role, role)], "test"));

    private static async Task<IServiceProvider> SeedAsync()
    {
        var sp = TestDb.Services();
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        var staff = sp.GetRequiredService<StaffService>();
        await staff.InviteAsync("Marieke De Smet", "marieke@loopcasts.example", [StaffService.Admin], "seed");
        await staff.InviteAsync("Pieter Claes", "pieter@loopcasts.example", [StaffService.Content], "seed");
        await staff.InviteAsync("Lotte Janssens", "lotte@loopcasts.example", [StaffService.Support], "seed");

        var db = sp.GetRequiredService<AppDbContext>();
        db.Courses.AddRange(new Course { Title = "Empty one", Status = "live" }, new Course { Title = "Empty two", Status = "draft" },
            new Course { Title = "Full", Status = "live", Videos = [new Video { Title = "One", Position = 1, DurationSeconds = 60 }] });
        db.Tickets.Add(new Ticket { Email = "ann@example.com", Name = "Ann", Subject = "Invoice?", Source = "form", Status = TicketStatus.New, CreatedAt = Now, WaitingSince = Now });
        db.Orders.Add(new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "k" });
        Proposal P(string department, string by, int daysAgo) => new()
        {
            Type = "course.publish", Target = "1", Payload = "", Reason = "r", Department = department, ProposedBy = by,
            CreatedAt = Now.AddDays(-daysAgo), Status = ProposalStatus.Pending,
        };
        db.Proposals.AddRange(P(StaffService.Content, "agent: Content agent", 0), P(StaffService.Support, "mcp: customer_service", 1),
            P(StaffService.Content, "agent: Content agent", 8));   // older than 7 days: expired, not counted
        await db.SaveChangesAsync();
        return sp;
    }

    [Fact]   // criteria 1, 2, 3, 8: counts per room, people at their desks, the agent, links by role
    public async Task Load_CountsPeopleAgentsAndLinksByRole()
    {
        var sp = await SeedAsync();
        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Support), Now);
        Office.Room Room(string key) => view.Rooms.Single(r => r.Key == key);

        Assert.Equal(Office.Rooms.Select(r => r.Key), view.Rooms.Select(r => r.Key));
        Assert.Equal((3, "2 course(s) without lessons, 1 approval(s) waiting", (string?)null),
            (Room("content").Open, Room("content").Work, Room("content").Link));                 // Lotte can't open Courses
        Assert.Equal((2, "/Admin/Tickets"), (Room("support").Open, Room("support").Link));
        Assert.Equal(("1 order(s) waiting for payment", "/Admin/Orders"), (Room("reception").Work, Room("reception").Link));
        Assert.Equal((0, "Nothing open", (string?)null), (Room("marketing").Open, Room("marketing").Work, Room("finance").Link));
        Assert.Equal(2, Room("approvals").Open);

        Assert.Equal([("Lotte Janssens", "support", 1), ("Marieke De Smet", "approvals", 2), ("Pieter Claes", "content", 1)],
            view.People.OrderBy(p => p.Name).Select(p => (p.Name, p.Room, p.Waiting)));

        Assert.Equal(["content", "customer-service", "finance", "security", "coder", "marketing"], view.Agents.Select(a => a.Key));
        Assert.Equal("it", view.Agents[3].Room);                                                   // #101: Tom's agent
        Assert.Equal("coder", view.Agents[4].Room);                                                // #106: the Coder room
        Assert.Equal("marketing", view.Agents[5].Room);                                            // #102: Yasmine's agent
        Assert.Equal(("support", "reception"), (view.Agents[1].Room, view.Agents[1].DataRoom));   // #98: Lotte's agent
        Assert.Equal(("finance", "finance"), (view.Agents[2].Room, view.Agents[2].DataRoom));     // #99: Stripe and invoices
        var agent = view.Agents[0];
        Assert.Equal(("content", "content", "reception", "idle", 1, "/Admin/Agents"),
            (agent.Key, agent.Room, agent.DataRoom, agent.State, agent.Pending, agent.Link));
        Assert.Equal(ContentAgent.Definition.Instructions, agent.Instructions);

        Assert.DoesNotContain("@", JsonSerializer.Serialize(view));   // no e-mails (staff or customers) in the office
    }

    [Fact]   // criteria 2, 3, 8: failing with its runs, paused wins; someone who may not open Agents gets no details or links
    public async Task Load_ShowsAgentStatesAndHidesDetailsFromOthers()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        db.AgentRuns.Add(new AgentRun { Agent = "content", Trigger = "schedule", StartedAt = Now.AddHours(-1), EndedAt = Now.AddHours(-1), Status = AgentRunStatus.Failed });
        await db.SaveChangesAsync();
        var office = sp.GetRequiredService<Office>();

        var agent = (await office.LoadAsync(As(StaffService.Content), Now)).Agents.Single(a => a.Key == "content");
        Assert.Equal("failing", agent.State);
        Assert.Equal(Now.AddHours(-1), Assert.Single(agent.Runs).At);

        db.AgentSettings.Add(new AgentSetting { Agent = "content", Paused = true });
        await db.SaveChangesAsync();
        Assert.Equal("paused", (await office.LoadAsync(As(StaffService.Content), Now)).Agents.Single(a => a.Key == "content").State);

        var outsider = await office.LoadAsync(As("Member"), Now);   // the page is staff-only; the JSON holds back anyway
        Assert.Equal(((string?)null, 0, (string?)null), (outsider.Agents[0].Instructions, outsider.Agents[0].Runs.Count, outsider.Agents[0].Link));
        Assert.All(outsider.Rooms, r => Assert.Null(r.Link));
        Assert.Equal([StaffService.Admin, StaffService.Finance, StaffService.Support, StaffService.Content, StaffService.Marketing, StaffService.IT],
            StaffService.RolesFor("/Admin/Office"));   // criterion 1: every staff role opens the office
    }

    [Fact]   // criterion 2: someone whose access is off (#90/#95) isn't at a desk any more
    public async Task Load_LeavesOutPeopleWithoutAccess()
    {
        var sp = await SeedAsync();
        var pieter = (await sp.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync("pieter@loopcasts.example"))!;
        await sp.GetRequiredService<StaffService>().SetAccessAsync(pieter.Id, false, As(StaffService.Admin));

        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Content), Now);

        Assert.DoesNotContain(view.People, p => p.Name == "Pieter Claes");
        Assert.Equal("/Admin/Courses", view.Rooms.Single(r => r.Key == "content").Link);   // Content opens Courses
    }

    private static string Web(params string[] path) => Path.Combine([PublicApiTests.RepoRoot(), "wwwroot", .. path]);

    [Fact]   // #123 criterion 2: every room the server sends has a place in the office model (office.js AREA)
    public void EveryRoom_HasAPlaceInTheModel()
    {
        var js = File.ReadAllText(Web("js", "office.js"));
        var start = js.IndexOf("const AREA = {", StringComparison.Ordinal);
        var area = js[start..js.IndexOf("\n};", start, StringComparison.Ordinal)];
        Assert.All(Office.Rooms, r =>
        {
            var line = area.Split('\n').SingleOrDefault(l => l.StartsWith($"    {r.Key}: {{ sign:", StringComparison.Ordinal));
            Assert.NotNull(line);
            Assert.All(new[] { "people: [[", "bot: [", "door: [[" }, part => Assert.Contains(part, line));   // what figures and walks use
        });
    }

    [Fact]   // #123 criteria 1, 5, 7: the model is credited (page + repo), small enough for F1; three.js add-ons vendored and mapped
    public void Model_CreditedAndSmall_AddOnsVendored()
    {
        Assert.InRange(new FileInfo(Web("models", "isometric-office.glb")).Length, 1, 3_500_000);   // 165 MB a day: ~50 first visits
        var page = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", "Office.cshtml"));
        var readme = File.ReadAllText(Web("models", "README.md"));
        foreach (var credit in new[] { "Companion_Cube", "CC BY 4.0", "sketchfab.com/3d-models/isometric-office-d31464eed8044190911b221648aca432" })
        {
            Assert.Contains(credit, page);
            Assert.Contains(credit, readme);
        }

        var addons = Web("lib", "three", "addons");
        var threeReadme = File.ReadAllText(Web("lib", "three", "README.md"));
        var files = Directory.GetFiles(addons, "*.js", SearchOption.AllDirectories);
        Assert.Equal(4, files.Length);   // GLTFLoader + what it imports + the meshopt decoder
        Assert.All(files, f => Assert.Contains(Path.GetRelativePath(addons, f).Replace('\\', '/'), threeReadme));
        // <!script>: a plain <script type="importmap"> is .NET's import-map tag helper, which drops the type (the add-ons then fail)
        Assert.Contains("""<!script type="importmap">{ "imports": { "three": "/lib/three/three.module.js" } }</!script>""", page);
    }
}
