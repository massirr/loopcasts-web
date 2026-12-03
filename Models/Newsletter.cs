namespace LoopCastsWeb.Models;

/// #87: one address on the newsletter list. Only the address, the dates and the random key of its links: no name, no IP.
public class NewsletterSubscriber
{
    public int Id { get; set; }
    public string Email { get; set; } = "";        // lower-case, unique
    public string Token { get; set; } = "";        // random, unique: the confirm and unsubscribe links of this address only
    public DateTime SubscribedAt { get; set; }      // UTC, the latest subscribe (its confirmation mail went out then)
    public DateTime? ConfirmedAt { get; set; }      // UTC; null = the link was never clicked: no newsletter (double opt-in)
    public DateTime? UnsubscribedAt { get; set; }   // UTC
}

/// #87: a newsletter as it went out: the history on Admin › Newsletter (the Marketing agent, #102, reads it too).
public class SentNewsletter
{
    public int Id { get; set; }
    public string Subject { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime SentAt { get; set; }   // UTC
    public string SentBy { get; set; } = "";
    public int Recipients { get; set; }    // the mails n8n accepted
}
