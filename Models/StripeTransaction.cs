namespace LoopCastsWeb.Models;

/// #97: a Stripe payment (a paid Checkout session) or refund, pulled in by the daily finance sync and checked against
/// our invoices. Amounts in cents, as Stripe sends them. Only Stripe ids: no card or bank data.
public class StripeTransaction
{
    public int Id { get; set; }
    public string StripeId { get; set; } = "";     // cs_… (payment) or re_… (refund); unique
    public string Kind { get; set; } = Payment;
    public long AmountCents { get; set; }
    public string Currency { get; set; } = "eur";
    public DateTime CreatedAt { get; set; }        // UTC, at Stripe
    public string? PaymentIntent { get; set; }     // pi_…: links a refund to the payment it gives back

    public const string Payment = "payment", Refund = "refund";
}
