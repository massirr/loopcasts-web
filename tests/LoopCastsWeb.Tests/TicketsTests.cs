using System.Net;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Threading.RateLimiting;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Pages;
using LoopCastsWeb.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LoopCastsWeb.Tests;

/// #96: questions from the contact form (and the chat's "Ask a person") become tickets; Support answers, the e-mail
/// goes out through n8n; the customer reads and answers on /My.
public class TicketsTests
{
    private readonly FakeApi _n8n = new(HttpStatusCode.OK, "{}");
    private readonly ServiceProvider _sp;

    public TicketsTests() => _sp = TestDb.Services(n8n: _n8n, config: new()
    {
        ["N8n:WebhookUrl"] = "https://n8n.test/webhook/x",
        ["N8n:Secret"] = "n8n-secret-not-real",
    });

    private AppDbContext Db => _sp.GetRequiredService<AppDbContext>();
    private Tickets Tickets => _sp.GetRequiredService<Tickets>();
    private static readonly ClaimsPrincipal Lotte = new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "lotte@loopcasts.example"), new Claim(ClaimTypes.Role, StaffService.Support)], "test"));

    private Task<Ticket> Ask(string message = "How do I add a colleague?", string email = "ann@example.com") =>
        Tickets.OpenAsync(" Ann Peeters ", email, "Team seats", message, Ticket.Form);

    [Fact]   // criterion 1: a ticket with a reference; card and bank numbers never stored; no customer text in the audit
    public async Task Contact_OpensTicket_MasksCardAndBank()
    {
        var t = await Ask("My card 4111 1111 1111 1111 was charged twice, refund to BE68 5390 0754 7034 please");

        Assert.Equal(($"T-{t.Id}", "Ann Peeters", TicketStatus.New), (t.Reference, t.Name, t.Status));
        var body = Db.Tickets.AsNoTracking().Include(x => x.Messages).Single().Messages.Single().Body;
        Assert.Equal("My card [hidden] was charged twice, refund to [hidden] please", body);
        Assert.Empty(_n8n.Requests);   // works with n8n down: nothing is sent
        var audit = Db.AuditEntries.AsNoTracking().Single();
        Assert.Equal(("customer", "ticket.open", t.Reference, Ticket.Form), (audit.Actor, audit.Action, audit.Target, audit.Result));
    }

    [Fact]   // criterion 1: 5 messages per 10 minutes per address; reading the page is never limited
    public void Contact_RateLimitPerAddress()
    {
        RateLimitLease Try(string method, string ip)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = method;
            http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            var partition = Tickets.ContactLimit(http);
            return Limiters.GetOrAdd(partition.PartitionKey, _ => partition.Factory(partition.PartitionKey)).AttemptAcquire();
        }

        for (var i = 0; i < 5; i++) Assert.True(Try("POST", "203.0.113.7").IsAcquired);
        Assert.False(Try("POST", "203.0.113.7").IsAcquired);
        Assert.True(Try("POST", "198.51.100.2").IsAcquired);   // someone else
        for (var i = 0; i < 20; i++) Assert.True(Try("GET", "203.0.113.7").IsAcquired);
    }
    private static readonly ConcurrentDictionary<string, RateLimiter> Limiters = new();

    [Fact]   // criterion 3: per column, the oldest unanswered first; filters by source and search
    public async Task Board_OldestFirst_Filters()
    {
        var newer = await Ask();
        var older = await Tickets.OpenAsync("Bob", "bob@example.com", "Invoice", "Where is my invoice?", Ticket.Chat);
        older.WaitingSince = DateTime.UtcNow.AddHours(-30);
        await Db.SaveChangesAsync();

        Assert.Equal([older.Id, newer.Id], (await Tickets.BoardAsync(null, null)).Select(t => t.Id));
        Assert.Equal([older.Id], (await Tickets.BoardAsync(Ticket.Chat, null)).Select(t => t.Id));
        Assert.Equal([newer.Id], (await Tickets.BoardAsync(null, "seats")).Select(t => t.Id));
        Assert.Equal([older.Id], (await Tickets.BoardAsync(null, older.Reference)).Select(t => t.Id));
    }

    [Fact]   // criterion 4: the reply is stored, mailed through n8n, and the status changes; n8n down = stored anyway
    public async Task Reply_StoredMailedStatusChanges()
    {
        var t = await Ask();

        var (error, emailed) = await Tickets.ReplyAsync(t.Id, "Open My courses › Your team.", TicketStatus.Waiting, Lotte);

        Assert.Null(error);
        Assert.True(emailed);
        Db.ChangeTracker.Clear();
        var saved = (await Tickets.FindAsync(t.Id))!;
        Assert.Equal(TicketStatus.Waiting, saved.Status);
        Assert.Equal((true, "Open My courses › Your team.", true), (saved.Messages[^1].FromStaff, saved.Messages[^1].Body, saved.Messages[^1].Emailed));
        var sent = Assert.Single(_n8n.Requests).Body!;
        Assert.Contains("ticket.replied", sent);
        Assert.Contains(t.Reference, sent);
        Assert.Contains($"\"from\":\"{saved.Messages[^1].Author}\"", sent);   // #190: the mail signs with who wrote it
        Assert.Contains(Db.AuditEntries.AsNoTracking().ToList(), a => a is { Action: "ticket.reply", Result: "Waiting for customer" });
        Assert.DoesNotContain(Db.AuditEntries.AsNoTracking().ToList(), a => a.Result.Contains("My courses"));   // no text in the audit

        Assert.NotNull((await Tickets.ReplyAsync(t.Id, "  ", TicketStatus.Answered, Lotte)).Error);
        Assert.NotNull((await Tickets.ReplyAsync(t.Id, "x", TicketStatus.New, Lotte)).Error);
        Assert.NotNull((await Tickets.ReplyAsync(t.Id, "x", (TicketStatus)7, Lotte)).Error);

        var down = TestDb.Services(n8n: new FakeApi(HttpStatusCode.ServiceUnavailable, "{}"), config: new() { ["N8n:WebhookUrl"] = "https://n8n.test/x" });
        var tickets = down.GetRequiredService<Tickets>();
        var other = await tickets.OpenAsync("Ann", "ann@example.com", "Hi", "Hello", Ticket.Form);
        Assert.Equal((null, false), await tickets.ReplyAsync(other.Id, "Hi Ann", TicketStatus.Answered, Lotte));
        Assert.False((await tickets.FindAsync(other.Id))!.Messages[^1].Emailed);
    }

    [Fact]   // criterion 5: only your own, open ticket; your answer puts it back in New
    public async Task Customer_AnswersOwnOpenTicket()
    {
        var t = await Ask();
        await Tickets.ReplyAsync(t.Id, "Which plan do you have?", TicketStatus.Waiting, Lotte);

        Assert.NotNull(await Tickets.AnswerAsync(t.Id, "bob@example.com", "Bob", "mine now"));   // not Bob's
        Assert.Null(await Tickets.AnswerAsync(t.Id, "ANN@example.com", "Ann", "The team plan, card 4111111111111111"));

        Db.ChangeTracker.Clear();
        var mine = Assert.Single(await Tickets.ForCustomerAsync("ann@example.com"));
        Assert.Equal(TicketStatus.New, mine.Status);
        Assert.Equal(["How do I add a colleague?", "Which plan do you have?", "The team plan, card [hidden]"], mine.Messages.Select(m => m.Body));
        Assert.Empty(await Tickets.ForCustomerAsync("bob@example.com"));

        await Tickets.SetStatusAsync(t.Id, TicketStatus.Closed, Lotte);
        Assert.NotNull(await Tickets.AnswerAsync(t.Id, "ann@example.com", "Ann", "one more thing"));   // closed: ask a new question
    }

    [Fact]   // criterion 6: tile "open tickets" and "unanswered > 24 h" for Support; nothing for Content
    public async Task Dashboard_OpenTicketsAndLateOnes()
    {
        var late = await Ask();
        late.WaitingSince = DateTime.UtcNow.AddHours(-26);
        await Ask("Another question");
        await Db.SaveChangesAsync();
        var dashboard = _sp.GetRequiredService<Dashboard>();

        var view = await dashboard.LoadAsync(Lotte, DateTime.UtcNow);

        var tile = view.Tiles.Single(t => t.Title == "Open tickets");
        Assert.Equal(("2", "2 waiting for us, 1 longer than 24 h"), (tile.Value, tile.Detail));
        var item = Assert.Single(view.Attention, a => a.Page == "/Admin/Tickets");
        Assert.Equal($"ticket-{late.Id}", item.Fragment);
        var pieter = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, StaffService.Content)], "test"));
        Assert.DoesNotContain((await dashboard.LoadAsync(pieter, DateTime.UtcNow)).Tiles, t => t.Title == "Open tickets");
    }

    [Fact]   // criterion 7: an e-mail change moves the tickets; the pages are Support + Admin only
    public async Task EmailChange_MovesTickets_PagesForSupport()
    {
        await Ask(email: "Ann@Example.com");

        await CustomerData.MoveToEmailAsync(Db, "ann@example.com", "ann@new.be");

        Db.ChangeTracker.Clear();
        Assert.Single(await Tickets.ForCustomerAsync("ann@new.be"));
        Assert.Equal([StaffService.Admin, StaffService.Support], StaffService.RolesFor("/Admin/Tickets"));
        Assert.Equal([StaffService.Admin, StaffService.Support], StaffService.RolesFor("/Admin/Ticket"));
    }

    [Fact]   // criteria 1 + 2: the chat's question is filled in (masked); logged in = the login's e-mail; one-line subject
    public async Task ContactPage_ChatPrefill_LoginEmail()
    {
        ContactModel Page(ClaimsPrincipal user) => new(Tickets, Db)
        {
            PageContext = new() { HttpContext = new DefaultHttpContext { User = user } }, From = Ticket.Chat,
        };
        var visitor = Page(new ClaimsPrincipal(new ClaimsIdentity()));
        await visitor.OnGetAsync("Refund to BE68 5390 0754 7034 please");
        Assert.Equal(("Chat: Refund to [hidden] please", "Refund to [hidden] please", ""), (visitor.Input.Subject, visitor.Input.Message, visitor.Input.Email));

        var ann = Page(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "ann@example.com")], "test")));
        ann.Input = new() { Name = "Ann", Email = "bob@example.com", Subject = "Hi\r\nBcc: x@example.com", Message = "Hello" };
        await ann.OnPostAsync();

        var t = Db.Tickets.AsNoTracking().Single();
        Assert.Equal(("ann@example.com", Ticket.Chat, "Hi Bcc: x@example.com"), (t.Email, t.Source, t.Subject));   // never Bob's /My
    }

    [Fact]   // the #76 pattern, like n8n's "Check answer": cards and IBANs, not prices or dates
    public void Mask_CardsAndIbans_NotOtherNumbers()
    {
        Assert.Equal("[hidden] and [hidden]", Tickets.Mask("4111-1111-1111-1111 and be68539007547034"));
        Assert.Equal("Order 1042 of €149.00 on 02/12/2026", Tickets.Mask("Order 1042 of €149.00 on 02/12/2026"));
        Assert.Equal("[hidden] please", Tickets.Mask("NL91 ABNA 0417 1643 00 please"));   // bank code with letters; the word stays
    }
    [Theory]   // #184 (finding 3): "Change it first" opens the waiting reply of either kind; sending it settles it and its case
    [InlineData("ticket.reply")]
    [InlineData(Approvals.HeldReply)]
    public async Task ChangeItFirst_OpensWaitingReply_SendingSettlesItAndItsCase(string type)
    {
        var t = await Ask();
        var c = Db.Cases.Single(x => x.About == $"ticket {t.Id}");   // the ticket's own case, waiting on the held reply
        (c.Department, c.Stage) = (StaffService.Support, CaseStage.WaitingForMarieke);
        Db.Proposals.Add(new Proposal { Type = type, Target = t.Id.ToString(), CaseId = c.Id, Reason = "It mentions 8 lessons.",
            Payload = """{"Reply":"Hi, your course has 8 lessons.","Next":2}""", CreatedAt = DateTime.UtcNow, Department = StaffService.Admin });
        await Db.SaveChangesAsync();

        var draft = await LoopCastsWeb.Services.Tickets.PendingDraftAsync(Db, t.Id);
        Assert.Equal("Hi, your course has 8 lessons.", LoopCastsWeb.Services.Tickets.ParseDraft(draft!.Payload)!.Reply);

        Assert.Null((await Tickets.ReplyAsync(t.Id, "Hi, your course has eight lessons.", TicketStatus.Answered, Lotte)).Error);
        Db.ChangeTracker.Clear();
        Assert.Null(await LoopCastsWeb.Services.Tickets.PendingDraftAsync(Db, t.Id));
        Assert.Equal(CaseStage.WithDepartment, Db.Cases.AsNoTracking().Single(x => x.Id == c.Id).Stage);   // back to its agent
    }
}
