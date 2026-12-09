using System.Security.Claims;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #91 (ADR 0006): agents PROPOSE, a person of the right department APPROVES, the site RUNS it with its normal
/// rules. The catalogue below is the only list of changes an agent can ask for; each action says who approves it,
/// how the site checks it (when proposed AND again when approved) and how it runs. Every step is audit-logged.
/// </summary>
public class Approvals
{
    public const int DaysValid = 7;

    /// #134: waiting longer than this for a person = late (the same day as an unanswered ticket). Late work goes up to
    /// the Admin: first in the inbox, counted on the dashboard, marked on the Office board. Nothing is mailed.
    public static readonly TimeSpan LateAfter = Tickets.Unanswered;
    public static bool IsLate(DateTime waitingSince, DateTime nowUtc) => nowUtc - waitingSince > LateAfter;

    /// Check returns the problem (null = fine). Run changes tracked entities (saved together with the proposal's new
    /// status and the audit entries, in ONE SaveChanges) and says what it did; it may read services (settings, #95)
    /// but saves nothing itself. Describe turns the target (an id) into
    /// what the approver reads, looked up when shown, so it is never a stale name the agent typed.
    /// After (optional, #94) runs only once the save succeeded, for what can't be undone or saved: an e-mail via n8n.
    public record ActionType(string Title, string Department,
        Func<AppDbContext, Proposal, Task<string?>> Check, Func<AppDbContext, Proposal, IServiceProvider, Task<string>> Run,
        Func<AppDbContext, string, Task<string>> Describe, Func<IServiceProvider, Proposal, Task>? After = null,
        Func<Proposal, IReadOnlyList<string>>? Details = null,   // #100: what the approver reads before deciding
        Func<Proposal, string?>? Preview = null,                 // #98: a text shown as it will be sent (a reply)
        Func<Proposal, string?>? EditPage = null);               // #98: where a person can change it and do it themselves

    public static readonly Dictionary<string, ActionType> Catalogue = new()
    {
        // Draft courses come from Admin › Courses or an MCP client (always draft, #84); Pieter decides when they go live
        ["course.publish"] = new("Publish a draft course", StaffService.Content, CheckPublishAsync, RunPublishAsync, CourseNameAsync),
        // #100: the Content agent's outline for a course without lessons; Pieter sees every lesson before he decides
        ["course.lessons"] = new("Add draft lessons to an empty course", StaffService.Content, CheckLessonsAsync, RunLessonsAsync,
            CourseNameAsync, Details: p => (CourseCatalogue.ParseDrafts(p.Payload) ?? [])
                .Select(d => $"{d?.Title} ({d?.Duration})").ToList()),
        // #94: Lotte decides; only Disable (it can be undone). Erase is never an agent action.
        ["customer.disable"] = new("Disable a customer", StaffService.Support, CheckDisableAsync, RunDisableAsync, CustomerNameAsync,
            AfterDisableAsync),
        // #98: the Customer service agent's (or an MCP client's) answer to a ticket; Lotte sends it, or edits it on the ticket
        ["ticket.reply"] = new("Send a reply to a ticket", StaffService.Support, CheckReplyAsync, RunReplyAsync, TicketNameAsync,
            AfterReplyAsync, Preview: p => Tickets.ParseDraft(p.Payload)?.Reply, EditPage: p => $"/Admin/Ticket?id={p.Target}"),
        // #99: the Finance agent's fix for a Stripe payment whose order stayed unpaid (Stripe's confirmation got lost).
        // Marieke approves; then the site's normal rules run once (PaymentService: invoice, access, e-mail). Never a refund.
        ["order.markpaid"] = new("Mark an order paid (Stripe has the payment)", StaffService.Finance, CheckMarkPaidAsync,
            RunMarkPaidAsync, OrderNameAsync, AfterMarkPaidAsync),
        // #95: a leaver's access everywhere; proposed by the security client (Tom), only an Admin decides
        ["staff.offboard"] = new("Offboard an employee", StaffService.Admin, StaffChanges.CheckOffboardAsync, RunOffboardAsync,
            StaffNameAsync, AfterOffboardAsync),
        // #102: the Marketing agent's monthly newsletter; Yasmine approves (or edits it on Admin › Newsletter), then #87 sends it
        [MarketingAgent.SendAction] = new("Send the newsletter", StaffService.Marketing, MarketingAgent.CheckSendAsync,
            MarketingAgent.RunSendAsync, MarketingAgent.DescribeSendAsync, MarketingAgent.AfterSendAsync,
            Details: MarketingAgent.Details, Preview: MarketingAgent.Preview, EditPage: MarketingAgent.EditPage),
        // #106: the Coder agent's board changes; Tom (IT) or an Admin approves, then the site does it on GitHub (After)
        [CoderAgent.IssueAction] = new("Create a GitHub issue", StaffService.IT, CoderAgent.CheckIssueAsync,
            CoderAgent.RunOnGitHubAsync, CoderAgent.DescribeIssueAsync, CoderAgent.AfterIssueAsync, Details: CoderAgent.IssueDetails),
        [CoderAgent.DoneAction] = new("Move a closed issue's card to Done", StaffService.IT, CoderAgent.CheckNumberAsync,
            CoderAgent.RunOnGitHubAsync, CoderAgent.DescribeNumberAsync, CoderAgent.AfterDoneAsync),
        [CoderAgent.CloseAction] = new("Close a GitHub issue (duplicate or stale)", StaffService.IT, CoderAgent.CheckNumberAsync,
            CoderAgent.RunOnGitHubAsync, CoderAgent.DescribeNumberAsync, CoderAgent.AfterCloseAsync, Details: CoderAgent.CloseDetails),
    };

