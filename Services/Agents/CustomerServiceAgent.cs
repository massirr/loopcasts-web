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
}
