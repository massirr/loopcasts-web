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

    // ---- #129: the swimlane board ---------------------------------------------------------------------------------

    private static Office.Card C(string key, string column, bool failed = false, string detail = "") => new(key, key, column, failed, detail, null);

    [Fact]   // #129 criteria 1, 2, 3, 8: one card per item, open work wins, red stays, running agent, at most 8 a cell
    public void Board_MergesCardsPerItem()
    {
        List<(string, Office.Card)> cards =
        [
            ("support", C("ticket:1", "done")), ("support", C("ticket:1", "todo")),                  // answered, but asked again
            ("support", C("ticket:2", "done")), ("support", C("ticket:2", "waiting")),
            ("finance", C("order:5", "todo")), ("finance", C("order:5", "done", true, "follow-up failed")),
            .. Enumerable.Range(1, 10).Select(i => ("content", C($"course:{i}", "todo", i == 10))),
        ];
        List<(string, Office.Light)> lights = [("support", new("customer-service", "Customer service agent", "running")),
            ("content", new("content", "Content agent", "idle")), ("finance", new("finance", "Finance agent", "failing"))];

        var lanes = Office.Board(cards, lights, page => page == "/Admin/Tickets" ? page : null);
        Office.Lane Lane(string key) => lanes.Single(l => l.Key == key);

        Assert.Equal(["support", "content", "marketing", "finance", "approvals", "it"], lanes.Select(l => l.Key));
        Assert.Equal([("ticket:1", "working"), ("ticket:2", "waiting")],   // the lane's agent runs: its To do is being worked on
            Lane("support").Cards.Select(c => (c.Key, c.Column)).OrderBy(c => c.Key));
        Assert.Equal(("todo", true, "follow-up failed"), (Lane("finance").Cards[0].Column, Lane("finance").Cards[0].Failed, Lane("finance").Cards[0].Detail));
        Assert.Equal((8, 2), (Lane("content").Cards.Count, Lane("content").More["todo"]));
        Assert.Equal("course:10", Lane("content").Cards[0].Key);   // a red card is never behind "2 more"
        Assert.Equal(["failing"], Lane("finance").Agents.Select(a => a.State));   // only "running" makes To do "Agent working"
        Assert.Equal(["idle"], Lane("content").Agents.Select(a => a.State));
        Assert.Equal(("/Admin/Tickets", (string?)null), (Lane("support").Link, Lane("content").Link));
        Assert.Empty(Lane("marketing").Cards);
    }

    [Fact]   // #129 criteria 1, 2, 3, 8: real data in rows and columns, references only, links by role
    public async Task Load_BuildsTheBoardFromRealData()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        var pieter = (await sp.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync("pieter@loopcasts.example"))!;
        db.Tickets.AddRange(
            new Ticket { Email = "bo@example.com", Name = "Bo Peeters", Subject = "This is unacceptable", Status = TicketStatus.New, CreatedAt = Now, WaitingSince = Now },
            new Ticket { Email = "cas@example.com", Name = "Cas", Subject = "Login", Status = TicketStatus.Answered, CreatedAt = Now.AddDays(-1),
                WaitingSince = Now.AddDays(-1), Messages = [new TicketMessage { FromStaff = true, Author = "Lotte", Body = "Fixed", At = Now.AddHours(-1) }] });
        Proposal P(string type, string target, string department, ProposalStatus status) => new()
        {
            Type = type, Target = target, Payload = "", Reason = "r", Department = department, ProposedBy = "agent: x", CreatedAt = Now.AddHours(-2),
            Status = status, DecidedAt = status == ProposalStatus.Pending ? null : Now.AddHours(-1),
        };
        var markPaid = P("order.markpaid", "1", StaffService.Finance, ProposalStatus.Approved);
        var moved = P(CoderAgent.DoneAction, "42", StaffService.IT, ProposalStatus.Approved);
        var offboard = P("staff.offboard", pieter.Id, StaffService.Admin, ProposalStatus.Pending);
        var yesterday = P("course.publish", "3", StaffService.Content, ProposalStatus.Approved);
        yesterday.DecidedAt = Now.AddDays(-1);   // not today
        db.Proposals.AddRange(markPaid, moved, offboard,
            P("customer.disable", "some-login-id", StaffService.Support, ProposalStatus.Failed),
            P(MarketingAgent.SendAction, "2026-12", StaffService.Marketing, ProposalStatus.Approved),
            P("ticket.reply", "1", StaffService.Support, ProposalStatus.Rejected), yesterday);
        db.SentNewsletters.Add(new SentNewsletter { Subject = "s", Text = "t", SentAt = Now.AddMinutes(-30), SentBy = "x", Recipients = 2 });
        db.StripeTransactions.AddRange(new StripeTransaction { StripeId = "cs_1", AmountCents = 14900, CreatedAt = Now.AddDays(-1) },
            new StripeTransaction { StripeId = "re_1", Kind = StripeTransaction.Refund, AmountCents = 1000, CreatedAt = Now.AddDays(-1) });
        db.Orders.Single().PaymentId = "cs_1";   // Stripe has the payment, the order is still unpaid
        db.AuditEntries.Add(new AuditEntry { At = Now.AddHours(-3), Actor = "system", Action = Finance.SyncAction, Target = "stripe", Result = "ok" });
        await db.SaveChangesAsync();
        db.AuditEntries.AddRange(new AuditEntry { At = Now.AddMinutes(-50), Actor = "system", Action = "proposal.failed", Target = $"proposal {markPaid.Id}", Result = "x" },
            new AuditEntry { At = Now.AddMinutes(-40), Actor = "system", Action = "proposal.failed", Target = $"proposal {moved.Id}", Result = "x" });
        await db.SaveChangesAsync();

        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Support), Now);
        Office.Lane Lane(string key) => view.Lanes.Single(l => l.Key == key);
        Office.Card Card(string lane, string key) => Lane(lane).Cards.Single(c => c.Key == key);

        Assert.Equal(["todo", "working", "waiting", "done"], view.Columns.Select(c => c.Key));
        Assert.Equal(("T-2", "waiting", "Needs a person: the tone is angry", "/Admin/Ticket?id=2"),
            (Card("support", "ticket:2").Label, Card("support", "ticket:2").Column, Card("support", "ticket:2").Detail, Card("support", "ticket:2").Link));
        Assert.Equal(("done", "Answered today"), (Card("support", "ticket:3").Column, Card("support", "ticket:3").Detail));
        Assert.NotEqual("done", Card("support", "ticket:1").Column);   // a rejected reply: the question is still open
        Assert.Equal(("Disable a customer", "waiting", true, "/Admin/Approvals"),
            (Lane("support").Cards.Single(c => c.Key.StartsWith("proposal:")).Label, Lane("support").Cards.Single(c => c.Key.StartsWith("proposal:")).Column,
             Lane("support").Cards.Single(c => c.Key.StartsWith("proposal:")).Failed, Lane("support").Cards.Single(c => c.Key.StartsWith("proposal:")).Link));

        Assert.Equal(("Empty one", "waiting", (string?)null), (Card("content", "course:1").Label, Card("content", "course:1").Column, Card("content", "course:1").Link));
        Assert.Equal("todo", Card("content", "course:2").Column);
        Assert.DoesNotContain(Lane("content").Cards, c => c.Key == "course:3");   // decided yesterday, has lessons

        Assert.Equal(("Order 1", "todo", true), (Card("finance", "order:1").Label, Card("finance", "order:1").Column, Card("finance", "order:1").Failed));
        Assert.Equal("Refund without credit note", Assert.Single(Lane("finance").Cards, c => c.Key.StartsWith("mismatch:")).Label);
        Assert.Equal("done", Assert.Single(Lane("marketing").Cards).Column);   // the approved draft and the sent mail: one card
        Assert.Equal(("An employee", "waiting", (string?)null), (Card("approvals", $"proposal:{offboard.Id}").Label,
            Card("approvals", $"proposal:{offboard.Id}").Column, Card("approvals", $"proposal:{offboard.Id}").Link));   // only an Admin decides
        Assert.Equal(("done", true), (Card("it", "issue:42").Column, Card("it", "issue:42").Failed));   // approved, the follow-up failed
        var admin = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Admin), Now);
        Assert.Equal(("Pieter Claes", "/Admin/Approvals"), (admin.Lanes.Single(l => l.Key == "approvals").Cards[0].Label,
            admin.Lanes.Single(l => l.Key == "approvals").Cards[0].Link));   // the one who decides sees the name

        Assert.Equal(["security", "coder"], Lane("it").Agents.Select(a => a.Key));   // the coder's light sits in IT
        Assert.Equal(["customer-service"], Lane("support").Agents.Select(a => a.Key));
        var json = JsonSerializer.Serialize(view.Lanes);
        Assert.All(new[] { "@", "Bo Peeters", "Ann", "unacceptable", "149", "some-login-id", "Pieter", pieter.Id }, s => Assert.DoesNotContain(s, json));
    }

    [Fact]   // #129 criterion 4: the board is a table of the same rows and columns, filled from the JSON as text; phones and
             // reduced motion get only that table (no 3D stage)
    public void Page_ListIsTheBoard_StageHiddenOnPhones()
    {
        var page = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", "Office.cshtml"));
        var css = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", "Office.cshtml.css"));
        var js = File.ReadAllText(Web("js", "office.js"));
        Assert.Contains("<section class=\"office-board\" aria-labelledby=\"list-title\">", page);
        Assert.Contains("<div id=\"office-list\">", page);
        Assert.Contains("@media (max-width: 720px), (prefers-reduced-motion: reduce) { .office-stage", css);
        Assert.Contains("state.lanes.map(lane =>", js);
        Assert.Contains("...state.columns.map(col =>", js);
        Assert.DoesNotContain("innerHTML", js);   // data only as text
    }
}
