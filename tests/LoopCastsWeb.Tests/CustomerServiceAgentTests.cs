using System.Net;
using System.Security.Claims;
using LoopCastsWeb.Api;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LoopCastsWeb.Services.Agents.CustomerServiceAgent;

namespace LoopCastsWeb.Tests;

/// #98: Lotte's agent drafts ticket replies; she sends, edits or rejects them. Unclear or angry tickets go to a person.
public class CustomerServiceAgentTests
{
    private static readonly ClaimsPrincipal Lotte = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "lotte@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Support)], "test"));
    private static readonly ClaimsPrincipal Marieke = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "marieke@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Admin)], "test"));

    [Theory]   // criteria 1, 3, 4: category and confidence from the words; tone; refund
    [InlineData("Invoice?", "Where can I find my invoice?", "billing", Confidence.Medium, false, false)]
    [InlineData("Factuur", "Kan ik een factuur met btw krijgen?", "billing", Confidence.High, false, false)]
    [InlineData("Can't log in", "I reset my password but I still can't log in.", "access", Confidence.High, false, false)]
    [InlineData("Course question", "Which n8n course should I start with?", "content", Confidence.High, false, false)]
    [InlineData("Invoice for my course", "See subject.", "billing", Confidence.Low, false, false)]   // a tie: a person reads it
    [InlineData("Hello", "Quick question.", "other", Confidence.Low, false, false)]
    [InlineData("Refund NOW", "This is ridiculous, I want my money back!!!", "billing", Confidence.High, true, true)]
    [InlineData("WHERE IS MY INVOICE", "I PAID TWO WEEKS AGO", "billing", Confidence.High, true, false)]   // shouting
    [InlineData("Refund", "Can I get a refund for the second month, please?", "billing", Confidence.Medium, false, true)]
    public void Assess_Rules(string subject, string message, string category, Confidence confidence, bool angry, bool refund)
    {
        var a = Assess($"{subject}\n{message}");
        Assert.Equal((category, confidence, angry, refund), (a.Category, a.Confidence, a.Angry, a.Refund));
        Assert.Equal(angry || confidence == Confidence.Low, a.NeedsPerson is not null);
    }

    private static async Task<(IServiceProvider Sp, AppDbContext Db, Dictionary<string, int> T)> SeedAsync(HttpMessageHandler? claude = null)
    {
        var sp = TestDb.Services(config: claude is null ? null : new() { ["Anthropic:ApiKey"] = "test-key-not-real" }, claude: claude);
        foreach (var role in StaffService.Roles) await sp.GetRequiredService<RoleManager<IdentityRole>>().CreateAsync(new IdentityRole(role));
        await sp.GetRequiredService<StaffService>().InviteAsync("Lotte Janssens", "lotte@loopcasts.example", [StaffService.Support], "seed");

        var db = sp.GetRequiredService<AppDbContext>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var ann = new Order { Name = "Ann", Email = "ann@example.com", Country = "BE", PlanCode = "yearly", Price = 149m, AccessKey = "a", IsPaid = true };
        var bob = new Order { Name = "Bob", Email = "bob@example.com", Country = "BE", PlanCode = "monthly", Price = 15m, AccessKey = "b", IsPaid = true };
        db.Orders.AddRange(ann, bob);
        await db.SaveChangesAsync();
        db.Invoices.Add(new Invoice { OrderId = ann.Id, Number = "2026-0042", IssuedOn = today.AddDays(-10), BillingName = "Ann",
            BillingCountry = "BE", AmountExclVat = 149m, Total = 180.29m });
        db.Accounts.AddRange(new Account { OrderId = ann.Id, Email = "ann@example.com", StartsOn = today.AddDays(-10), EndsOn = today.AddDays(300) },
            new Account { OrderId = bob.Id, Email = "bob@example.com", StartsOn = today.AddDays(-40), EndsOn = today.AddDays(-5), IsActive = false });

        var waiting = DateTime.UtcNow.AddMinutes(-5);
        Ticket T(string email, string subject, string message, TicketStatus status = TicketStatus.New) => new()
        {
            Email = email, Name = email.Split('@')[0], Subject = subject, Source = Ticket.Form, Status = status, CreatedAt = waiting,
            WaitingSince = waiting, Messages = [new() { Author = "x", Body = message, At = waiting }],
        };
        var tickets = new Dictionary<string, Ticket>
        {
            ["billing"] = T("ann@example.com", "Invoice?", "Where is my invoice? I'd like a refund for the second month."),
            ["access"] = T("ann@example.com", "Can't log in", "I can't log in any more, the password reset didn't help."),
            ["ended"] = T("bob@example.com", "Access", "My lessons don't open, is my account locked?"),
            ["angry"] = T("cara@example.com", "This is ridiculous!!", "Money back now."),
            ["unclear"] = T("dan@example.com", "Hello", "Quick question."),
            ["noplan"] = T("eve@example.com", "Login", "I cannot log in."),
            ["answered"] = T("ann@example.com", "Invoice", "Where is my invoice?", TicketStatus.Answered),
            ["access+refund"] = T("fay@example.com", "Can't log in", "The password reset fails and I can't log in. Otherwise I want a refund.", TicketStatus.Closed),
        };
        db.Tickets.AddRange(tickets.Values);
        await db.SaveChangesAsync();
        return (sp, db, tickets.ToDictionary(t => t.Key, t => t.Value.Id));
    }

