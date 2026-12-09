using System.Text.Json;
using System.Text.RegularExpressions;
using LoopCastsWeb.Models;
using Microsoft.EntityFrameworkCore;

namespace LoopCastsWeb.Services.Agents;

/// <summary>
/// #98: Lotte's agent. When a ticket becomes New (the contact form, the chat's "Ask a person", a customer's answer on
/// /My) it reads the question and drafts a reply from our public info and the customer's own plans and invoices.
/// The draft is a proposal (`ticket.reply`): Lotte sends it, edits it on the ticket page, or rejects it. It never
/// promises a refund (Finance decides) and leaves unclear or angry tickets to a person. Rules in code (Assess), no AI
/// deciding; the AI polish (optional) only rewrites our own draft text, never the customer's words.
/// </summary>
public static class CustomerServiceAgent
{
    public const string Event = "TicketNew";

    public static readonly AgentDef Definition = new(
        Key: "customer-service",
        Name: "Customer service agent",
        Department: StaffService.Support,
        Owner: "Lotte Janssens",
        Instructions: "Read every new ticket and draft a short, friendly and factual answer for Lotte from our public "
            + "information and the customer's own plans and invoices. Never promise a refund: Finance decides. "
            + "When the question is unclear or the customer is angry, leave it to a person.",
        Trigger: new(DailyAt: new TimeOnly(8, 30), OnEvents: [Event]),   // the daily run catches what an event missed
        Actions: ["ticket.reply"],
        Run: RunAsync);

    /// Any category: a refund question is acknowledged, never promised (Finance decides, #99).
    public const string RefundLine = " About the refund: our finance team looks at every refund request personally and comes back to you.";

    public const int PerRun = 10;   // ponytail: a few tickets a day; with the AI polish on, each draft is one call

    public enum Confidence { Low, Medium, High }

    /// What the rules make of a ticket. NeedsPerson = no draft, and why (shown on the ticket).
    public record Assessment(string Category, Confidence Confidence, bool Angry, bool Refund)
    {
        public string? NeedsPerson => Angry ? "the tone is angry" : Confidence == Confidence.Low ? "the question isn't clear enough" : null;

        public string Words => $"{char.ToUpper(Category[0])}{Category[1..]} question, {Confidence.ToString().ToLower()} confidence"
            + (Refund ? "; asks for a refund: no promise, Finance decides" : "");
    }

    // Words that point at a topic (English, Dutch, French: the customers are Belgian). Matched at the start of a word.
    private static readonly Dictionary<string, string[]> Topics = new()
    {
        ["billing"] = ["invoice", "factu", "bill", "receipt", "vat", "btw", "payment", "paid", "charge", "refund",
            "money back", "price", "credit note", "betal", "terugbetal", "geld terug", "rembours"],
        ["access"] = ["log in", "login", "log on", "sign in", "password", "wachtwoord", "access", "can't open", "cannot open",
            "locked", "account", "expired", "subscription", "abonnement", "inlog", "toegang", "mot de passe", "connexion"],
        ["content"] = ["course", "lesson", "video", "cursus", "les ", "chapter", "certificate", "workflow", "n8n", "zapier",
            "module", "cours "],
    };
    private static readonly string[] AngryWords = ["ridiculous", "unacceptable", "scam", "fraud", "furious", "angry",
        "disgusting", "terrible", "worst", "lawyer", "rip-off", "ripoff", "belachelijk", "schandalig", "oplichting",
        "boos", "arnaque", "inadmissible"];
    private static readonly string[] RefundWords = ["refund", "money back", "geld terug", "terugbetal", "rembours", "chargeback"];

