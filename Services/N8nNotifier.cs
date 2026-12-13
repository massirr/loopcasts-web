using System.Text;
using System.Text.Json.Nodes;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services;

/// <summary>
/// Sends events to ONE n8n webhook (config N8n:WebhookUrl); the n8n workflow sends the e-mails (docs/n8n.md).
/// Replaces "make the invoice in Word and mail it on Friday" (handbook ch. 2).
///   invoice.created → invoice e-mail with a link to the invoice (+ set-password link for a new customer)
///   customer.disabled / customer.erased (#94) → a short confirmation to the customer; the site already did it
///   staff.offboarded / staff.onboarded (#95) → the "Staff changes" workflow (n8n users), which reports back
///   ticket.replied (#96) → the reply to the customer; agent.report (#99) → an agent's report to staff
///   newsletter.mail (#87) → a confirmation or newsletter mail, text written by the site
/// Login e-mails ("Forgot password?") are NOT sent here but by the site itself: LoginEmailSender (#27).
/// n8n down or not configured? Logged, never thrown: a payment must never fail because an e-mail could not be sent.
/// </summary>
public class N8nNotifier
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<N8nNotifier> _logger;

    public N8nNotifier(HttpClient http, IConfiguration config, ILogger<N8nNotifier> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
    }

    // Public address of the site, for links in e-mails (no HttpContext in a webhook or background job)
    public string BaseUrl => (_config["App:BaseUrl"] is { Length: > 0 } url ? url : "http://localhost:5180").TrimEnd('/');

    public Task<bool> InvoiceCreatedAsync(Invoice invoice, string email, string? passwordSetupCode) => SendAsync(new JsonObject
    {
        ["event"] = "invoice.created",
        ["to"] = email,
        ["name"] = invoice.BillingName,
        ["invoiceNumber"] = invoice.Number,
        ["description"] = invoice.Description,
        ["total"] = invoice.Total,
        ["invoiceUrl"] = $"{BaseUrl}/Invoice?number={Uri.EscapeDataString(invoice.Number)}",
        ["setPasswordUrl"] = passwordSetupCode is null ? null
            : $"{BaseUrl}/Identity/Account/ResetPassword?code={passwordSetupCode}",
    });

    /// #94: the customer's access was stopped (it can be switched on again: they reply to support).
    public Task CustomerDisabledAsync(string email, string name) => SendAsync(new JsonObject
    {
        ["event"] = "customer.disabled", ["to"] = email, ["name"] = name,
    });

    /// #94: their personal data was erased on request; invoices are kept as the law asks.
    public Task CustomerErasedAsync(string email, string name) => SendAsync(new JsonObject
    {
        ["event"] = "customer.erased", ["to"] = email, ["name"] = name,
    });

    /// #96: Support answered a ticket. Plain text; replies to the e-mail don't reach us (no inbound mail), so the mail
    /// points to /My or the contact page. False = n8n not reached (the reply is still on /My).
    /// #190: "from" = who wrote it ("Support agent (AI)" or a person's first name): the mail signs with it, so a customer
    /// always sees when an AI answered.
    public Task<bool> TicketRepliedAsync(Ticket ticket, TicketMessage reply) => SendAsync(new JsonObject
    {
        ["event"] = "ticket.replied", ["to"] = ticket.Email, ["name"] = ticket.Name, ["reference"] = ticket.Reference,
        ["subject"] = ticket.Subject, ["message"] = reply.Body, ["from"] = reply.Author,
        ["myUrl"] = $"{BaseUrl}/My#tickets", ["contactUrl"] = $"{BaseUrl}/Contact",
    });

    /// #95: an employee left or joined; the "Staff changes" workflow removes or invites their n8n user and reports each
    /// step back to /api/automation/staff-changes/{id}/steps. False = n8n not configured or not answering.
    public Task<bool> StaffChangedAsync(StaffChange change) => SendAsync(new JsonObject
    {
        ["event"] = change.Kind == StaffChange.Offboard ? "staff.offboarded" : "staff.onboarded",
        ["id"] = change.Id, ["email"] = change.Email, ["name"] = change.Name,
        ["site"] = _config["App:BaseUrl"],   // #143: one n8n serves the laptop and the live site; it reports back here
    });

    /// #99: an agent's report to staff (the Monday finance summary): plain text, nothing to approve.
    public Task<bool> AgentReportAsync(IReadOnlyList<string> to, string subject, string text) => SendAsync(new JsonObject
    {
        ["event"] = "agent.report", ["to"] = string.Join(", ", to), ["subject"] = subject, ["text"] = text,
    });

    /// #87: one newsletter mail (the confirmation, or a newsletter with its unsubscribe link). Plain text, written by the
    /// site (Newsletter.cs); n8n only sends it. False = n8n not reached.
    public Task<bool> NewsletterMailAsync(string to, string subject, string text) => SendAsync(new JsonObject
    {
        ["event"] = "newsletter.mail", ["to"] = to, ["subject"] = subject, ["text"] = text,
    });

    /// True = n8n accepted the event.
    private async Task<bool> SendAsync(JsonObject body)
    {
        if (_config["N8n:WebhookUrl"] is not { Length: > 0 } url) return false;   // not configured (e.g. in class demo)

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                // A plain string body (with Content-Length) instead of JsonContent (chunked): works with every receiver
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (_config["N8n:Secret"] is { Length: > 0 } secret)
                request.Headers.Add("X-LoopCasts-Secret", secret);   // n8n webhook "Header Auth" checks this
            using var response = await _http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return true;
        }
        catch (Exception ex)   // HttpRequestException, timeout, ...
        {
            // the event name only: a customer's e-mail doesn't belong in the server log (#94)
            _logger.LogWarning("n8n event {Event} could not be sent ({Error})", body["event"], ex.GetType().Name);
            return false;
        }
    }
}