    private static async Task<Proposal> DraftFor(AppDbContext db, int ticket) =>
        await db.Proposals.AsNoTracking().SingleAsync(p => p.Type == "ticket.reply" && p.Target == ticket.ToString() && p.Status == ProposalStatus.Pending);

    [Fact]   // criteria 1-4, 6: drafts with the customer's facts, never a refund promise, people for the rest, one per message
    public async Task Run_DraftsWithFacts_LeavesTheRestToAPerson()
    {
        var (sp, db, t) = await SeedAsync();
        var runner = sp.GetRequiredService<AgentRunner>();

        var run = (await runner.RunOnceAsync(Definition, "test"))!;

        var drafts = await db.Proposals.AsNoTracking().Where(p => p.Type == "ticket.reply").ToListAsync();
        Assert.Equal(new[] { t["billing"], t["access"], t["ended"], t["noplan"] }.Select(i => i.ToString()).Order(), drafts.Select(p => p.Target).Order());
        Assert.Equal((6, 4), (run.Handled, run.Proposals));
        Assert.Contains($"T-{t["angry"]}: needs a person, the tone is angry; asks for a refund (Finance).", run.Log);
        Assert.Contains($"T-{t["unclear"]}: needs a person, the question isn't clear enough.", run.Log);

        var billing = Tickets.ParseDraft((await DraftFor(db, t["billing"])).Payload)!;
        Assert.Contains("2026-0042", billing.Reply);
        Assert.Contains("finance team looks at every refund request", billing.Reply);
        Assert.DoesNotContain("we will refund", billing.Reply, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Billing question, high confidence; asks for a refund", (await DraftFor(db, t["billing"])).Reason);
        Assert.Contains("Yearly subscription plan is active until", Tickets.ParseDraft((await DraftFor(db, t["access"])).Payload)!.Reply);
        Assert.Contains("Monthly subscription plan ended on", Tickets.ParseDraft((await DraftFor(db, t["ended"])).Payload)!.Reply);
        Assert.Equal(TicketStatus.Waiting, Tickets.ParseDraft((await DraftFor(db, t["noplan"])).Payload)!.Next);   // we asked which address
        Assert.All(drafts, p => Assert.DoesNotContain("@", p.Payload + p.Reason));   // no e-mail addresses in drafts
        Assert.Equal("(text on the proposal)", (await db.AuditEntries.FirstAsync(a => a.Action == "proposal.created")).Result);

        Assert.Equal(0, (await runner.RunOnceAsync(Definition, "test"))!.Proposals);   // one draft per customer message
    }

    [Fact]   // criteria 5, 6: approve sends it as Lotte; editing on the ticket settles the draft; a stale draft is refused
    public async Task Approve_Edit_Refuse()
    {
        var (sp, db, t) = await SeedAsync();
        await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "test");
        var approvals = sp.GetRequiredService<Approvals>();
        var tickets = sp.GetRequiredService<Tickets>();

        // approve as it is: stored with Lotte's first name, the ticket follows the draft, n8n (not set up here) didn't mail it
        var access = await DraftFor(db, t["access"]);
        Assert.Null((await approvals.ApproveAsync(access.Id, Lotte)).Error);
        var ticket = (await tickets.FindAsync(t["access"]))!;
        var reply = ticket.Messages.Last();
        Assert.Equal((TicketStatus.Answered, true, "Lotte", Tickets.ParseDraft(access.Payload)!.Reply, (bool?)false),
            (ticket.Status, reply.FromStaff, reply.Author, reply.Body, reply.Emailed));

        // edit then send: the reply typed on the ticket page settles the waiting draft
        var noplan = await DraftFor(db, t["noplan"]);
        Assert.Null((await tickets.ReplyAsync(t["noplan"], "Which address did you order with?", TicketStatus.Waiting, Lotte)).Error);
        var settled = await db.Proposals.AsNoTracking().SingleAsync(p => p.Id == noplan.Id);
        Assert.Equal((ProposalStatus.Approved, "lotte@loopcasts.example"), (settled.Status, settled.DecidedBy));

        // the customer wrote again before anyone decided: that draft is out of date (not sent), the next run drafts again
        var ended = await DraftFor(db, t["ended"]);
        Assert.Null(await tickets.AnswerAsync(t["ended"], "bob@example.com", "Bob", "It still says my account is locked."));
        Assert.Equal(ProposalStatus.Expired, (await db.Proposals.AsNoTracking().SingleAsync(p => p.Id == ended.Id)).Status);
        Assert.Contains("already expired", (await approvals.ApproveAsync(ended.Id, Lotte)).Error);
        Assert.Equal(1, (await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "test"))!.Proposals);
        Assert.NotEqual(ended.Id, (await DraftFor(db, t["ended"])).Id);

