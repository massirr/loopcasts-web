namespace LoopCastsWeb.Models;

/// #96: a customer's question (contact form or chat hand-off) and the conversation about it.
/// Belongs to an e-mail address, like orders (CustomerData): /My shows the tickets of the logged-in e-mail.
public class Ticket
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Source { get; set; } = Form;
    public TicketStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }      // UTC
    public DateTime WaitingSince { get; set; }   // UTC, the customer's last message: "oldest unanswered first"
    public List<TicketMessage> Messages { get; set; } = [];

    public string Reference => $"T-{Id}";
    public const string Form = "form", Chat = "chat";
}

public class TicketMessage
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public bool FromStaff { get; set; }
    public string Author { get; set; } = "";   // the customer's name, or the staff member's first name
    public string Body { get; set; } = "";
    public DateTime At { get; set; }           // UTC
    public bool? Emailed { get; set; }         // staff replies: false = n8n not reached (the reply is still on /My)
}

/// Waiting = we asked the customer something; Answered = we think it's solved. A customer's answer → New again.
public enum TicketStatus { New, Waiting, Answered, Closed }
