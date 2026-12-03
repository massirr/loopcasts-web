using System.Security.Cryptography;
using System.Text.Json;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #87: the newsletter. The list and its rules live here (ADR 0001: data + rules in code); n8n only mails
/// (event newsletter.mail). Double opt-in: only an address that clicked its confirmation link, and didn't unsubscribe,
/// gets a newsletter. Every newsletter carries that address's own one-click unsubscribe link.
/// </summary>
public class Newsletter
{
    private readonly AppDbContext _db;
    private readonly N8nNotifier _n8n;
    public Newsletter(AppDbContext db, N8nNotifier n8n) => (_db, _n8n) = (db, n8n);

    public const int SubjectMax = 150, TextMax = 10_000;
    /// At most one confirmation mail per address a day: the footer form can't be used to flood someone's inbox.
    public static readonly TimeSpan MailGap = TimeSpan.FromDays(1);
    /// The same subject again within this time = a double click, not a second newsletter.
    public static readonly TimeSpan RepeatGap = TimeSpan.FromHours(1);

    /// The visitor sees the same answer whatever this returns (the list isn't revealed). True = a confirmation mail
    /// went out. Already confirmed, or mailed in the last day: nothing. n8n not reached: a retry may mail again at once.
    public async Task<bool> SubscribeAsync(string email, DateTime nowUtc)
    {
        email = email.Trim().ToLowerInvariant();
        var s = await _db.NewsletterSubscribers.FirstOrDefaultAsync(x => x.Email == email);
        if (s is { ConfirmedAt: not null, UnsubscribedAt: null } || s?.SubscribedAt > nowUtc - MailGap) return false;
        if (s is null) _db.NewsletterSubscribers.Add(s = new() { Email = email, Token = RandomNumberGenerator.GetHexString(32, lowercase: true) });
        var before = s.SubscribedAt;
        (s.SubscribedAt, s.ConfirmedAt, s.UnsubscribedAt) = (nowUtc, null, null);   // after an unsubscribe: opt in again
        // saved BEFORE the mail: n8n may send it and still time out, and then the link in that mail must work
        await _db.SaveChangesAsync();
        if (await _n8n.NewsletterMailAsync(email, "Confirm your LoopCasts newsletter", ConfirmText(s.Token))) return true;
        s.SubscribedAt = before;   // not accepted: this mail doesn't count against the one-a-day limit (a new row: never)
        await _db.SaveChangesAsync();
        return false;
    }

    /// The confirmation link. False = an unknown link, or the address unsubscribed since.
    public async Task<bool> ConfirmAsync(string? token, DateTime nowUtc)
    {
        if (await FindAsync(token) is not { UnsubscribedAt: null } s) return false;
        s.ConfirmedAt ??= nowUtc;
        await _db.SaveChangesAsync();
        return true;
    }

    /// The one-click unsubscribe: no login, only this link's address. False = an unknown link.
    public async Task<bool> UnsubscribeAsync(string? token, DateTime nowUtc)
    {
        if (await FindAsync(token) is not { } s) return false;
        s.UnsubscribedAt ??= nowUtc;
        await _db.SaveChangesAsync();
        return true;
    }

    private async Task<NewsletterSubscriber?> FindAsync(string? token) =>
        token is { Length: 32 } ? await _db.NewsletterSubscribers.FirstOrDefaultAsync(s => s.Token == token) : null;

    public record Result(string? Error, string? Done = null);