        // rejected: the ticket stays New for Lotte, and the agent doesn't ask again for the same message
        var redraft = await DraftFor(db, t["ended"]);
        Assert.Null((await approvals.RejectAsync(redraft.Id, Lotte, "I'll call him")).Error);
        Assert.Equal(TicketStatus.New, (await tickets.FindAsync(t["ended"]))!.Status);
        Assert.Equal(0, (await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "test"))!.Proposals);

        // closed by hand in the meantime: refused, nothing sent
        var billing = await DraftFor(db, t["billing"]);
        Assert.Null(await tickets.SetStatusAsync(t["billing"], TicketStatus.Closed, Lotte));
        Assert.Contains("closed now", (await approvals.ApproveAsync(billing.Id, Lotte)).Error);
        Assert.DoesNotContain((await tickets.FindAsync(t["billing"]))!.Messages, m => m.FromStaff);
    }

    [Fact]   // criterion 3: a refund asked in any category is acknowledged in the template (never polished, never promised);
             // a polished text that brings up a refund by itself falls back to the template
    public async Task Run_RefundWording_NeverFromThePolish()
    {
        var claude = new FakeApi(HttpStatusCode.OK,
            """{"stop_reason":"end_turn","content":[{"type":"text","text":"Good news: we will refund you today."}]}""");
        var (sp, db, t) = await SeedAsync(claude);
        var row = await db.Tickets.SingleAsync(x => x.Id == t["access+refund"]);
        row.Status = TicketStatus.New;
        await db.SaveChangesAsync();

        await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "test");

        var both = await DraftFor(db, t["access+refund"]);
        Assert.StartsWith("Access question, medium confidence; asks for a refund", both.Reason);
        Assert.EndsWith(RefundLine, Tickets.ParseDraft(both.Payload)!.Reply);
        Assert.All(await db.Proposals.AsNoTracking().Where(p => p.Type == "ticket.reply").ToListAsync(),
            p => Assert.DoesNotContain("we will refund", p.Payload, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, claude.Requests.Count);   // polished: access, ended, noplan; not the two refund questions
    }

    [Fact]   // criteria 1, 5: the same action from an MCP client (customer-service key); Erase takes the draft's text along
    public async Task Mcp_Proposes_Erase_ClearsTheDraft()
    {
        var (sp, db, t) = await SeedAsync();
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = McpScopes.Principal("customer-service") } };
        var answer = await McpTools.ProposeTicketReply(sp.GetRequiredService<Approvals>(), http, t["unclear"], "What is your question?", true, "Asks what they mean");
        Assert.StartsWith("Waiting for approval.", answer);
        var mcp = await DraftFor(db, t["unclear"]);
        Assert.Equal(("mcp: customer-service", TicketStatus.Waiting), (mcp.ProposedBy, Tickets.ParseDraft(mcp.Payload)!.Next));
        Assert.StartsWith("Not proposed", await McpTools.ProposeTicketReply(sp.GetRequiredService<Approvals>(), http, 9999, "Hi", false, "x"));

        await sp.GetRequiredService<AgentRunner>().RunOnceAsync(Definition, "test");
        await Tickets.RemoveForAsync(db, "ann@example.com");   // part of Erase (#94)
        await db.SaveChangesAsync();
        var gone = await db.Proposals.AsNoTracking().Where(p => p.Target == t["billing"].ToString() || p.Target == t["access"].ToString()).ToListAsync();
        Assert.Equal(2, gone.Count);
        Assert.All(gone, p => Assert.Equal(("", "(erased)", ProposalStatus.Expired), (p.Payload, p.Reason, p.Status)));
    }

    [Fact]   // criterion 3: refund questions show for Finance on the dashboard (open tickets only)
    public async Task Dashboard_FlagsRefundsForFinance()
    {
        var (sp, _, t) = await SeedAsync();
        var view = await sp.GetRequiredService<Dashboard>().LoadAsync(Marieke, DateTime.UtcNow);

        var refunds = view.Attention.Where(a => a.Text.StartsWith("Refund asked")).Select(a => a.Fragment).Order();
        Assert.Equal(new[] { $"ticket-{t["billing"]}", $"ticket-{t["angry"]}" }.Order(), refunds);
        Assert.DoesNotContain((await sp.GetRequiredService<Dashboard>().LoadAsync(Lotte, DateTime.UtcNow)).Attention,
            a => a.Text.StartsWith("Refund asked"));   // Support answers; Finance decides
    }
}