    /// Created = a new proposal was made (false when the same one was already waiting).
    public record Outcome(string? Error, string? Done = null, Proposal? Proposal = null, bool Created = false);

    private readonly AppDbContext _db;
    private readonly IServiceProvider _services;

    public Approvals(AppDbContext db, IServiceProvider services) => (_db, _services) = (db, services);

    /// An agent or MCP client asks for a change. Refused when the action is unknown, there is no reason, or the site's
    /// check fails. The same pending proposal is not made twice (an agent that runs daily doesn't fill the inbox).
    public async Task<Outcome> ProposeAsync(string type, string target, string payload, string? reason, string proposedBy)
    {
        var problem = await ProblemAsync(type, target, payload, reason, proposedBy);
        var action = Catalogue.GetValueOrDefault(type);
        if (problem is not null)
        {
            await Audit.WriteAsync(_db, proposedBy, "proposal.refused", $"{type} {target}", problem);
            return new(problem);
        }

        var existing = await _db.Proposals.FirstOrDefaultAsync(p => p.Type == type && p.Target == target && p.Status == ProposalStatus.Pending);
        if (existing is not null) return new(null, "Already waiting for approval.", existing);

        var proposal = new Proposal
        {
            Type = type, Target = target, Payload = payload, Reason = reason!.Trim(), Department = action!.Department,
            ProposedBy = proposedBy, CreatedAt = DateTime.UtcNow, Status = ProposalStatus.Pending,
        };
        _db.Proposals.Add(proposal);
        Audit.Add(_db, proposedBy, "proposal.created", $"{type} {target}", AuditText(type, proposal.Reason));
        await _db.SaveChangesAsync();
        return new(null, "Waiting for approval.", proposal, Created: true);
    }

    /// Why a proposal would be refused (null = fine). Also the dry run's check (#100), so "would propose" is honest.
    public async Task<string?> ProblemAsync(string type, string target, string payload, string? reason, string proposedBy) =>
        !Catalogue.TryGetValue(type, out var action) ? $"Unknown action \"{type}\"."
        : string.IsNullOrWhiteSpace(reason) ? "Give a reason: the approver reads it."
        : target.Length > 100 || payload.Length > 4000 || reason.Length > 1000 || proposedBy.Length > 100
            ? "Too long: target 100, payload 4000, reason 1000 characters."
        : await action.Check(_db, new Proposal { Type = type, Target = target, Payload = payload });

