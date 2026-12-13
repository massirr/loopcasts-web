using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #96: support tickets. The contact form (also the chat's "Ask a person") opens one; Support answers in
/// Admin › Tickets (the e-mail goes out through n8n); the customer reads and answers on /My.
/// The audit log gets the ticket id and its status, never what the customer wrote.
/// </summary>
public partial class Tickets
{
    private readonly AppDbContext _db;
    private readonly N8nNotifier _n8n;
    public Tickets(AppDbContext db, N8nNotifier n8n) => (_db, _n8n) = (db, n8n);

    public const int NameMax = 100, SubjectMax = 120, MessageMax = 4000;
    public static readonly TimeSpan Unanswered = TimeSpan.FromHours(24);
    public static readonly TicketStatus[] Columns = [TicketStatus.New, TicketStatus.Waiting, TicketStatus.Answered, TicketStatus.Closed];

    public const string RateLimit = "contact";
    /// The contact form's limit (Program.cs): POSTs per IP address in a fixed window; GETs are free.
    /// ponytail: in memory, per app instance (F1 runs one); a restart resets it. Several instances = a shared store.
    public static RateLimitPartition<string> ContactLimit(HttpContext http) => HttpMethods.IsPost(http.Request.Method)
        ? RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10) })
        : RateLimitPartition.GetNoLimiter("read");

    public static string Label(TicketStatus s) => s == TicketStatus.Waiting ? "Waiting for customer" : s.ToString();

    /// #76's pattern (n8n "Check answer"): card numbers (13-19 digits) and IBANs never get stored.
    // IBAN: country + check digits, the bank code (may hold letters: NL "ABNA"), then digits only, so the word after it stays.
    [GeneratedRegex(@"\d(?:[ -]?\d){12,18}|\b[A-Z]{2}\d{2} ?[A-Z0-9]{4}(?: ?\d{4}){2,}(?: ?\d{1,4})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex CardOrBank();
    public static string Mask(string text) => CardOrBank().Replace(text, "[hidden]");

    private static string Clean(string text, int max) => Mask(text.Trim() is var t && t.Length > max ? t[..max] : text.Trim());
    /// Name and subject are one line: a line break would end up in the reply mail's Subject header.
    private static string OneLine(string text, int max) => Clean(Spaces().Replace(text, " "), max);
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// #164: a chat question's subject is the question itself (the Office card shows it), one line, at most 80 characters.
    public static string ChatSubject(string question)
    {
        var q = Mask(Spaces().Replace(question, " ").Trim());
        if (q.Length <= 80) return $"Chat: {q}";
        var cut = q.LastIndexOf(' ', 79);   // at a word, unless the first word is very long
        return $"Chat: {q[..(cut < 20 ? 79 : cut)]}…";
    }

    /// The contact form, after its own validation (ContactModel). Works without n8n: nothing is sent.
    public async Task<Ticket> OpenAsync(string name, string email, string subject, string message, string source)
    {
        var now = DateTime.UtcNow;
        var ticket = new Ticket
        {
            Name = OneLine(name, NameMax), Email = email.Trim(), Subject = OneLine(subject, SubjectMax),
            Source = source == Ticket.Chat ? Ticket.Chat : Ticket.Form, CreatedAt = now, WaitingSince = now,
            Messages = [new() { Author = OneLine(name, NameMax), Body = Clean(message, MessageMax), At = now }],
        };
        _db.Tickets.Add(ticket);
        await _db.SaveChangesAsync();   // first save: the id is the reference
        Audit.Add(_db, "customer", "ticket.open", ticket.Reference, ticket.Source);
        // #159: every new question is a case on the work board; the orchestrator agent sends it to a department
        await Cases.OpenAsync(_db, $"ticket {ticket.Id}", $"{ticket.Reference}: {ticket.Subject}", null,
            $"New ticket {ticket.Reference} from the {ticket.Source}.");
        await _db.SaveChangesAsync();
        return ticket;
    }

    public Task<Ticket?> FindAsync(int id) =>
        _db.Tickets.Include(t => t.Messages.OrderBy(m => m.At)).FirstOrDefaultAsync(t => t.Id == id);

    /// The board: per column, the oldest unanswered first. Search = reference, e-mail, name or subject.
    public async Task<List<Ticket>> BoardAsync(string? source, string? search)
    {
        var q = _db.Tickets.AsNoTracking();
        if (source is Ticket.Form or Ticket.Chat) q = q.Where(t => t.Source == source);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var id = int.TryParse(s.TrimStart('T', 't', '-'), out var n) ? n : 0;
            q = q.Where(t => t.Id == id || EF.Functions.Like(t.Email, $"%{s}%") || EF.Functions.Like(t.Name, $"%{s}%")
                || EF.Functions.Like(t.Subject, $"%{s}%"));
        }
        return await q.OrderBy(t => t.WaitingSince).ToListAsync();
    }

    /// #98: a drafted reply (the Customer service agent, or an MCP client) waiting in Approvals, and what the ticket
    /// becomes when it is sent. Closed stays a person's choice.
    public record Draft(string Reply, TicketStatus Next, string? From = null);   // #159: From = the agent who signs it

    public static Draft? ParseDraft(string payload)
    {
        try { return JsonSerializer.Deserialize<Draft>(payload); }
        catch (JsonException) { return null; }
    }

    /// The reply proposals for a ticket: an old drafted reply (#98) and an agent reply the safety check held (#159).
    public static readonly string[] DraftTypes = ["ticket.reply", Approvals.HeldReply];

    /// #184: the newest reply waiting for a decision on this ticket, of either kind ("Change it first" opens it).
    public static Task<Proposal?> PendingDraftAsync(AppDbContext db, int ticketId) =>
        db.Proposals.AsNoTracking().Where(p => DraftTypes.Contains(p.Type) && p.Target == ticketId.ToString()
            && p.Status == ProposalStatus.Pending).OrderByDescending(p => p.Id).FirstOrDefaultAsync();

    public static string? CheckDraft(Draft? d) =>
        d is null || string.IsNullOrWhiteSpace(d.Reply) ? "The draft has no reply text."
        : d.Reply.Length > MessageMax ? $"Keep the reply under {MessageMax} characters."
        : d.Next is not (TicketStatus.Answered or TicketStatus.Waiting) ? "A draft leaves the ticket Answered or Waiting for customer."
        : null;

    /// One staff reply on a tracked ticket (saved by the caller): typed here, or an approved draft (#98).
    public static TicketMessage AddReply(Ticket t, string author, string body, TicketStatus next)
    {
        var reply = new TicketMessage { FromStaff = true, Author = author, Body = Clean(body, MessageMax), At = DateTime.UtcNow };
        t.Messages.Add(reply);
        t.Status = next;
        return reply;
    }

    /// Support replies: stored first, then n8n mails it. Next = Waiting (we asked something), Answered or Closed.
    public async Task<(string? Error, bool Emailed)> ReplyAsync(int id, string? message, TicketStatus next, ClaimsPrincipal staff)
    {
        if (await FindAsync(id) is not { } t) return ("This ticket doesn't exist.", false);
        if (string.IsNullOrWhiteSpace(message)) return ("Write your reply first.", false);
        if (next == TicketStatus.New || !Enum.IsDefined(next)) return ("Choose what happens next: waiting for customer, answered or closed.", false);

        var who = Audit.Who(staff);
        var reply = AddReply(t, await FirstNameAsync(_db, staff.Identity?.Name), message, next);
        Audit.Add(_db, who, "ticket.reply", t.Reference, Label(next));
        // #98: a draft waiting for this ticket leaves the inbox: this reply (the draft edited, or written anew) replaced it
        // #184: a held agent reply too; its case goes back to the agent with this note
        // ponytail: an Approve at the very same moment makes this save fail (concurrency token); one of the two wins
        foreach (var type in DraftTypes)
            await Approvals.SettleAsync(_db, type, t.Id.ToString(), ProposalStatus.Approved, who,
                "Answered on the ticket page instead (the draft edited or replaced).");
        await _db.SaveChangesAsync();

        reply.Emailed = await _n8n.TicketRepliedAsync(t, reply.Body);
        await _db.SaveChangesAsync();
        return (null, reply.Emailed == true);
    }

    /// Close, or open again, without writing anything.
    public async Task<string?> SetStatusAsync(int id, TicketStatus status, ClaimsPrincipal staff)
    {
        if (await _db.Tickets.FindAsync(id) is not { } t) return "This ticket doesn't exist.";
        if (!Enum.IsDefined(status)) return "Unknown status.";
        if (t.Status == status) return null;
        t.Status = status;
        if (status == TicketStatus.New) t.WaitingSince = DateTime.UtcNow;
        Audit.Add(_db, Audit.Who(staff), "ticket.status", t.Reference, Label(status));
        await _db.SaveChangesAsync();
        return null;
    }

    /// The customer's own tickets (/My), newest first.
    public Task<List<Ticket>> ForCustomerAsync(string email)
    {
        var e = email.ToLower();
        return _db.Tickets.AsNoTracking().Include(t => t.Messages.OrderBy(m => m.At))
            .Where(t => t.Email.ToLower() == e).OrderByDescending(t => t.CreatedAt).ToListAsync();
    }

    /// The customer answers on /My (no inbound e-mail): only their own, open ticket; it goes back to New.
    public async Task<string?> AnswerAsync(int id, string email, string name, string? message)
    {
        var t = await _db.Tickets.FirstOrDefaultAsync(t => t.Id == id && t.Email.ToLower() == email.ToLower());
        if (t is null) return "This ticket doesn't exist.";
        if (t.Status == TicketStatus.Closed) return "This ticket is closed: ask a new question on the contact page.";
        if (string.IsNullOrWhiteSpace(message)) return "Write your answer first.";
        var now = DateTime.UtcNow;
        _db.Add(new TicketMessage { TicketId = t.Id, Author = OneLine(name, NameMax), Body = Clean(message, MessageMax), At = now });
        (t.Status, t.WaitingSince) = (TicketStatus.New, now);
        Audit.Add(_db, "customer", "ticket.answer", t.Reference, Label(TicketStatus.New));
        // #159: back on the board (a note on its open case, or a new case once the last one was done)
        await Cases.OpenAsync(_db, $"ticket {t.Id}", $"{t.Reference}: {t.Subject}", null, $"The customer wrote again on {t.Reference}.");
        // #98: a draft for their earlier message is out of date; the agent drafts again for this one
        foreach (var type in DraftTypes)
            await Approvals.SettleAsync(_db, type, t.Id.ToString(), ProposalStatus.Expired, "system",
                "Out of date: the customer wrote again before anyone decided.");
        await _db.SaveChangesAsync();
        return null;
    }

    /// #94 Erase: their questions go too (no law asks to keep them). Same SaveChanges as the rest of the erase.
    public static async Task<int> RemoveForAsync(AppDbContext db, string email)
    {
        var e = email.ToLower();
        var tickets = await db.Tickets.Where(t => t.Email.ToLower() == e).ToListAsync();
        db.Tickets.RemoveRange(tickets);   // messages cascade
        // #98/#159: a drafted or held reply names their invoice and plan, a case quotes them: the text goes too
        await Cases.ClearAsync(db, tickets.Select(t => t.Id), []);
        return tickets.Count;
    }

    /// What the customer sees as the author of a staff reply: the first name of the staff login.
    public static async Task<string> FirstNameAsync(AppDbContext db, string? email) =>
        (email is not null ? await CustomerData.StoredNameAsync(db, email) : null)?.Split(' ')[0] ?? "LoopCasts support";
}
