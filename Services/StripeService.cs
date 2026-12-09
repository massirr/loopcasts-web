using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LoopCastsWeb.Data;
using LoopCastsWeb.Models;

namespace LoopCastsWeb.Services;

/// <summary>
/// Real payments via Stripe Checkout (test mode with an sk_test_ key). Replaces "check the bank account and mark paid
/// by hand". Replaced Mollie (#53, ADR 0003). Two calls to the Stripe REST API (https://docs.stripe.com/api/checkout/sessions):
///   CreateCheckoutAsync: POST /v1/checkout/sessions → Stripe's checkout URL for the customer
///   SyncAsync:           GET  /v1/checkout/sessions/{id} → if paid, PaymentService.MarkPaidAsync
/// The webhook body is NEVER trusted: we only take the session id from it and ask Stripe ourselves.
/// No key configured (Stripe:SecretKey in user-secrets) → Enabled is false and /Pay uses the mock checkout.
/// </summary>
public class StripeService
{
    private readonly HttpClient _http;
    private readonly AppDbContext _db;
    private readonly PaymentService _payments;
    private readonly ILogger<StripeService> _logger;

    public StripeService(HttpClient http, AppDbContext db, PaymentService payments, ILogger<StripeService> logger)
    {
        _http = http;
        _db = db;
        _payments = payments;
        _logger = logger;
    }

    public bool Enabled => _http.DefaultRequestHeaders.Authorization is not null;

    /// What the customer pays: price incl. VAT, the same calculation as the invoice.
    /// #94 (GDPR erase): deletes the Stripe Customer objects with this e-mail. Checkout in payment mode usually makes
    /// none; the payments themselves stay at Stripe (they must keep them). Returns how many were deleted, null = Stripe
    /// off or the call failed (the erase still happens; staff delete it in the Stripe dashboard).
    public async Task<int?> DeleteCustomersAsync(string email)
    {
        if (!Enabled) return null;
        try
        {
            using var list = await _http.GetAsync($"customers?email={Uri.EscapeDataString(email)}&limit=100");
            list.EnsureSuccessStatusCode();
            var ids = JsonNode.Parse(await list.Content.ReadAsStringAsync())!["data"]!.AsArray()
                .Select(c => (string?)c?["id"]).OfType<string>().Where(id => id.StartsWith("cus_")).ToList();
            foreach (var id in ids)
                (await _http.DeleteAsync($"customers/{id}")).EnsureSuccessStatusCode();
            return ids.Count;
        }
        catch (Exception ex)   // never the e-mail in the log
        {
            _logger.LogWarning("Stripe customer delete failed ({Error})", ex.GetType().Name);
            return null;
        }
    }

    /// #97: paid Checkout sessions and succeeded refunds created since a moment (null = all), for the finance sync.
    /// Only sessions that return to `site` (host:port): one Stripe test account serves the laptop and the live site,
    /// and each database checks only its own. Null = Stripe off, a call failed, or more than 50 pages (5000 items):
    /// Stripe lists newest first, so a partial answer would leave a hole that later syncs never fill.
    public async Task<List<StripeTransaction>?> TransactionsAsync(DateTime? since, string site)
    {
        if (!Enabled) return null;
        var created = since is { } s ? $"&created%5Bgte%5D={new DateTimeOffset(s, TimeSpan.Zero).ToUnixTimeSeconds()}" : "";
        var found = new List<StripeTransaction>();
        try
        {
            foreach (var (path, type, kind) in new[] { ("checkout/sessions?status=complete", "checkout.session", StripeTransaction.Payment),
                                                        ("refunds?", "refund", StripeTransaction.Refund) })
            {
                string? after = null;
                for (var page = 0; page < 50; page++)
                {
                    using var response = await _http.GetAsync($"{path}&limit=100{created}{(after is null ? "" : $"&starting_after={after}")}");
                    response.EnsureSuccessStatusCode();
                    var list = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                    foreach (var item in list["data"]!.AsArray().OfType<JsonNode>())
                    {
                        after = (string?)item["id"];
                        if ((string?)item["object"] != type || after is null) continue;
                        if (kind == StripeTransaction.Payment ? (string?)item["payment_status"] != "paid" : (string?)item["status"] != "succeeded") continue;
                        if (kind == StripeTransaction.Payment && !(Uri.TryCreate((string?)item["success_url"], UriKind.Absolute, out var back)
                            && string.Equals(back.Authority, site, StringComparison.OrdinalIgnoreCase))) continue;
                        found.Add(new()
                        {
                            StripeId = after, Kind = kind, Currency = (string?)item["currency"] ?? "",
                            AmountCents = (long?)item[kind == StripeTransaction.Payment ? "amount_total" : "amount"] ?? 0,
                            CreatedAt = DateTimeOffset.FromUnixTimeSeconds((long?)item["created"] ?? 0).UtcDateTime,
                            PaymentIntent = (string?)item["payment_intent"],
                        });
                    }
                    if ((bool?)list["has_more"] != true) { after = null; break; }
                }
                // ponytail: cap of 50 pages per sync; page from the oldest item if a real account ever has more
                if (after is not null) throw new InvalidOperationException("more than 50 pages");
            }
            return found;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Stripe finance sync failed ({Error})", ex.GetType().Name);
            return null;
        }
    }

