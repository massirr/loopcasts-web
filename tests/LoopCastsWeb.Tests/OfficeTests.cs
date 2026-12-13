using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #162: the Office is Marieke's home: one card per case (a column per stage, a row per agent), what waits for her
/// (the gate) and the latest steps. Plus the page's own rules that live in office.js (read as text).
public class OfficeTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);   // 11:00 in Brussels

    private static ClaimsPrincipal As(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "x@loopcasts.example"), new Claim(ClaimTypes.Role, role)], "test"));

    private static (IServiceProvider, AppDbContext) Db()
    {
        var sp = TestDb.Services();
        return (sp, sp.GetRequiredService<AppDbContext>());
    }

    private static Case C(string title, CaseStage stage, string? department, string? holder, double hoursAgo, DateTime? closed = null) => new()
    {
        Title = title, About = $"test {title}", Stage = stage, Department = department, Holder = holder,
        CreatedAt = Now.AddHours(-hoursAgo), Since = Now.AddHours(-hoursAgo), ClosedAt = closed,
    };

    [Fact]   // criterion 1: columns = stages, rows = the orchestrator + five departments with their agent; a card says
             // what (reference + title), who has it and since when, and links to its case
    public async Task Load_CasesInStageColumns_AgentRows()
    {
        var (sp, db) = Db();
        var cases = new[]
        {
            C("T-1: Invoice?", CaseStage.New, null, null, 1),
            C("T-2: Login", CaseStage.WithDepartment, StaffService.Support, null, 2),
            C("Stripe: paid, order unpaid", CaseStage.Working, StaffService.Finance, "agent-finance", 3),
            C("T-3: Refund please", CaseStage.WaitingForMarieke, StaffService.Support, "agent-support", 30),
            C("Course without lessons", CaseStage.Done, StaffService.Content, "agent-content", 5, Now.AddHours(-1)),
            C("Closed yesterday", CaseStage.Done, StaffService.Support, null, 50, Now.AddDays(-1)),
        };
        db.Cases.AddRange(cases);
        await db.SaveChangesAsync();

        var view = await sp.GetRequiredService<Office>().LoadAsync(Now);
        Office.Lane Lane(string key) => view.Lanes.Single(l => l.Key == key);
        Office.Card Card(Case c) => view.Lanes.SelectMany(l => l.Cards).Single(x => x.Key == $"case:{c.Id}");

        Assert.Equal(["New", "WithDepartment", "Working", "WaitingForMarieke", "Done"], view.Columns.Select(c => c.Key));
        Assert.Equal(["New", "With a department", "Working", "Waiting for Marieke", "Done today"], view.Columns.Select(c => c.Name));
        Assert.Equal(["triage", "support", "finance", "content", "marketing", "it"], view.Lanes.Select(l => l.Key));
        Assert.Equal(["Triage", "Support", "Finance", "Content", "Marketing", "IT"], view.Lanes.Select(l => l.Name));
        Assert.Equal(Cases.Agents.Select(a => (a.Scope, a.Name, $"/Admin/Agent/{a.Scope}")),
            view.Lanes.Select(l => (l.Agent.Key, l.Agent.Name, l.Agent.Link)));

        Assert.Equal(("triage", $"C-{cases[0].Id}", "T-1: Invoice?", "New", "Orchestrator (AI)", $"/Admin/Case/{cases[0].Id}"),
            ("triage", Card(cases[0]).Ref, Card(cases[0]).Title, Card(cases[0]).Column, Card(cases[0]).Who, Card(cases[0]).Link));
        Assert.Equal(["WithDepartment", "WaitingForMarieke"], Lane("support").Cards.Select(c => c.Column));
        Assert.Equal("Support agent (AI)", Card(cases[1]).Who);                 // nobody took it yet: the row's agent
        Assert.Equal(("Finance agent (AI)", "Working"), (Card(cases[2]).Who, Card(cases[2]).Column));
        Assert.Equal(("Marieke", true), (Card(cases[3]).Who, Card(cases[3]).Late));   // more than a day in this stage
        Assert.Equal((Now.AddHours(-2), DateTimeKind.Utc, false), (Card(cases[1]).Since, Card(cases[1]).Since.Kind, Card(cases[1]).Late));
        Assert.Equal(("Done", Now.AddHours(-1), false), (Card(cases[4]).Column, Card(cases[4]).DoneAt, Card(cases[4]).Late));
        Assert.DoesNotContain(view.Lanes.SelectMany(l => l.Cards), c => c.Key == $"case:{cases[5].Id}");   // not today
        Assert.Empty(Lane("marketing").Cards);
    }

    [Fact]   // criterion 1: a cell shows at most Cap cards: open work oldest first, Done the newest first; the rest is counted
    public async Task Load_CapPerCell_OldestFirst_DoneNewestFirst()
    {
        var (sp, db) = Db();
        db.Cases.AddRange(Enumerable.Range(1, Office.Cap + 2).Select(i => C($"Open {i}", CaseStage.WithDepartment, StaffService.Support, null, i)));
        db.Cases.AddRange(Enumerable.Range(1, Office.Cap + 1).Select(i => C($"Done {i}", CaseStage.Done, StaffService.Support, null, 3, Now.AddMinutes(-i))));
        await db.SaveChangesAsync();

        var lane = (await sp.GetRequiredService<Office>().LoadAsync(Now)).Lanes.Single(l => l.Key == "support");
        Assert.Equal(["Open 6", "Open 5", "Open 4", "Open 3"], lane.Cards.Where(c => c.Column == "WithDepartment").Select(c => c.Title));
        Assert.Equal(["Done 1", "Done 2", "Done 3", "Done 4"], lane.Cards.Where(c => c.Column == "Done").Select(c => c.Title));
        Assert.Equal(new Dictionary<string, int> { ["WithDepartment"] = 2, ["Done"] = 1 }, lane.More);
    }

    [Fact]   // criterion 1: each row's agent has one light: paused wins, then away (no check-in), working (holds a case), idle
    public async Task Light_PausedAwayWorkingIdle()
    {
        Assert.Equal("paused", Office.LightState(true, Now, true, Now));
        Assert.Equal("away", Office.LightState(false, Now.AddMinutes(-3), true, Now));
        Assert.Equal("away", Office.LightState(false, null, false, Now));
        Assert.Equal("working", Office.LightState(false, Now.AddSeconds(-30), true, Now));
        Assert.Equal("idle", Office.LightState(false, Now.AddSeconds(-30), false, Now));

        var (sp, db) = Db();   // the real pauses (check-ins are static, shared by parallel tests: only the pure rule above)
        db.AgentSettings.Add(new AgentSetting { Agent = "agent-content", Paused = true });
        await db.SaveChangesAsync();
        var lanes = (await sp.GetRequiredService<Office>().LoadAsync(Now)).Lanes;
        Assert.Equal(["content"], lanes.Where(l => l.Agent.State == "paused").Select(l => l.Key));
        db.AgentSettings.Add(new AgentSetting { Agent = Cases.AllAgents, Paused = true });
        await db.SaveChangesAsync();
        Assert.All((await sp.GetRequiredService<Office>().LoadAsync(Now)).Lanes, l => Assert.Equal("paused", l.Agent.State));
    }

    [Fact]   // criterion 4: "Waiting for you" = the gate's pending requests (not other proposals, not decided, not expired),
             // the one that waits longest first, each linking to its request
    public async Task Load_WaitingForYou_OnlyTheGate()
    {
        var (sp, db) = Db();
        var refund = C("T-3: Refund please", CaseStage.Done, StaffService.Support, "agent-support", 50, Now.AddDays(-2));   // closed: not on the board
        db.Cases.Add(refund);
        await db.SaveChangesAsync();
        Proposal P(string type, double hoursAgo, ProposalStatus status = ProposalStatus.Pending, int? caseId = null) => new()
        {
            Type = type, Target = "1", Payload = "", Reason = "r", Department = StaffService.Admin, ProposedBy = "agent-support",
            CreatedAt = Now.AddHours(-hoursAgo), Status = status, CaseId = caseId,
        };
        var ask = P("order.refund", 1, caseId: refund.Id);
        var promise = P("case.promise", 30);
        db.Proposals.AddRange(ask, promise, P("course.publish", 2), P("order.refund", 3, ProposalStatus.Approved),
            P(Approvals.HeldReply, 8 * 24));   // older than 7 days: expired, Approvals marks it
        await db.SaveChangesAsync();

        var waiting = (await sp.GetRequiredService<Office>().LoadAsync(Now)).Waiting;
        Assert.Equal([promise.Id, ask.Id], waiting.Select(w => w.Id));
        Assert.Equal(("Allow a promise to a customer (a discount, credit or deadline)", (string?)null, true, $"/Admin/Approvals#prop-{promise.Id}"),
            (waiting[0].What, waiting[0].Case, waiting[0].Late, waiting[0].Link));
        Assert.Equal(("Refund an order", $"C-{refund.Id} T-3: Refund please", false, DateTimeKind.Utc),
            (waiting[1].What, waiting[1].Case, waiting[1].Late, waiting[1].Since.Kind));
    }

    [Fact]   // criterion 4: the feed = the latest steps of every case, newest first: when, who (an agent links to its page),
             // what kind, which case, and the text shortened
    public async Task Load_Feed_LatestStepsNewestFirst()
    {
        var (sp, db) = Db();
        var c = C("T-4: Adding a colleague", CaseStage.Working, StaffService.Support, "agent-support", 1);
        db.Cases.Add(c);
        await db.SaveChangesAsync();
        db.CaseEvents.AddRange(Enumerable.Range(1, Office.FeedSize + 2).Select(i => new CaseEvent
            { CaseId = c.Id, At = Now.AddMinutes(i - 30), Actor = Cases.Site, Kind = "created", Text = $"step {i}" }));
        await db.SaveChangesAsync();
        db.CaseEvents.AddRange(
            new CaseEvent { CaseId = c.Id, At = Now.AddMinutes(-2), Actor = "marieke@loopcasts.admin", Kind = "approved", Text = "Yes." },
            new CaseEvent { CaseId = c.Id, At = Now.AddMinutes(-1), Actor = "agent-support", Kind = "taken", Text = new string('x', 300) });
        await db.SaveChangesAsync();

        var feed = (await sp.GetRequiredService<Office>().LoadAsync(Now)).Feed;
        Assert.Equal(Office.FeedSize, feed.Count);
        Assert.Equal(feed.Select(s => s.Id).OrderDescending(), feed.Select(s => s.Id));
        Assert.Equal(("Support agent (AI)", "/Admin/Agent/agent-support", "taken", $"C-{c.Id}", "T-4: Adding a colleague", $"/Admin/Case/{c.Id}"),
            (feed[0].Who, feed[0].WhoLink, feed[0].Kind, feed[0].Case, feed[0].Title, feed[0].Link));
        Assert.Equal((160, '…', DateTimeKind.Utc), (feed[0].Text.Length, feed[0].Text[^1], feed[0].At.Kind));
        Assert.Equal(("Marieke De Smet", (string?)null), (feed[1].Who, feed[1].WhoLink));   // her name, never her address
        Assert.Equal(("the site", "step 14"), (feed[2].Who, feed[2].Text));
    }

    [Fact]   // criterion 5: Approvals lists the gate; a pending proposal of another type (none are made since #159) still
             // shows, so nothing waits unseen; the decided history is the gate only
    public async Task Approvals_OnlyTheGate()
    {
        var (sp, db) = Db();
        Proposal P(string type, ProposalStatus status) => new()
        {
            Type = type, Target = "1", Payload = "", Reason = "r", Department = StaffService.Admin, ProposedBy = "agent-support",
            CreatedAt = DateTime.UtcNow.AddHours(-1), Status = status, DecidedAt = status == ProposalStatus.Pending ? null : DateTime.UtcNow,
        };
        var (pending, decided) = (P("order.refund", ProposalStatus.Pending), P("case.promise", ProposalStatus.Approved));
        var other = P("course.publish", ProposalStatus.Pending);
        db.Proposals.AddRange(pending, decided, other, P("ticket.reply", ProposalStatus.Approved));
        await db.SaveChangesAsync();

        var list = await sp.GetRequiredService<Approvals>().ListAsync(As(StaffService.Admin));
        Assert.Equal([pending.Id, other.Id], list.Pending.Select(p => p.Id).Order());
        Assert.Equal([decided.Id], list.Decided.Select(p => p.Id));
        Assert.Equal(new[] { "order.refund", "case.promise", Approvals.HeldReply, Approvals.HeldNewsletter, Faq.Action }.Order(), Approvals.GateTypes.Order());   // #164: + the FAQ
    }

    [Fact]   // criteria 4, 5: "Admin" leads Marieke to the Office (Admin only); the menu starts with it and has no Agents
    public void Home_IsTheOffice_MenuWithoutAgents()
    {
        Assert.Equal("/Admin/Office", StaffService.Home(As(StaffService.Admin)));
        Assert.Equal("/Admin/Index", StaffService.Home(As(StaffService.Support)));   // other staff: the dashboard
        Assert.False(StaffService.MayOpen(As(StaffService.Support), "/Admin/Office"));   // case titles quote customers
        Assert.Equal("/Admin/Office", StaffService.Navigation[0].Links[0].Page);
        Assert.DoesNotContain(StaffService.Navigation.SelectMany(g => g.Links), l => l.Page == "/Admin/Agents");
    }

    // ---- the page (office.js, read as text) ------------------------------------------------------------------------

    private static string Web(params string[] path) => Path.Combine([PublicApiTests.RepoRoot(), "wwwroot", .. path]);
    private static string Js() => File.ReadAllText(Web("js", "office.js"));
    private static string Page(string file) => File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Pages", "Admin", file));

    private static string Body(string js, string start)
    {
        var i = js.IndexOf(start, StringComparison.Ordinal);
        Assert.True(i >= 0, $"{start} not found");
        return js[i..js.IndexOf("\n    }", i, StringComparison.Ordinal)];
    }

    [Fact]   // criterion 1 (#129): every row has its colour, the 3D board shows as many cards a cell as the server sends,
             // three.js loads only when the stage shows (one vendored version, no models)
    public void Js_RowColours_CellSize_LazyThree()
    {
        var js = Js();
        var start = js.IndexOf("const COLOR = {", StringComparison.Ordinal);
        var colors = js[start..js.IndexOf("};", start, StringComparison.Ordinal)];
        Assert.All(Cases.Agents, a => Assert.Contains($"{Office.RowOf(a.Department)}: '#", colors));
        Assert.Contains($"const LINES = {Office.Cap};", js);
        Assert.Contains("import('/lib/three/three.module.js')", js);
        Assert.Empty(Directory.GetFiles(Web("models"), "*.glb"));
        Assert.Equal(["three.core.js", "three.module.js"], Directory.GetFiles(Web("lib", "three"), "*.js").Select(Path.GetFileName).Order());
    }

    [Fact]   // criterion 2: the arm carries a card when its case changes row (a hand-off) or column (a stage), never on the
             // first draw; idle, it only points at what waits longest for Marieke
    public void Arm_CarriesAHandOff_ReviewsWhatWaitsForMarieke()
    {
        var js = Js();
        Assert.Contains("if (prev && e?.data && (e.data.column !== c.column || e.data.lane !== lane.key)", js);
        Assert.Contains("const back = lane === e.data.lane && col === e.data.column;", js);   // A→B→A while it waited
        Assert.Contains("Math.acos(clamp((L1 * L1 + L2 * L2 - d * d) / (2 * L1 * L2)", js);   // law of cosines: the elbow
        var carry = Body(js, "function carry(e)");
        Assert.True(carry.IndexOf("tip.attach(e.group)", StringComparison.Ordinal) < carry.IndexOf("scene.attach(e.group)", StringComparison.Ordinal));
        Assert.Contains("paint(e);", carry);   // lands in its new row's colour
        Assert.DoesNotContain("attach", Body(js, "function review(e)"));
        Assert.Contains("e.data.column === MARIEKE", Body(js, "const oldest = ()"));
        Assert.Contains("Date.parse(a.data.since) - Date.parse(b.data.since)", Body(js, "const oldest = ()"));
        Assert.DoesNotContain("Math.random", js);
        Assert.Contains(".filter(s => s.id > last)", Body(js, "function update(prev, next)"));   // a new step: its agent's light pulses
    }

    [Fact]   // criteria 2, 3: a card is a link to its case (3D label and grid), clicking the 3D card goes there too; the grid
             // is the same board for phones and Reduce motion; data only as text
    public void Page_CardsAreLinks_GridIsTheAccessibleBoard()
    {
        var js = Js();
        Assert.Contains("label('lbl-card', null, group, 'a')", js);
        Assert.Contains("l.setAttribute('aria-label', words);", js);
        Assert.Contains("if (o) location.href = o.userData.link;", js);
        Assert.Contains("link(c.link, c.key,", Body(js, "function renderGrid()"));
        Assert.DoesNotContain("innerHTML", js);
        var page = Page("Office.cshtml");
        Assert.All(new[] { "id=\"office-waiting\" aria-live=\"polite\"", "id=\"office-feed\"", "id=\"office-grid\"", "aria-pressed=\"false\" hidden" },
            s => Assert.Contains(s, page));
        var css = Page("Office.cshtml.css");
        Assert.Contains("@media (max-width: 720px), (prefers-reduced-motion: reduce) {\n    .office-stage, .office-toggle { display: none !important; }", css);
        Assert.Contains("text-overflow: ellipsis; color: var(--ink)", css);   // a long title ends in "…": the full text is in its tooltip
    }

    [Fact]   // #145: approving on Approvals in the same tab reloads the board: the tab draws the board it left first, so
             // the arm carries what changed meanwhile; per login, and not after a deploy changed the rows or columns
    public void Arm_TabComesBack_CarriesWhatChangedMeanwhile()
    {
        var js = Js();
        Assert.Contains("try { s?.update(null, from ?? state); if (from) s?.update(from, state); } catch { s?.update(null, state); }", js);
        Assert.Contains("sameKeys(saved.lanes, state.lanes) && sameKeys(saved.columns, state.columns)", js);
        Assert.Contains("loopcasts-office-board:${root.dataset.viewer}", js);
        Assert.Contains("Date.now() - s.at < IDLE_MS", js);
        Assert.Contains("if (starting3d && !stage.hidden) save(state);", js);
        Assert.Contains("data-viewer=", Page("Office.cshtml"));
    }

    // ---- #146: "last seen" (any staff request, at most once a minute) --------------------------------------------------

    [Fact]
    public async Task Seen_WrittenAtMostOnceAMinute()
    {
        var sp = TestDb.Services();
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        await sp.GetRequiredService<StaffService>().InviteAsync("Lotte Janssens", "lotte@loopcasts.example", [StaffService.Support], "seed");
        var db = sp.GetRequiredService<AppDbContext>();
        var lotte = (await sp.GetRequiredService<UserManager<IdentityUser>>().FindByEmailAsync("lotte@loopcasts.example"))!;
        string? Stored() => db.UserClaims.AsNoTracking().SingleOrDefault(c => c.UserId == lotte.Id && c.ClaimType == StaffService.LastSeenClaim)?.ClaimValue;

        await StaffService.SeenAsync(db, lotte.Id, Now);
        await StaffService.SeenAsync(db, lotte.Id, Now.AddSeconds(59));
        Assert.Equal(Now.ToString("O"), Stored());
        await StaffService.SeenAsync(db, lotte.Id, Now.AddMinutes(1));
        Assert.Equal(Now.AddMinutes(1).ToString("O"), Stored());
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => StaffService.SeenAsync(db, lotte.Id, Now.AddMinutes(2.5))));   // at once: one write
        Assert.Equal(Now.AddMinutes(2.5).ToString("O"), Stored());
        Assert.False(StaffService.IsOnline(Now.AddMinutes(-5), Now));
    }

    [Fact]   // a failed write (no such login) never stays tracked in the request's own context; written after authorization
    public async Task Seen_FailedWrite_LeavesNothingTracked()
    {
        var db = TestDb.Create();
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => StaffService.SeenAsync(db, $"gone-{Guid.NewGuid()}", Now));
        Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State == EntityState.Added);
        var program = File.ReadAllText(Path.Combine(PublicApiTests.RepoRoot(), "Program.cs"));
        Assert.True(program.IndexOf("app.UseAuthorization();", StringComparison.Ordinal) < program.IndexOf("StaffService.SeenAsync(", StringComparison.Ordinal));
        Assert.Contains("StaffService.IsStaff(context.User)", program);   // customers aren't tracked
    }
}
