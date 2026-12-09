using System.Security.Claims;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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

    [Fact]   // #105/#129: the agents for the panel, their lights in their department's row, links by role
    public async Task Load_AgentsAndTheirLightsPerRow()
    {
        var sp = await SeedAsync();
        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Support), Now);

        Assert.Equal(["content", "finance", "security", "coder", "marketing"], view.Agents.Select(a => a.Key));   // #159: no drafting agent
        Assert.Equal(Office.Rows.Select(r => r.Key), view.Lanes.Select(l => l.Key));
        Assert.Equal([("content", "content"), ("marketing", "marketing"), ("finance", "finance"),
                ("it", "security"), ("it", "coder")],   // #106: the coder agent works for IT
            view.Lanes.SelectMany(l => l.Agents.Select(a => (l.Key, a.Key))));
        Assert.Equal(("/Admin/Tickets", (string?)null), (view.Lanes[0].Link, view.Lanes[1].Link));   // Lotte can't open Courses
        var agent = view.Agents[0];
        Assert.Equal(("content", "idle", 1, "/Admin/Agents"), (agent.Key, agent.State, agent.Pending, agent.Link));
        Assert.Equal(ContentAgent.Definition.Instructions, agent.Instructions);
        Assert.DoesNotContain("@", JsonSerializer.Serialize(view));   // no e-mails (staff or customers) on the board
    }

    [Fact]   // criteria 2, 3, 8: failing with its runs, paused wins; someone who may not open Agents gets no details or links
    public async Task Load_ShowsAgentStatesAndHidesDetailsFromOthers()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        db.AgentRuns.Add(new AgentRun { Agent = "content", Trigger = "schedule", StartedAt = Now.AddHours(-1), EndedAt = Now.AddHours(-1),
            Status = AgentRunStatus.Failed, Log = "Looked at 3 courses\n\nFailed (IOException)." });
        await db.SaveChangesAsync();
        var office = sp.GetRequiredService<Office>();

        var agent = (await office.LoadAsync(As(StaffService.Content), Now)).Agents.Single(a => a.Key == "content");
        Assert.Equal("failing", agent.State);
        Assert.Equal(Now.AddHours(-1), Assert.Single(agent.Runs).At);
        Assert.Equal(["Looked at 3 courses", "Failed (IOException)."], agent.LastLog);   // #134: what its last run did

        db.AgentSettings.Add(new AgentSetting { Agent = "content", Paused = true });
        await db.SaveChangesAsync();
        Assert.Equal("paused", (await office.LoadAsync(As(StaffService.Content), Now)).Agents.Single(a => a.Key == "content").State);

        var outsider = await office.LoadAsync(As("Member"), Now);   // the page is staff-only; the JSON holds back anyway
        Assert.Equal(((string?)null, 0, (string?)null), (outsider.Agents[0].Instructions, outsider.Agents[0].Runs.Count, outsider.Agents[0].Link));
        Assert.Equal(((string?)null, (List<string>?)null), (outsider.Agents[0].Now, outsider.Agents[0].LastLog));
        Assert.All(outsider.Lanes, l => Assert.Null(l.Link));
        Assert.Equal([StaffService.Admin, StaffService.Finance, StaffService.Support, StaffService.Content, StaffService.Marketing, StaffService.IT],
            StaffService.RolesFor("/Admin/Office"));   // criterion 1: every staff role opens the office
    }

    private static string Web(params string[] path) => Path.Combine([PublicApiTests.RepoRoot(), "wwwroot", .. path]);

    [Fact]   // #129 criterion 5: every row has its colour in office.js; the office model, its loader, decoder, import map
             // and credit are gone (three.js itself stays vendored, one exact version)
    public void EveryRow_HasAColour_NoModelLeft()
    {
        var js = File.ReadAllText(Web("js", "office.js"));
        var start = js.IndexOf("const COLOR = {", StringComparison.Ordinal);
        var colors = js[start..js.IndexOf("};", start, StringComparison.Ordinal)];
        Assert.All(Office.Rows, r => Assert.Contains($"{r.Key}: '#", colors));

        Assert.Empty(Directory.GetFiles(Web("models"), "*.glb"));
        Assert.False(Directory.Exists(Web("lib", "three", "addons")));
        Assert.Equal(["three.core.js", "three.module.js"], Directory.GetFiles(Web("lib", "three"), "*.js").Select(Path.GetFileName).Order());
        var page = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", "Office.cshtml"));
        Assert.All(new[] { "importmap", "Companion_Cube", "sketchfab", "isometric-office" }, gone => Assert.DoesNotContain(gone, page));
        Assert.DoesNotContain("GLTFLoader", js);
        Assert.Contains("import('/lib/three/three.module.js')", js);   // lazy: only when the stage shows
    }

    [Fact]   // #129 criterion 6: the arm (2-bone IK) carries a card only when its column really changed; idle = look only
    public void Arm_CarriesOnlyARealChange()
    {
        var js = File.ReadAllText(Web("js", "office.js"));
        Assert.Contains("if (prev && e?.data && e.data.column !== c.column", js);   // not on the first draw, not on a reflow
        Assert.Contains("Math.acos(clamp((L1 * L1 + L2 * L2 - d * d) / (2 * L1 * L2)", js);   // law of cosines: the elbow
        var carry = Body(js, "function carry(e)");
        Assert.True(carry.IndexOf("tip.attach(e.group)", StringComparison.Ordinal)                // grab
                    < carry.IndexOf("scene.attach(e.group)", StringComparison.Ordinal));          // then drop
        Assert.Contains("check(e.target)", carry);
        Assert.DoesNotContain("attach", Body(js, "function review(e)"));                          // idle never moves a card

    }

    private static string Body(string js, string start)
    {
        var i = js.IndexOf(start, StringComparison.Ordinal);
        Assert.True(i >= 0, $"{start} not found");
        return js[i..js.IndexOf("\n    }", i, StringComparison.Ordinal)];
    }

    [Fact]   // #134 criteria 4, 6: the idle arm reviews what waits longest (no random looks) and only points; real depth
    public void Arm_ReviewsTheOldest_BoardHasDepth()
    {
        var js = File.ReadAllText(Web("js", "office.js"));
        Assert.DoesNotContain("Math.random", js);
        Assert.Contains("Date.parse(a.data.since) - Date.parse(b.data.since)", Body(js, "const oldest = ()"));   // oldest first
        Assert.Contains("e.data.column === 'waiting'", Body(js, "const oldest = ()"));   // only what waits for a person
        Assert.Contains("const forWhom = people => people.length ? ", js);             // nobody in charge: no "for ." 
        Assert.Contains("${forWhom(lane?.people.map(firstName)", Body(js, "function review(e)"));             // and for whom
        Assert.Contains("new THREE.PerspectiveCamera(", js);
        Assert.DoesNotContain("OrthographicCamera", js);
        Assert.Contains("c.setAttribute('aria-hidden', 'true')", js);   // the chip; the name is written next to it
    }

    [Fact]   // #136 criterion 5: an agent that ran between two polls flashes "just ran"; its new cards come out of its light
    public void Board_ShowsAnAgentThatJustRan()
    {
        var update = Body(File.ReadAllText(Web("js", "office.js")), "function update(prev, next)");
        Assert.Contains("const ran = new Set(!prev ? [] : next.agents.filter(a => a.state === 'idle'", update);   // not on the first draw
        Assert.Contains("a.lastRunAt !== before.get(a.key)?.lastRunAt", update);   // a run started since the last poll
        Assert.Contains("'just ran'", update);
        Assert.Contains("makeCard(lane.key, id, origin(lane) ?? at)", update);    // a new card starts at the light, then slides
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
        Assert.Empty(Lane("support").Agents);   // #159: tickets are cases; the Support agent works from the board
        var json = JsonSerializer.Serialize(view.Lanes.SelectMany(l => l.Cards));   // the cards; staff in charge are named (#134)
        Assert.All(new[] { "@", "Bo Peeters", "Ann", "unacceptable", "149", "some-login-id", "Pieter", pieter.Id }, s => Assert.DoesNotContain(s, json));
        Assert.DoesNotContain("@", JsonSerializer.Serialize(view));
    }

    [Fact]   // #134 criteria 1, 2, 3: who is in charge of each row; since when a card waits, late after a day, oldest first
    public async Task Load_PeopleInCharge_WaitingSinceAndLate()
    {
        var sp = await SeedAsync();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        await sp.GetRequiredService<StaffService>().InviteAsync("Yasmine El Amrani", "yasmine@loopcasts.example", [StaffService.Marketing], "seed");
        await users.SetLockoutEndDateAsync((await users.FindByEmailAsync("yasmine@loopcasts.example"))!, DateTimeOffset.MaxValue);   // access off
        var db = sp.GetRequiredService<AppDbContext>();
        db.Tickets.Add(new Ticket { Email = "c@example.com", Name = "C", Subject = "This is unacceptable", Status = TicketStatus.New,
            CreatedAt = Now.AddDays(-2), WaitingSince = Now.AddHours(-30) });
        await db.SaveChangesAsync();

        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Support), Now);
        Office.Lane Lane(string key) => view.Lanes.Single(l => l.Key == key);
        Assert.Equal(["Lotte Janssens"], Lane("support").People);
        Assert.Equal(["Pieter Claes"], Lane("content").People);
        Assert.Equal(["Marieke De Smet"], Lane("finance").People);     // no Finance login of its own: the Admin
        Assert.Equal(["Marieke De Smet"], Lane("marketing").People);   // Yasmine's access is off
        Assert.Equal(["Marieke De Smet"], Lane("approvals").People);

        var waiting = Lane("support").Cards.Where(c => c.Column == "waiting").ToList();
        Assert.Equal(("ticket:2", Now.AddHours(-30), DateTimeKind.Utc, true), (waiting[0].Key, waiting[0].Since, waiting[0].Since!.Value.Kind, waiting[0].Late));
        Assert.Equal((Now.AddDays(-1), false), (waiting[1].Since, waiting[1].Late));   // the support proposal: exactly a day, not late yet
        Assert.Equal((Now, false), (Lane("support").Cards.Single(c => c.Key == "ticket:1").Since, Lane("support").Cards.Single(c => c.Key == "ticket:1").Late));
        Assert.Null(Lane("content").Cards.Single(c => c.Key == "course:2").Since);   // nobody waits for a person here
    }

    [Fact]   // #134 criterion 5: who may open Agents sees what a running agent does now, and the end of its last run
    public async Task Load_RunningAgent_TellsWhatItDoesNow()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        db.AgentRuns.Add(new AgentRun { Agent = "content", Trigger = "schedule", StartedAt = Now.AddHours(-2), EndedAt = Now.AddHours(-2),
            Status = AgentRunStatus.Ok, Log = string.Join("\n", Enumerable.Range(1, 8).Select(i => $"Step {i}")) });
        await db.SaveChangesAsync();
        var runner = sp.GetRequiredService<AgentRunner>();
        TaskCompletionSource logged = new(), gate = new();
        var stand = ContentAgent.Definition with { Run = async ctx => { ctx.Log("Reading course 5"); logged.SetResult(); await gate.Task; } };
        var run = runner.RunOnceAsync(stand, "test");   // the content agent's key, a test body that waits
        await logged.Task;

        var agent = (await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Admin), Now)).Agents.Single(a => a.Key == "content");
        Assert.Equal(("running", "Reading course 5"), (agent.State, agent.Now));
        Assert.Equal(["Step 3", "Step 4", "Step 5", "Step 6", "Step 7", "Step 8"], agent.LastLog);   // the finished run's last lines
        Assert.Null((await sp.GetRequiredService<Office>().LoadAsync(As("Member"), Now)).Agents.Single(a => a.Key == "content").Now);
        gate.SetResult();
        await run;
        Assert.Null((await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Admin), Now)).Agents.Single(a => a.Key == "content").Now);
    }

    [Fact]   // #134 criterion 2: an item waits since its earliest part; in a cell red first, then the oldest
    public void Board_OldestFirst_SinceOfTheEarliestPart()
    {
        Office.Card W(string key, int hoursAgo, bool late = false) => C(key, "waiting") with { Since = Now.AddHours(-hoursAgo), Late = late };
        List<(string, Office.Card)> cards = [("support", W("ticket:1", 2)), ("support", W("ticket:2", 30, true)),
            ("support", C("ticket:1", "todo") with { Since = Now.AddHours(-5) }), ("support", C("ticket:3", "waiting", true))];
        var lane = Office.Board(cards, [], _ => null, d => d == StaffService.Support ? ["Lotte Janssens"] : ["Marieke De Smet"])[0];
        Assert.Equal(["ticket:3", "ticket:2", "ticket:1"], lane.Cards.Select(c => c.Key));   // red, then 30 h, then 5 h
        Assert.Equal((Now.AddHours(-5), false), (lane.Cards[2].Since, lane.Cards[2].Late));     // the customer waits since the todo part
        Assert.Equal(["Lotte Janssens"], lane.People);
    }

    [Fact]   // #145 criterion 1: Done shows the newest first (an item: its latest part), so the cap keeps what was just
             // approved on the board for the arm to carry; red still first
    public void Board_Done_NewestFirst_CapKeepsTheLatest()
    {
        List<(string, Office.Card)> cards = [.. Enumerable.Range(1, 10).Select(i => ("support", C($"ticket:{i}", "done") with { DoneAt = Now.AddMinutes(i) })),
            ("support", C("ticket:2", "done") with { DoneAt = Now.AddHours(1) }), ("support", C("ticket:0", "done", failed: true) with { DoneAt = Now.AddHours(-5) })];
        var lane = Office.Board(cards, [], _ => null)[0];
        Assert.Equal(["ticket:0", "ticket:2", "ticket:10", "ticket:9", "ticket:8", "ticket:7", "ticket:6", "ticket:5"], lane.Cards.Select(c => c.Key));
        Assert.Equal(3, lane.More["done"]);
    }

    [Fact]   // #145 criteria 1-3: approving keeps the card's key (the board sees it change column), and on a busy day it is
             // first in Done instead of hidden in "N more"
    public async Task Load_ApprovedCard_SameKey_FirstInDone()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        for (var i = 0; i < Office.Cap; i++)   // a full Done cell: questions answered earlier today
            db.Tickets.Add(new Ticket { Email = "c@example.com", Name = "C", Subject = "s", Status = TicketStatus.Waiting, CreatedAt = Now.AddDays(-1),
                WaitingSince = Now.AddDays(-1), Messages = [new TicketMessage { FromStaff = true, Author = "Lotte", Body = "b", At = Now.AddHours(-2).AddMinutes(i) }] });
        var ann = db.Tickets.Single(t => t.Subject == "Invoice?");
        var reply = new Proposal { Type = "ticket.reply", Target = ann.Id.ToString(), Payload = "", Reason = "r", Department = StaffService.Support,
            ProposedBy = "agent: Customer service agent", CreatedAt = Now.AddMinutes(-30), Status = ProposalStatus.Pending };
        db.Proposals.Add(reply);
        await db.SaveChangesAsync();
        var office = sp.GetRequiredService<Office>();
        Office.Lane Support(Office.View v) => v.Lanes.Single(l => l.Key == "support");
        Assert.Equal("waiting", Support(await office.LoadAsync(As(StaffService.Support), Now)).Cards.Single(c => c.Key == $"ticket:{ann.Id}").Column);

        (reply.Status, reply.DecidedAt, ann.Status) = (ProposalStatus.Approved, Now, TicketStatus.Waiting);   // what the approval does
        ann.Messages.Add(new TicketMessage { FromStaff = true, Author = "Lotte", Body = "reply", At = Now });
        await db.SaveChangesAsync();

        var lane = Support(await office.LoadAsync(As(StaffService.Support), Now));
        var done = lane.Cards.Where(c => c.Column == "done").ToList();
        Assert.Equal(($"ticket:{ann.Id}", Office.Cap, 1), (done[0].Key, done.Count, lane.More["done"]));
        Assert.Equal(DateTimeKind.Utc, done[0].DoneAt!.Value.Kind);   // the browser reads it as UTC
    }

    [Fact]   // #145 criteria 1, 2: approving on Admin › Approvals in the same tab reloads the board: the tab draws the board it
             // left first, so the arm carries what changed meanwhile; per login (someone else in that tab starts fresh)
    public void Arm_TabComesBack_CarriesWhatChangedMeanwhile()
    {
        var js = File.ReadAllText(Web("js", "office.js"));
        Assert.Contains("try { s?.update(null, from ?? state); if (from) s?.update(from, state); } catch { s?.update(null, state); }", js);
        Assert.Contains("sameKeys(saved.lanes, state.lanes) && sameKeys(saved.columns, state.columns)", js);   // saved before a deploy
        Assert.Contains("loopcasts-office-board:${root.dataset.viewer}", js);
        Assert.Contains("Date.now() - s.at < IDLE_MS", js);   // an old board: start from today's as it is
        Assert.Contains("if (starting3d && !stage.hidden) save(state);", js);   // phones / reduced motion keep nothing
        Assert.Contains("agents: s.agents.map(({ key, state, lastRunAt }) => ({ key, state, lastRunAt }))", js);   // no instructions or logs
        Assert.Contains("data-viewer=", File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", "Office.cshtml")));
    }

    [Fact]   // #146 criterion 3: "last seen" is written at most once a minute per person, one row each
    public async Task Seen_WrittenAtMostOnceAMinute()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        var lotte = (await sp.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync("lotte@loopcasts.example"))!;
        string? Stored() => db.UserClaims.AsNoTracking().SingleOrDefault(c => c.UserId == lotte.Id && c.ClaimType == StaffService.LastSeenClaim)?.ClaimValue;

        await StaffService.SeenAsync(db, lotte.Id, Now);
        await StaffService.SeenAsync(db, lotte.Id, Now.AddSeconds(59));   // every poll of an open Office tab: no write
        Assert.Equal(Now.ToString("O"), Stored());
        await StaffService.SeenAsync(db, lotte.Id, Now.AddMinutes(1));
        Assert.Equal(Now.AddMinutes(1).ToString("O"), Stored());
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => StaffService.SeenAsync(db, lotte.Id, Now.AddMinutes(2.5))));   // at once: one write
        Assert.Equal(Now.AddMinutes(2.5).ToString("O"), Stored());
    }

    [Fact]   // #146 criteria 1, 2, 5: online = seen in the last 5 minutes, else the time; access off isn't shown; no e-mails;
             // only an Admin sees it (working-time data)
    public async Task Load_People_OnlineOrLastSeen()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        async Task<string> Id(string mail) => (await users.FindByEmailAsync(mail))!.Id;
        await StaffService.SeenAsync(db, await Id("lotte@loopcasts.example"), Now.AddMinutes(-4));
        await StaffService.SeenAsync(db, await Id("pieter@loopcasts.example"), Now.AddHours(-3));
        await sp.GetRequiredService<StaffService>().InviteAsync("Tom Verhaeghe", "tom@loopcasts.example", [StaffService.IT], "seed");
        var tom = (await users.FindByEmailAsync("tom@loopcasts.example"))!;
        await StaffService.SeenAsync(db, tom.Id, Now);
        await sp.GetRequiredService<StaffService>().SetAccessAsync(tom.Id, false, As(StaffService.Admin));

        Assert.Empty((await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Support), Now)).People);
        var view = await sp.GetRequiredService<Office>().LoadAsync(As(StaffService.Admin), Now);
        Office.Presence P(string name) => view.People.Single(p => p.Name == name);
        Assert.Equal((true, DateTimeKind.Utc), (P("Lotte Janssens").Online, P("Lotte Janssens").LastSeen!.Value.Kind));
        Assert.Equal((false, Now.AddHours(-3)), (P("Pieter Claes").Online, P("Pieter Claes").LastSeen));
        Assert.Equal((false, (DateTime?)null), (P("Marieke De Smet").Online, P("Marieke De Smet").LastSeen));   // never: nothing
        Assert.DoesNotContain(view.People, p => p.Name == "Tom Verhaeghe");   // access off: not in charge, not shown
        Assert.False(StaffService.IsOnline(Now.AddMinutes(-5), Now));
        Assert.DoesNotContain("@", JsonSerializer.Serialize(view.People));
    }

    [Fact]   // #146 review: a failed write (here: no such login) never stays tracked in the request's own context
    public async Task Seen_FailedWrite_LeavesNothingTracked()
    {
        var sp = await SeedAsync();
        var db = sp.GetRequiredService<AppDbContext>();
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => StaffService.SeenAsync(db, $"gone-{Guid.NewGuid()}", Now));
        Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State == EntityState.Added);
    }

    [Fact]   // #146 criteria 3, 4: every staff request marks them seen (after authorization, never failing it); the table,
             // the row panel and the 3D row labels show the same words
    public void Seen_OnEveryStaffRequest_ShownInListAnd3D()
    {
        var program = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Program.cs"));
        Assert.True(program.IndexOf("app.UseAuthorization();", StringComparison.Ordinal) < program.IndexOf("StaffService.SeenAsync(", StringComparison.Ordinal));
        Assert.Contains("StaffService.IsStaff(context.User)", program);   // customers aren't tracked
        var js = File.ReadAllText(Web("js", "office.js"));
        Assert.Contains("...lane.people.flatMap((n, i) => [i ? ', ' : '', ...person(n)])),", js);         // the table
        Assert.Contains("'In charge: ', ...lane.people.flatMap((n, i) => [i ? ', ' : '', ...person(n)])", js);   // the row panel
        Assert.Contains("...person(n, firstName(n), true)", js);   // the 3D row label (short words: it is narrow)
        Assert.Contains("(presence(b)?.online ? 1 : 0) - (presence(a)?.online ? 1 : 0)).slice(0, 1)", js);   // room for one: online first
        Assert.Contains("seenSig(state.lanes.flatMap(l => l.people))", js);   // the table redraws when someone comes or goes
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
