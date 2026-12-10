using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;
using LoopCastsWeb.Services.Agents;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services;

/// <summary>
/// #147 (ADR 0007): an Admin lets made-up customers order, come back, ask questions (some angry) and log in, at a
/// chosen pace for a set time, so the agents and Admin › Office move in a demo without clicking. Off by default, in
/// memory (a restart stops it), stops by itself. What it makes is marked by the address (`@simulated.invalid`) and its
/// invoices by their own sequence (`SIM-2026-0001`); Remove deletes all of it in one transaction.
/// Like a DispatcherTimer in WPF, but on the server: a BackgroundService that looks every few seconds whether a step is due.
/// </summary>
public class Simulation(IServiceScopeFactory scopes, ILogger<Simulation> logger) : BackgroundService
{
    public const string Domain = "simulated.invalid";   // .invalid is reserved: it can never receive mail
    public const string At = "@" + Domain;
    public const string InvoicePrefix = "SIM-";

    public static bool IsSimulated(string? email) => email?.Trim().EndsWith(At, StringComparison.OrdinalIgnoreCase) == true;

    /// Money views (Finance, Dashboard income and members, Invoices totals) count only real customers.
    public static IQueryable<Invoice> Real(IQueryable<Invoice> q) => q.Where(i => !i.Number.StartsWith(InvoicePrefix));
    public static IQueryable<Order> Real(IQueryable<Order> q) => q.Where(o => !o.Email.EndsWith(At));
    public static IQueryable<Account> Real(IQueryable<Account> q) => q.Where(a => !a.Email.EndsWith(At));

    /// The site's own SMTP (Mailtrap on live, 50 a month) never mails a simulated address; only local Mailpit
    /// (a local host and no login, see LoginEmailSender.Client) may.
    public static bool IsMailpit(IConfiguration config) =>
        config["Smtp:Host"] is "localhost" or "127.0.0.1" or "mailpit" && string.IsNullOrEmpty(config["Smtp:User"]);

    // ---- the run: in memory, one at a time ----------------------------------------------------------------------------

    public enum Pace { Calm, Lively, Busy }
    public static TimeSpan Every(Pace p) => p switch
    {
        Pace.Calm => TimeSpan.FromSeconds(60), Pace.Lively => TimeSpan.FromSeconds(20), _ => TimeSpan.FromSeconds(8),
    };
    public static readonly int[] Minutes = [5, 10, 15, 30];   // max 30: F1 has 60 CPU minutes a day
    public const int RecentMax = 12;