    /// What each proposal is about, in words (Admin › Approvals shows this instead of the raw id).
    /// ponytail: one lookup per proposal (at most ~20 + pending); one query per action type if the inbox grows.
    public async Task<Dictionary<int, string>> NamesAsync(IEnumerable<Proposal> proposals)
    {
        var names = new Dictionary<int, string>();
        foreach (var p in proposals)
            names[p.Id] = Catalogue.TryGetValue(p.Type, out var a) ? await a.Describe(_db, p.Target) : p.Target;
        return names;
    }

    public static bool MayDecide(ClaimsPrincipal user, Proposal p) =>
        user.IsInRole(StaffService.Admin) || user.IsInRole(p.Department);

    /// What this person sees in Admin › Approvals: pending ones they may decide, and the latest decisions.
    public async Task<(List<Proposal> Pending, List<Proposal> Decided)> ListAsync(ClaimsPrincipal user)
    {
        await ExpireAsync();
        var admin = user.IsInRole(StaffService.Admin);
        var departments = StaffService.Roles.Where(user.IsInRole).ToList();
        var mine = _db.Proposals.AsNoTracking().Where(p => admin || departments.Contains(p.Department))
            .OrderByDescending(p => p.CreatedAt);
        var now = DateTime.UtcNow;
        var pending = (await mine.Where(p => p.Status == ProposalStatus.Pending).ToListAsync())   // newest first
            .OrderByDescending(p => IsLate(p.CreatedAt, now)).ThenBy(p => IsLate(p.CreatedAt, now) ? p.CreatedAt : default)
            .ToList();   // #134: the late ones first, the one that waits longest on top
        return (pending, await mine.Where(p => p.Status != ProposalStatus.Pending).Take(20).ToListAsync());
    }

    /// Pending for more than 7 days → Expired (nobody approves an old idea by accident).
    public async Task ExpireAsync()
    {
        var limit = DateTime.UtcNow.AddDays(-DaysValid);
        var old = await _db.Proposals.Where(p => p.Status == ProposalStatus.Pending && p.CreatedAt < limit).ToListAsync();
        foreach (var p in old)
        {
            Decide(p, ProposalStatus.Expired, "system", $"Not decided within {DaysValid} days.");
            Audit.Add(_db, "system", "proposal.expired", $"proposal {p.Id}", p.Note!);
        }
        if (old.Count == 0) return;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { _db.ChangeTracker.Clear(); }   // another request expired or decided it first
    }

    /// Approve = the site checks it again and runs it, in one save with the status change, so it runs at most once.
    public async Task<Outcome> ApproveAsync(int id, ClaimsPrincipal user)
    {
        await ExpireAsync();
        var p = await _db.Proposals.FindAsync(id);
        if (p is null || !MayDecide(user, p)) return new("This proposal is not in your inbox.");
        if (p.Status != ProposalStatus.Pending) return new($"This proposal is already {p.Status.ToString().ToLower()}.");
        // #95: a proposal about your own login (offboard you) waits for another Admin; it stays pending
        if (p.Target == user.FindFirstValue(ClaimTypes.NameIdentifier)) return new("Someone else decides a proposal about you.");
        var who = Audit.Who(user);
        var problem = !Catalogue.TryGetValue(p.Type, out var action) ? $"The site no longer has the action \"{p.Type}\"."
            : await action.Check(_db, p);

        if (problem is not null)   // the world (or the catalogue) changed since it was proposed
        {
            Decide(p, ProposalStatus.Failed, who, problem);
            Audit.Add(_db, who, "proposal.failed", $"proposal {p.Id}", problem);
            return await SaveOnceAsync(new(problem));
        }

        p.DecidedBy = who;   // #98: Run may need the approver (a ticket reply is signed with their first name)
        var done = await action!.Run(_db, p, _services);
        Decide(p, ProposalStatus.Approved, who, done);
        Audit.Add(_db, who, "proposal.approved", $"proposal {p.Id}", done);
        Audit.Add(_db, who, p.Type, p.Target, done);
        var outcome = await SaveOnceAsync(new(null, done, p));
        if (outcome.Error is null && action.After is { } after) await after(_services, p);   // only after it really ran
        return outcome;
    }