    private static bool Has(string text, string word) => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}");

    /// The subject and the customer's latest message (what is still unanswered) decide.
    public static Assessment Assess(Ticket ticket) => Assess(Question(ticket));

    private static string Question(Ticket t) => $"{t.Subject}\n{t.Messages.Where(m => !m.FromStaff).OrderBy(m => m.At).LastOrDefault()?.Body}";

    public static Assessment Assess(string text)
    {
        var lower = text.ToLowerInvariant();
        var hits = Topics.ToDictionary(t => t.Key, t => t.Value.Count(w => Has(lower, w)))
            .OrderByDescending(h => h.Value).ToList();
        var (best, second) = (hits[0].Value, hits[1].Value);
        // a clear lead of 2+ words = high; ahead by one = medium; nothing or a tie (billing AND access?) = a person reads it
        var confidence = best - second >= 2 ? Confidence.High : best > second ? Confidence.Medium : Confidence.Low;

        var letters = text.Where(char.IsLetter).ToList();
        var shouting = letters.Count >= 12 && letters.Count(char.IsUpper) >= letters.Count * 0.6;
        var angry = shouting || text.Contains("!!") || AngryWords.Any(w => Has(lower, w));
        return new(best == 0 ? "other" : hits[0].Key, confidence, angry, RefundWords.Any(w => Has(lower, w)));
    }

    private static async Task RunAsync(AgentContext ctx)
    {
        var tickets = await ctx.Db.Tickets.AsNoTracking().Include(t => t.Messages)
            .Where(t => t.Status == TicketStatus.New).OrderBy(t => t.WaitingSince).ToListAsync();
        var drafts = await ctx.Db.Proposals.AsNoTracking().Where(p => p.Type == "ticket.reply")
            .Select(p => new { p.Target, p.CreatedAt }).ToListAsync();
        // one draft per customer message: not again after Lotte decided, only when the customer wrote again
        var todo = tickets.Where(t => !drafts.Any(p => p.Target == t.Id.ToString() && p.CreatedAt >= t.WaitingSince)).ToList();

        foreach (var ticket in todo.Take(PerRun))
        {
            ctx.Handled++;
            var a = Assess(ticket);
            if (a.NeedsPerson is { } why)
            {
                ctx.Log($"{ticket.Reference}: needs a person, {why}{(a.Refund ? "; asks for a refund (Finance)" : "")}.");
                continue;
            }
            var (body, facts, next) = await DraftAsync(ctx, ticket, a);
            // the polish never writes about refunds: with a refund question the template stays as it is (it promises
            // nothing), and a polished text that brings up a refund by itself falls back to the template
            var reply = a.Refund ? body + RefundLine : Simulation.IsSimulated(ticket.Email) ? body : await ctx.TextAsync(body, 1500);   // #147: no AI call for a made-up ticket
            if (!a.Refund && RefundWords.Any(w => Has(reply.ToLowerInvariant(), w))) reply = body;
            await ctx.ProposeAsync("ticket.reply", ticket.Id.ToString(), JsonSerializer.Serialize(new Tickets.Draft(reply, next)),
                $"{a.Words}. {facts}Then the ticket is {Tickets.Label(next)}.");
        }
        if (todo.Count > PerRun) ctx.Log($"{todo.Count - PerRun} more ticket(s) wait for the next run.");
        if (tickets.Count == 0) ctx.Log("No new tickets.");
    }

    /// The template reply for the category, with the customer's own facts (looked up by the ticket's e-mail address,
    /// like the ticket page does). No names or e-mail addresses in it: the reply mail starts with "Hi {name}," itself.
    private static async Task<(string Body, string Facts, TicketStatus Next)> DraftAsync(AgentContext ctx, Ticket t, Assessment a)
    {
        const string otherAddress = "If you ordered with another e-mail address, tell us which one and we'll look it up.";
        var today = DateOnly.FromDateTime(ctx.NowUtc);
        switch (a.Category)
        {
            case "billing":
            {
                var invoice = (await CustomerData.InvoicesAsync(ctx.Db, t.Email)).FirstOrDefault();
                if (invoice is null)
                    return ($"Thanks for your message about billing. We can't find an invoice for the e-mail address you wrote from. {otherAddress}",
                        "No invoice found for this address. ", TicketStatus.Waiting);
                return ($"Thanks for your message about billing. Your latest invoice is {invoice.Number} from "
                    + $"{invoice.IssuedOn:dd/MM/yyyy} (€{invoice.Total:0.00}). You can open and print all your invoices on "
                    + $"your My courses page.", $"Names invoice {invoice.Number}. ", TicketStatus.Answered);
            }
            case "access":
            {
                var plans = await CustomerData.SubscriptionsAsync(ctx.Db, t.Email);
                var active = plans.FirstOrDefault(s => s.IsActiveOn(today));
                var login = "Log in with this e-mail address; if you forgot your password, choose \"Forgot password\" on the "
                    + "login page and you get a link by e-mail.";
                if (active is not null)
                {
                    var until = active.Account.EndsOn is { } end ? $"until {end:dd/MM/yyyy}" : "for life";
                    return ($"Thanks for your message. Your {active.PlanName} plan is active {until}, so your courses are open "
                        + $"for you. {login} Your lessons are on your My courses page.", $"Plan: {active.PlanName}, active {until}. ",
                        TicketStatus.Answered);
                }
                if (plans.OrderByDescending(s => s.Account.EndsOn).FirstOrDefault() is { } ended)
                    return ($"Thanks for your message. Your {ended.PlanName} plan ended on {ended.Account.EndsOn:dd/MM/yyyy}, "
                        + "which is why the lessons don't open any more. You can start a new plan on our Pricing page.",
                        $"Plan: {ended.PlanName}, ended {ended.Account.EndsOn:dd/MM/yyyy}. ", TicketStatus.Answered);
                return ($"Thanks for your message. We can't find a plan for the e-mail address you wrote from. {otherAddress}",
                    "No plan found for this address. ", TicketStatus.Waiting);
            }
            default:   // content
            {
                var text = Question(t).ToLowerInvariant();
                var titles = await ctx.Db.Courses.AsNoTracking().Where(c => c.Status == "live").Select(c => c.Title).ToListAsync();
                var course = titles.Where(c => c.Length >= 4 && text.Contains(c.ToLowerInvariant())).MaxBy(c => c.Length);
                var about = course is null ? "" : $"\"{course}\" is in our catalogue. ";
                return ($"Thanks for your question. {about}You find all our courses on the Courses page, and the lessons of "
                    + "your plan open from your My courses page. Tell us if something there doesn't work as you expect.",
                    course is null ? "" : $"About \"{course}\". ", TicketStatus.Answered);
            }
        }
    }
}