    public record Run(Pace Pace, DateTime StartedAt, DateTime Until, string By, int Steps);
    public enum Tick { Idle, Due, Ended }

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);   // a step and Remove never run at the same time
    private Run? _run;
    private DateTime _next;
    private readonly List<string> _recent = [];

    public Run? Current { get { lock (_lock) return _run; } }
    public List<string> Recent { get { lock (_lock) return [.. _recent]; } }

    /// Null = started; otherwise what to fix. The page audits it.
    public string? Start(Pace pace, int minutes, string by, DateTime nowUtc)
    {
        if (!Enum.IsDefined(pace)) return "Choose a pace.";
        if (!Minutes.Contains(minutes)) return $"Choose {string.Join(", ", Minutes)} minutes.";
        lock (_lock)
        {
            if (_run is not null) return "A simulation is already running. Stop it first.";
            (_run, _next) = (new(pace, nowUtc, nowUtc.AddMinutes(minutes), by, 0), nowUtc);
            _recent.Clear();
            return null;
        }
    }

    /// True when one was running.
    public bool Stop()
    {
        lock (_lock)
        {
            var was = _run is not null;
            _run = null;
            return was;
        }
    }

    /// Ended once when the time is up (then Idle again); Due when the next step should run.
    public Tick Next(DateTime nowUtc)
    {
        lock (_lock)
        {
            if (_run is null) return Tick.Idle;
            if (nowUtc >= _run.Until) { _run = null; return Tick.Ended; }
            if (nowUtc < _next) return Tick.Idle;
            _next = nowUtc + Every(_run.Pace);
            _run = _run with { Steps = _run.Steps + 1 };
            return Tick.Due;
        }
    }

    private void Note(string line, DateTime nowUtc)
    {
        lock (_lock)
        {
            _recent.Insert(0, $"{TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Dashboard.Brussels):HH:mm:ss} {line}");
            if (_recent.Count > RecentMax) _recent.RemoveAt(RecentMax);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));   // ponytail: an idle check every 2 s costs nothing
        var rnd = new Random();
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var now = DateTime.UtcNow;
            var tick = Next(now);
            if (tick == Tick.Idle) continue;
            try
            {
                using var scope = scopes.CreateScope();
                var sp = scope.ServiceProvider;
                if (tick == Tick.Ended)
                {
                    await Audit.WriteAsync(sp.GetRequiredService<AppDbContext>(), "system", "simulation.stopped", "", "Time is up.");
                    Note("Time is up: the simulation stopped.", now);
                    continue;
                }
                if (await StepOnceAsync(sp, rnd, now, stoppingToken) is not { } step) continue;
                Note(step.Line, now);
                if (step.Ticket) _ = sp.GetRequiredService<AgentRunner>().Raise(CustomerServiceAgent.Event);   // like the contact form
            }
            catch (Exception ex) when (ex is not OperationCanceledException)   // one failed step (busy database) never stops the site or the run
            {
                logger.LogWarning(ex, "A simulation step failed");
            }
        }
    }

    /// One step behind the gate; null = Stop or Remove came first, so nothing is made after Remove listed what to delete.
    public async Task<Step?> StepOnceAsync(IServiceProvider sp, Random rnd, DateTime nowUtc, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return Current is null ? null : await StepAsync(sp, rnd, nowUtc); }
        finally { _gate.Release(); }
    }

    // ---- one step: what a visitor does ----------------------------------------------------------------------------------

    public record Step(string Line, bool Ticket = false);
    private record Person(string Name, string Email);

    private static readonly string[] First = ["Anouk", "Bram", "Chloé", "Dries", "Elif", "Femke", "Gilles", "Hanne", "Ilias",
        "Jana", "Kobe", "Lina", "Milan", "Nora", "Omar", "Paulien", "Quinten", "Roos", "Sam", "Tess", "Ward", "Yara", "Zoë"];
    private static readonly string[] Last = ["Peeters", "Maes", "Jacobs", "Mertens", "Willems", "Claes", "Goossens", "Wouters",
        "De Vos", "Hermans", "Aerts", "Lambert", "Dubois", "Martin"];
    private static readonly string[] Countries = ["BE", "BE", "BE", "BE", "NL", "NL", "FR", "DE"];
    private static readonly (string Subject, string Message)[] Questions =
    [
        ("Invoice for my order", "Hi, could you send me the invoice for my last payment? I need it for my accountant. Thanks!"),
        ("Can't log in", "Hello, I can't log in to my account since this morning. The password doesn't seem to work."),
        ("Which course for n8n?", "Hi, is there a course about error handling in n8n workflows? Which one should I take?"),
        ("Wrong plan", "I ordered the monthly plan by mistake, I wanted the yearly one. Can I get a refund for the month?"),
    ];
    private static readonly (string Subject, string Message)[] Angry =
    [
        ("Still no access!!", "This is ridiculous. I paid three days ago and I still can't open a single course. Unacceptable."),
        ("Worst service ever", "Terrible. I wrote twice and nobody answers. I want my money back."),
    ];

    /// One visitor: 35 % a new customer orders, 15 % a member comes back for more, 30 % a question (a third of them
    /// angry), 20 % a member logs in. Through the site's own services, so the agents and the Office react as for real.
    public static async Task<Step> StepAsync(IServiceProvider sp, Random rnd, DateTime nowUtc)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var roll = rnd.Next(100);
        var members = (await db.Orders.AsNoTracking().Where(o => o.IsPaid && o.Email.EndsWith(At))
                .Select(o => new { o.Name, o.Email }).ToListAsync())
            .Select(o => new Person(o.Name, o.Email)).DistinctBy(p => p.Email.ToLowerInvariant()).ToList();
        Person? Member() => members.Count == 0 ? null : members[rnd.Next(members.Count)];

        if (roll >= 35 && roll < 50 && Member() is { } back) return await OrderAsync(sp, rnd, back, nowUtc, returning: true);
        if (roll >= 50 && roll < 80)
        {
            var who = rnd.Next(2) == 0 ? Member() ?? NewPerson(rnd) : NewPerson(rnd);
            var angry = rnd.Next(3) == 0;
            var (subject, message) = angry ? Angry[rnd.Next(Angry.Length)] : Questions[rnd.Next(Questions.Length)];
            var ticket = await sp.GetRequiredService<Tickets>().OpenAsync(who.Name, who.Email, subject, message, Ticket.Form);
            return new($"{who.Name} asked \"{subject}\" ({ticket.Reference}{(angry ? ", angry" : "")}).", Ticket: true);
        }
        if (roll >= 80 && Member() is { } member)
        {
            var users = sp.GetRequiredService<UserManager<IdentityUser>>();
            if (await users.FindByEmailAsync(member.Email) is { } user)
            {
                await MemberService.SetClaimAsync(users, user, StaffService.LastLoginClaim, nowUtc.ToString("O"));
                return new($"{member.Name} logged in.");
            }
        }
        return await OrderAsync(sp, rnd, NewPerson(rnd), nowUtc, returning: false);
    }

    private static Person NewPerson(Random rnd)
    {
        var (first, last) = (First[rnd.Next(First.Length)], Last[rnd.Next(Last.Length)]);
        return new($"{first} {last}", $"{Plain(first)}.{Plain(last)}.{rnd.Next(1000, 10000)}{At}");
    }

    // "Zoë De Vos" → "zoe", "devos": an address without accents or spaces
    private static string Plain(string s) => new(s.Normalize(NormalizationForm.FormD).ToLowerInvariant()
        .Where(c => char.IsAsciiLetter(c)).ToArray());

    /// An order like the Order page makes (price from Plans, never from outside), paid with the test payment of /Pay
    /// (PaymentService: invoice, account, login, mail via n8n), except one in ten that stays unpaid. #163: half the new
    /// customers also take the newsletter, so the course flow's newsletter has someone to go to (the VM's Mailpit).
    private static async Task<Step> OrderAsync(IServiceProvider sp, Random rnd, Person who, DateTime nowUtc, bool returning)
    {
        var order = await NewOrderAsync(sp, rnd, who, nowUtc);
        var what = $"{(returning ? "came back and " : "")}ordered {order.ProductName} ({Finance.Money(order.Price)})";
        if (!returning && rnd.Next(2) == 0 && await SubscribeAsync(sp.GetRequiredService<AppDbContext>(), who.Email, nowUtc))
            what += ", took the newsletter";
        if (rnd.Next(10) == 0) return new($"{who.Name} {what}, not paid yet.");
        await sp.GetRequiredService<PaymentService>().MarkPaidAsync(order.Id);
        return new($"{who.Name} {what}, paid with the test payment.");
    }

    /// Confirmed at once: a made-up person can't click the confirmation mail. False = on the list already.
    private static async Task<bool> SubscribeAsync(AppDbContext db, string email, DateTime nowUtc)
    {
        if (await db.NewsletterSubscribers.AnyAsync(s => s.Email == email)) return false;
        db.NewsletterSubscribers.Add(new() { Email = email, Token = RandomNumberGenerator.GetHexString(32, lowercase: true),
            SubscribedAt = nowUtc, ConfirmedAt = nowUtc });
        await db.SaveChangesAsync();
        return true;
    }

    private static async Task<Order> NewOrderAsync(IServiceProvider sp, Random rnd, Person who, DateTime nowUtc)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var roll = rnd.Next(10);
        var plan = Plans.Find(roll < 4 ? "monthly" : roll < 7 ? "yearly" : roll < 9 ? "single" : "team")!;
        Course? course = null;
        if (plan.Code == "single")
        {
            var live = await db.Courses.AsNoTracking().Where(c => c.Status == "live").Select(c => c.Id).ToListAsync();
            course = live.Count == 0 ? null : await db.Courses.FindAsync(live[rnd.Next(live.Count)]);
            if (course is null) plan = Plans.Find("monthly")!;
        }
        var team = plan.CompanyOnly;
        var last = who.Name.Split(' ', 2) is [_, var l] ? l : who.Name;
        var order = new Order
        {
            Name = who.Name, Email = who.Email, Country = team ? "BE" : Countries[rnd.Next(Countries.Length)],
            IsCompany = team, Company = team ? $"{last} Automation BV" : null, Address = team ? "Veldstraat 1, 9000 Gent" : null,
            PlanCode = plan.Code, CourseId = course?.Id, Course = course,
            Price = course is null ? plan.Price : Plans.SingleCoursePrice(course.Level),
            CreatedAt = nowUtc, AccessKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    /// #163: the refund flow in one click. A made-up customer orders, pays with the test payment and asks for the money
    /// back; the agents do the rest (triage, Finance, Marieke, Support). No Stripe payment, so an approved refund is
    /// marked and the access ends; nothing goes back at Stripe. Behind the gate, like a step: never after Remove.
    public async Task<Step> RefundCustomerAsync(IServiceProvider sp, DateTime nowUtc)
    {
        await _gate.WaitAsync();
        try
        {
            var rnd = new Random();
            var who = NewPerson(rnd);
            var order = await NewOrderAsync(sp, rnd, who, nowUtc);
            await sp.GetRequiredService<PaymentService>().MarkPaidAsync(order.Id);
            var ticket = await sp.GetRequiredService<Tickets>().OpenAsync(who.Name, who.Email, "Money back, please",
                $"Hi, I paid for {order.ProductName} today, but it isn't what I need. I want my money back, please.", Ticket.Form);
            var step = new Step($"{who.Name} paid for {order.ProductName} and asks for the money back ({ticket.Reference}).", Ticket: true);
            Note(step.Line, nowUtc);
            return step;
        }
        finally { _gate.Release(); }
    }

    // ---- what is there, and Remove ----------------------------------------------------------------------------------------

    public record Counts(int Orders, int Invoices, int Tickets, int Logins, int Subscribers = 0)
    {
        public bool Any => Orders + Invoices + Tickets + Logins + Subscribers > 0;
    }

    public static async Task<Counts> CountAsync(AppDbContext db) => new(
        await db.Orders.CountAsync(o => o.Email.EndsWith(At)),
        await db.Invoices.CountAsync(i => i.Number.StartsWith(InvoicePrefix)),
        await db.Tickets.CountAsync(t => t.Email.EndsWith(At)),
        await db.Users.CountAsync(u => u.Email!.EndsWith(At)),
        await db.NewsletterSubscribers.CountAsync(s => s.Email.EndsWith(At)));

    /// Remove for the page: stops the run and waits for a step that is still busy, so nothing is made after the list.
    /// Item1 = it was running.
    public async Task<(bool Stopped, Counts Removed)> StopAndRemoveAsync(AppDbContext db, UserManager<IdentityUser> users)
    {
        var stopped = Stop();
        await _gate.WaitAsync();
        try { return (stopped, await RemoveAsync(db, users)); }
        finally { _gate.Release(); }
    }

    /// Everything simulated, and only that, in one transaction: either all of it goes or nothing. The proposals and cases
    /// about it go too (they would point at nothing); the audit log keeps its lines (append-only).
    public static async Task<Counts> RemoveAsync(AppDbContext db, UserManager<IdentityUser> users)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var orders = await db.Orders.Where(o => o.Email.EndsWith(At)).Select(o => o.Id).ToListAsync();
        var tickets = await db.Tickets.Where(t => t.Email.EndsWith(At)).Select(t => t.Id).ToListAsync();
        var logins = await db.Users.Where(u => u.Email!.EndsWith(At)).ToListAsync();
        var (orderKeys, ticketKeys, userKeys) = (orders.Select(Key).ToList(), tickets.Select(Key).ToList(), logins.Select(u => u.Id).ToList());
        // #159: their cases on the work board (and the requests to Marieke on them) go too
        var abouts = tickets.Select(id => $"ticket {id}").Concat(orders.Select(id => $"order.markpaid {id}")).ToList();
        var cases = await db.Cases.Where(c => abouts.Contains(c.About)).Select(c => c.Id).ToListAsync();
        await db.Proposals.Where(p => ((p.Type == "ticket.reply" || p.Type == Approvals.HeldReply) && ticketKeys.Contains(p.Target))
            || ((p.Type == "order.markpaid" || p.Type == "order.refund") && orderKeys.Contains(p.Target))
            || (p.Type == "customer.disable" && userKeys.Contains(p.Target))
            || (p.CaseId != null && cases.Contains(p.CaseId.Value))).ExecuteDeleteAsync();
        await db.CaseEvents.Where(e => cases.Contains(e.CaseId)).ExecuteDeleteAsync();
        await db.Cases.Where(c => cases.Contains(c.Id)).ExecuteDeleteAsync();
        var invoices = await db.Invoices.Where(i => orders.Contains(i.OrderId) || i.Number.StartsWith(InvoicePrefix)).ExecuteDeleteAsync();
        await db.Accounts.Where(a => a.Email.EndsWith(At) || (a.OrderId != null && orders.Contains(a.OrderId.Value))).ExecuteDeleteAsync();
        await db.Set<TicketMessage>().Where(m => tickets.Contains(m.TicketId)).ExecuteDeleteAsync();
        await db.Tickets.Where(t => tickets.Contains(t.Id)).ExecuteDeleteAsync();
        await db.Orders.Where(o => orders.Contains(o.Id)).ExecuteDeleteAsync();
        var subscribers = await db.NewsletterSubscribers.Where(s => s.Email.EndsWith(At)).ExecuteDeleteAsync();   // #163
        foreach (var user in logins)   // through Identity: its claims and roles go with it
            if (await users.DeleteAsync(user) is { Succeeded: false } r)
                throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => e.Description)));
        await tx.CommitAsync();
        return new(orders.Count, invoices, tickets.Count, logins.Count, subscribers);
    }

    private static string Key(int id) => id.ToString(CultureInfo.InvariantCulture);

    public static string Words(Counts c) =>
        $"{c.Orders} order(s), {c.Invoices} invoice(s), {c.Tickets} ticket(s), {c.Logins} login(s), {c.Subscribers} subscriber(s)";
}