    public static decimal Total(Order order) =>
        VatCalculator.Calculate(order.Price, order.Country, order.IsCompany, order.VatCheckResult).Total;

    // Stripe counts in cents: €180.29 → 18029
    private static long Cents(decimal amount) => (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);

    /// Creates the checkout session at Stripe, remembers its id on the order, returns the checkout URL.
    /// returnUrl is used for both "paid" and "cancelled": /Pay re-checks the status either way.
    public async Task<string> CreateCheckoutAsync(Order order, string returnUrl)
    {
        // Still an open session for this order (double click, second tab)? Reuse it: a new one would replace
        // PaymentId, and paying the old one would then be ignored (charged, but no invoice).
        if (IsSessionId(order.PaymentId))
        {
            using var existing = await _http.GetAsync($"checkout/sessions/{order.PaymentId}");
            if (existing.IsSuccessStatusCode)
            {
                var old = JsonNode.Parse(await existing.Content.ReadAsStringAsync())!;
                if ((string?)old["status"] == "open" && (string?)old["url"] is { } openUrl) return openUrl;
            }
        }

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["mode"] = "payment",
            ["success_url"] = returnUrl,
            ["cancel_url"] = returnUrl,
            ["customer_email"] = order.Email,
            ["client_reference_id"] = order.Id.ToString(),
            ["metadata[orderId]"] = order.Id.ToString(),
            ["line_items[0][quantity]"] = "1",
            ["line_items[0][price_data][currency]"] = "eur",
            ["line_items[0][price_data][unit_amount]"] = Cents(Total(order)).ToString(),
            ["line_items[0][price_data][product_data][name]"] = $"LoopCasts order #{order.Id}",
        });

        using var response = await _http.PostAsync("checkout/sessions", form);
        response.EnsureSuccessStatusCode();
        var session = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        order.PaymentId = (string)session["id"]!;
        await _db.SaveChangesAsync();
        return (string)session["url"]!;
    }

    /// Asks Stripe for the real status of this session; marks the order paid only if everything matches.
    public async Task SyncAsync(string? sessionId)
    {
        if (!Enabled || !IsSessionId(sessionId)) return;

        using var response = await _http.GetAsync($"checkout/sessions/{sessionId}");
        if (response.StatusCode == HttpStatusCode.NotFound) return;   // someone guessing ids: ignore
        response.EnsureSuccessStatusCode();                            // Stripe down → exception → webhook 500 → Stripe retries
        var session = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        if ((string?)session["payment_status"] != "paid") return;
        if (!int.TryParse((string?)session["metadata"]?["orderId"], out var orderId)) return;

        var order = await _db.Orders.FindAsync(orderId);
        if (order is null || order.PaymentId != sessionId)
        {
            _logger.LogWarning("Stripe session {SessionId} does not belong to order {OrderId}", sessionId, orderId);
            return;
        }
        if ((long?)session["amount_total"] != Cents(Total(order)) || (string?)session["currency"] != "eur")
        {
            _logger.LogWarning("Stripe session {SessionId}: amount differs from order {OrderId}", sessionId, orderId);
            return;
        }

        await _payments.MarkPaidAsync(orderId);   // idempotent: webhook + customer returning both arrive here
    }

    /// #159: refunds a paid Checkout session in full, after Marieke approved it (the gate). Two calls: the session's
    /// payment_intent, then POST /v1/refunds. The idempotency key per order makes a retry never refund twice.
    /// False = Stripe off, not a Checkout session, or Stripe refused (the caller audits it; Finance uses the dashboard).
    public async Task<bool> RefundAsync(Order order)
    {
        if (!Enabled || !IsSessionId(order.PaymentId)) return false;
        using var session = await _http.GetAsync($"checkout/sessions/{order.PaymentId}");
        if (!session.IsSuccessStatusCode) return false;
        if ((string?)JsonNode.Parse(await session.Content.ReadAsStringAsync())!["payment_intent"] is not { } intent) return false;
        using var request = new HttpRequestMessage(HttpMethod.Post, "refunds")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["payment_intent"] = intent }),
        };
        request.Headers.Add("Idempotency-Key", $"loopcasts-refund-order-{order.Id}");
        using var response = await _http.SendAsync(request);
        if (!response.IsSuccessStatusCode) _logger.LogWarning("Stripe refused the refund of order {OrderId}: {Status}", order.Id, (int)response.StatusCode);
        return response.IsSuccessStatusCode;
    }

    private static bool IsSessionId(string? id) => id is not null && Regex.IsMatch(id, "^cs_(test|live)_[A-Za-z0-9]+$");

    /// The session id from a webhook event ({"data":{"object":{"id":"cs_..."}}}), or null. Nothing else is used.
    public static string? SessionIdFromEvent(string json)
    {
        try { return (string?)JsonNode.Parse(json)?["data"]?["object"]?["id"]; }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }
}