    /// #94: a reason or note about a customer may name them ("Ann Peeters asked to cancel"). The audit log is append-only,
    /// so it keeps only a pointer; the text stays on the proposal, which Erase clears.
    private static string AuditText(string type, string text) =>
        type.StartsWith("customer.") || type.StartsWith("ticket.") ? "(text on the proposal)" : text;   // #98: tickets too

    public async Task<Outcome> RejectAsync(int id, ClaimsPrincipal user, string? note)
    {
        await ExpireAsync();
        var p = await _db.Proposals.FindAsync(id);
        if (p is null || !MayDecide(user, p)) return new("This proposal is not in your inbox.");
        if (p.Status != ProposalStatus.Pending) return new($"This proposal is already {p.Status.ToString().ToLower()}.");
        note = note?.Trim() ?? "";
        if (note.Length == 0) return new("Add a short note: the agent's owner reads why.");
        if (note.Length > 500) return new("Keep the note under 500 characters.");

        var who = Audit.Who(user);
        Decide(p, ProposalStatus.Rejected, who, note);
        Audit.Add(_db, who, "proposal.rejected", $"proposal {p.Id}", AuditText(p.Type, note));
        return await SaveOnceAsync(new(null, "Rejected.", p));
    }

    /// #98: a person did it another way (answered the ticket by hand): the waiting proposal leaves the inbox with a note.
    /// Tracked only, so it is saved together with the caller's change.
    public static async Task SettleAsync(AppDbContext db, string type, string target, ProposalStatus status, string who, string note)
    {
        foreach (var p in await db.Proposals.Where(p => p.Type == type && p.Target == target && p.Status == ProposalStatus.Pending).ToListAsync())
            Settle(db, p, status, who, note);
    }

    /// #102: settles this proposal as it was read. Its save fails (DbUpdateConcurrencyException) when someone decided it
    /// in the meantime, because Status is a concurrency token.
    public static void Settle(AppDbContext db, Proposal p, ProposalStatus status, string who, string note)
    {
        Decide(p, status, who, note);
        Audit.Add(db, who, $"proposal.{status.ToString().ToLowerInvariant()}", $"proposal {p.Id}", note);
    }

    private static void Decide(Proposal p, ProposalStatus status, string who, string note) =>
        (p.Status, p.DecidedBy, p.DecidedAt, p.Note) = (status, who, DateTime.UtcNow, note);

    // Status is a concurrency token: if someone else decided in the meantime, nothing of this save is kept
    private async Task<Outcome> SaveOnceAsync(Outcome outcome)
    {
        try
        {
            await _db.SaveChangesAsync();
            return outcome;
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.ChangeTracker.Clear();
            return new("Someone else just decided this proposal. Nothing was run twice.");
        }
        catch (DbUpdateException)   // #100: e.g. someone added a lesson at the same position at the same moment
        {
            _db.ChangeTracker.Clear();
            return new("Something changed at the same moment, so nothing was run. Try again.");
        }
    }

    // ---- course.publish ----
    private static async Task<string> CourseNameAsync(AppDbContext db, string target) =>
        int.TryParse(target, out var id) && await db.Courses.FindAsync(id) is { } course ? course.Title : $"course {target} (gone)";