    /// Sends one newsletter to every confirmed subscriber who didn't unsubscribe; a disabled customer's address (#94) is
    /// skipped. Kept in the history and the audit log when at least one mail went out.
    /// ponytail: one n8n call per subscriber, one after the other (seconds for a small list); a batch event past ~200.
    /// who = the person who pressed Send or approved the draft (#102), as the audit log names them. draftId = the
    /// Marketing agent's draft this was made from on Admin › Newsletter: it leaves Approvals once this went out.
    public async Task<Result> SendAsync(string? subject, string? text, string who, DateTime nowUtc, int? draftId = null)
    {
        subject = subject?.Trim() ?? "";
        text = text?.Trim().ReplaceLineEndings("\n") ?? "";
        if (Problem(subject, text) is { } problem) return new(problem);
        // #102: a draft decided meanwhile (approved = it went out already) isn't sent again from a page opened before
        Proposal? draft = null;
        if (draftId is { } id && (draft = await _db.Proposals.FirstOrDefaultAsync(p => p.Id == id && p.Type == Agents.MarketingAgent.SendAction))
                is not { Status: ProposalStatus.Pending })
            return new("This draft was decided in Admin › Approvals in the meantime: nothing was sent. Check the history below first.");
        if (await _db.SentNewsletters.AnyAsync(n => n.Subject == subject && n.SentAt > nowUtc - RepeatGap))
            return new("A newsletter with this subject just went out. Change the subject to send another one.");

        var to = await RecipientsAsync();
        if (to.Count == 0) return new("Nobody to send it to yet: no confirmed subscribers.");
        // saved before the first mail: a reload or a second click while it sends finds it (the RepeatGap guard)
        var newsletter = new SentNewsletter { Subject = subject, Text = text, SentAt = nowUtc, SentBy = who };
        _db.SentNewsletters.Add(newsletter);
        // the draft leaves Approvals in the same save, before any mail: approving it at the same moment can't send it twice
        // (Proposal.Status is a concurrency token: the second save fails)
        if (draft is not null)
            Approvals.Settle(_db, draft, ProposalStatus.Approved, who, "Sent from Admin › Newsletter instead (the draft edited, or as it was).");
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return new("Someone decided this draft in Admin › Approvals just now: nothing was sent. Check the history below first.");
        }
        var sent = 0;
        foreach (var s in to)
            if (await _n8n.NewsletterMailAsync(s.Email, subject, text + Footer(s.Token))) sent++;
        if (sent == 0)
        {
            _db.SentNewsletters.Remove(newsletter);   // nothing went out: no history, and the draft waits in Approvals again
            if (draft is not null)
            {
                (draft.Status, draft.DecidedBy, draft.DecidedAt, draft.Note) = (ProposalStatus.Pending, null, null, null);
                Audit.Add(_db, who, "proposal.reopened", $"proposal {draft.Id}", "Not sent from Admin › Newsletter: n8n didn't answer.");
            }
            await _db.SaveChangesAsync();
            return new("n8n isn't set up or didn't answer: nothing was sent.");
        }
        newsletter.Recipients = sent;
        var done = sent == to.Count ? $"Sent to {sent} subscriber{(sent == 1 ? "" : "s")}."
            : $"Sent to {sent} of {to.Count} subscribers: n8n didn't take the others. Check n8n before you send it again.";
        await Audit.WriteAsync(_db, who, "newsletter.send", $"newsletter {newsletter.Id}", done);
        return new(null, done);
    }

    /// #102: a newsletter as the Marketing agent drafts it (a proposal's payload); Yasmine may change it before it goes out.
    public record Draft(string Subject, string Text);

    public static Draft? ParseDraft(string? json)
    {
        try { return json is { Length: > 0 } ? JsonSerializer.Deserialize<Draft>(json) : null; }
        catch (JsonException) { return null; }
    }

    /// Null = a newsletter that can go out (the page and an approved draft check the same).
    public static string? Problem(string? subject, string? text) =>
        string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(text) ? "Write a subject and the text."
        : subject.Trim().Length > SubjectMax || text.Trim().Length > TextMax ? $"Keep the subject under {SubjectMax} and the text under {TextMax} characters."
        : null;

    /// #102: what one newsletter did: sent, and unsubscribes in the week after it (the window the report waits for).
    public record Stats(int Id, string Subject, DateTime SentAt, int Sent, int Unsubscribed);
    public static readonly TimeSpan StatsWindow = TimeSpan.FromDays(7);

    public static async Task<List<Stats>> StatsAsync(AppDbContext db, int take = 12)
    {
        var sent = await db.SentNewsletters.AsNoTracking().OrderByDescending(n => n.SentAt).Take(take).ToListAsync();
        var list = new List<Stats>();
        foreach (var n in sent)
        {
            var end = n.SentAt + StatsWindow;
            list.Add(new(n.Id, n.Subject, n.SentAt, n.Recipients,
                await db.NewsletterSubscribers.CountAsync(s => s.UnsubscribedAt >= n.SentAt && s.UnsubscribedAt < end)));
        }
        return list;
    }

    public Task<List<NewsletterSubscriber>> RecipientsAsync() => RecipientsAsync(_db);

    /// Confirmed, not unsubscribed, not a disabled customer. Static: the approval check of a draft (#102) asks it too.
    public static async Task<List<NewsletterSubscriber>> RecipientsAsync(AppDbContext _db)
    {
        var disabled = (await (from c in _db.UserClaims
                               join u in _db.Users on c.UserId equals u.Id
                               where c.ClaimType == CustomerRemoval.DisabledClaim && u.Email != null
                               select u.Email).ToListAsync()).Select(e => e!.ToLowerInvariant()).ToHashSet();
        var list = await _db.NewsletterSubscribers.AsNoTracking()
            .Where(s => s.ConfirmedAt != null && s.UnsubscribedAt == null).OrderBy(s => s.Id).ToListAsync();
        return list.Where(s => !disabled.Contains(s.Email)).ToList();
    }

    public record Counts(int Subscribed, int Waiting, int Unsubscribed);

    public async Task<Counts> CountsAsync() => new(
        await _db.NewsletterSubscribers.CountAsync(s => s.ConfirmedAt != null && s.UnsubscribedAt == null),
        await _db.NewsletterSubscribers.CountAsync(s => s.ConfirmedAt == null && s.UnsubscribedAt == null),
        await _db.NewsletterSubscribers.CountAsync(s => s.UnsubscribedAt != null));

    public Task<List<SentNewsletter>> HistoryAsync(int take = 50) =>
        _db.SentNewsletters.AsNoTracking().OrderByDescending(n => n.SentAt).Take(take).ToListAsync();

    /// #94 Erase: the address leaves the list (part of the erase's SaveChanges).
    public static async Task RemoveForAsync(AppDbContext db, string email)
    {
        var e = email.ToLowerInvariant();
        db.NewsletterSubscribers.RemoveRange(await db.NewsletterSubscribers.Where(s => s.Email == e).ToListAsync());
    }

    public string ConfirmUrl(string token) => $"{_n8n.BaseUrl}/Newsletter/Confirm?token={token}";
    public string UnsubscribeUrl(string token) => $"{_n8n.BaseUrl}/Newsletter/Unsubscribe?token={token}";

    private string ConfirmText(string token) => $"""
        Hi,

        Someone (we hope you) asked for the LoopCasts newsletter with this address. Confirm it here:
        {ConfirmUrl(token)}

        Didn't ask for it? Ignore this mail: without that click you get nothing from us.

        LoopCasts, Ghent
        """;

    private string Footer(string token) => $"""


        --
        You get this because you subscribed to the LoopCasts newsletter.
        Unsubscribe with one click: {UnsubscribeUrl(token)}
        """;
}