    private static async Task<string?> CheckPublishAsync(AppDbContext db, Proposal p)
    {
        var course = int.TryParse(p.Target, out var id) ? await db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == id) : null;
        if (course is null) return "This course doesn't exist.";
        return course.Status != "draft" ? $"\"{course.Title}\" is already {course.Status}." : CourseCatalogue.CheckGoLive(course, "live");   // #148
    }

    private static async Task<string> RunPublishAsync(AppDbContext db, Proposal p, IServiceProvider _)
    {
        var course = (await db.Courses.FindAsync(int.Parse(p.Target)))!;
        course.Status = "live";
        course.EditedInAdmin = true;   // #78: the start-up CSV import leaves it alone from now on
        return $"\"{course.Title}\" is live on Courses.";
    }

    // ---- course.lessons (#100): target = course id, payload = the lessons (JSON) ----
    private static async Task<Course?> CourseWithLessonsAsync(AppDbContext db, string target) =>
        int.TryParse(target, out var id) ? await db.Courses.Include(c => c.Videos).FirstOrDefaultAsync(c => c.Id == id) : null;

    private static async Task<string?> CheckLessonsAsync(AppDbContext db, Proposal p) =>
        await CourseWithLessonsAsync(db, p.Target) is { } course
            ? CourseCatalogue.CheckDrafts(course, CourseCatalogue.ParseDrafts(p.Payload))
            : "This course doesn't exist.";

    private static async Task<string> RunLessonsAsync(AppDbContext db, Proposal p, IServiceProvider _)
    {
        var course = (await CourseWithLessonsAsync(db, p.Target))!;
        CourseCatalogue.AddDrafts(course, CourseCatalogue.ParseDrafts(p.Payload)!);
        return $"\"{course.Title}\" has {course.Videos.Count} lessons ({course.DurationMinutes} min), marked \"being generated\" until the videos are recorded.";
    }

    // ---- ticket.reply (#98): target = the ticket id, payload = Tickets.Draft (reply + next status) ----
    private static async Task<string> TicketNameAsync(AppDbContext db, string target) =>
        int.TryParse(target, out var id) && await db.Tickets.FindAsync(id) is { } t ? $"{t.Reference} \"{t.Subject}\"" : $"ticket {target} (gone)";

    private static async Task<string?> CheckReplyAsync(AppDbContext db, Proposal p)
    {
        var t = int.TryParse(p.Target, out var id) ? await db.Tickets.FindAsync(id) : null;
        if (t is null) return "This ticket doesn't exist.";
        if (t.Status != TicketStatus.New) return $"{t.Reference} is {Tickets.Label(t.Status).ToLowerInvariant()} now: someone answered or closed it.";
        // CreatedAt is only set once proposed: on approval, a newer customer message makes this draft out of date
        if (p.CreatedAt != default && t.WaitingSince > p.CreatedAt) return "The customer wrote again after this draft: answer on the ticket page.";
        return Tickets.CheckDraft(Tickets.ParseDraft(p.Payload));
    }

    private static async Task<string> RunReplyAsync(AppDbContext db, Proposal p, IServiceProvider _)
    {
        var id = int.Parse(p.Target);
        var t = await db.Tickets.Include(t => t.Messages).FirstAsync(t => t.Id == id);
        var draft = Tickets.ParseDraft(p.Payload)!;
        Tickets.AddReply(t, await Tickets.FirstNameAsync(db, p.DecidedBy), draft.Reply, draft.Next);
        return $"Reply stored on {t.Reference}; the ticket is {Tickets.Label(draft.Next)}.";
    }

    /// The e-mail goes once the reply is saved, like a typed reply (n8n down = the customer reads it on /My).
    private static async Task AfterReplyAsync(IServiceProvider services, Proposal p)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var id = int.Parse(p.Target);
        var t = await db.Tickets.Include(t => t.Messages).FirstAsync(t => t.Id == id);
        var reply = t.Messages.Where(m => m.FromStaff).MaxBy(m => m.Id)!;
        reply.Emailed = await services.GetRequiredService<N8nNotifier>().TicketRepliedAsync(t, reply.Body);
        await db.SaveChangesAsync();
    }

    // ---- order.markpaid (#99): target = the order id ----
    private static async Task<string> OrderNameAsync(AppDbContext db, string target) =>
        int.TryParse(target, out var id) && await db.Orders.AsNoTracking().Include(o => o.Course).FirstOrDefaultAsync(o => o.Id == id) is { } o
            ? $"Order #{o.Id}, {o.ProductName}, {Finance.Money(StripeService.Total(o))}" : $"order {target} (gone)";

    private static async Task<string?> CheckMarkPaidAsync(AppDbContext db, Proposal p)
    {
        var order = int.TryParse(p.Target, out var id) ? await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id) : null;
        if (order is null) return "This order doesn't exist.";
        if (order.IsPaid) return $"Order #{order.Id} is already paid.";
        if (CustomerRemoval.IsErased(order.Email)) return "The customer was erased: refund the payment in Stripe instead.";
        return await Finance.StripeProblemAsync(db, order);   // a payment, not refunded since, of this order's amount
    }

    /// Nothing changes here: PaymentService saves the payment, invoice and account itself (one transaction), so it runs
    /// in After, once this approval is saved (only one approver gets there).
    private static Task<string> RunMarkPaidAsync(AppDbContext db, Proposal p, IServiceProvider _) =>
        Task.FromResult($"Order #{p.Target} goes to paid with the normal rules: invoice, access and e-mail.");

    /// A failure here (the order went away, a database error) is written to the audit log; the mismatch stays, so the
    /// Finance agent proposes it again.
    private static async Task AfterMarkPaidAsync(IServiceProvider services, Proposal p)
    {
        var ok = false;
        try { ok = await services.GetRequiredService<PaymentService>().MarkPaidAsync(int.Parse(p.Target)); }
        catch (Exception ex) { services.GetRequiredService<ILogger<Approvals>>().LogError(ex, "Proposal {Id}: marking the order paid failed", p.Id); }
        if (ok) return;
        var db = services.GetRequiredService<AppDbContext>();
        db.ChangeTracker.Clear();   // whatever the failed save left behind
        await Audit.WriteAsync(db, "system", "proposal.failed", $"proposal {p.Id}",
            "Approved, but the order wasn't marked paid. Check it in Admin › Orders; the Finance agent proposes it again.");
    }

    // ---- customer.disable (#94): target = the customer's login id ----
    private static async Task<string> CustomerNameAsync(AppDbContext db, string target) =>
        await db.Users.FindAsync(target) is { Email: { } email } ? email : "a customer who was erased";

    private static async Task<string?> CheckDisableAsync(AppDbContext db, Proposal p)
    {
        if (await db.Users.FindAsync(p.Target) is null) return "This customer doesn't exist.";
        if (await CustomerRemoval.IsStaffAsync(db, p.Target)) return "This is a staff login: switch its access off in Admin › People.";
        return await CustomerRemoval.IsDisabledAsync(db, p.Target) ? "This customer is already disabled." : null;
    }

    private static async Task<string> RunDisableAsync(AppDbContext db, Proposal p, IServiceProvider _) =>
        await CustomerRemoval.ApplyDisableAsync(db, (await db.Users.FindAsync(p.Target))!);

    private static async Task AfterDisableAsync(IServiceProvider services, Proposal p)
    {
        var db = services.GetRequiredService<AppDbContext>();
        if (await db.Users.FindAsync(p.Target) is { Email: { } email })
            await services.GetRequiredService<N8nNotifier>().CustomerDisabledAsync(email, await CustomerData.NameAsync(db, email));
    }

    // ---- staff.offboard (#95): target = the staff login id ----
    private static async Task<string> StaffNameAsync(AppDbContext db, string target) =>
        await db.Users.FindAsync(target) is { Email: { } email } ? email : "a login that no longer exists";

    private static async Task<string> RunOffboardAsync(AppDbContext db, Proposal p, IServiceProvider services)
    {
        var (_, summary) = await StaffChanges.ApplyOffboardAsync(db, services.GetRequiredService<IConfiguration>(),
            (await db.Users.FindAsync(p.Target))!, $"proposal {p.Id}");
        return summary;
    }

    private static async Task AfterOffboardAsync(IServiceProvider services, Proposal p)
    {
        await services.GetRequiredService<StaffChanges>().NotifyLatestAsync(p.Target);
        _ = services.GetService<AgentRunner>()?.Raise(SecurityAgent.StaffChanged);   // #143: as People does (#136)
    }
}
