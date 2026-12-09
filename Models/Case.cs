namespace LoopCastsWeb.Models;

/// #159 (ADR 0008): one piece of work on the shared board. The site opens it (a ticket, a Stripe mismatch, a course
/// without lessons, ...), the orchestrator agent triages it to a department, that department's agent takes it, acts
/// (through the site's checks), hands it on or asks Marieke, and closes it. Services/Cases.cs moves it; every step is a
/// CaseEvent, written by the site itself (never what an agent says it did).
public class Case
{
    public int Id { get; set; }
    public string Title { get; set; } = "";       // what it is about, in words ("T-12: Invoice for my order")
    public string About { get; set; } = "";       // the subject: "ticket 12", or a suggested action "{type} {target}" ("course.lessons 61")
    public string? Department { get; set; }       // null while New; a StaffService department after triage
    public CaseStage Stage { get; set; }
    public string? Holder { get; set; }           // the agent (MCP scope) working on it; null = nobody yet
    public DateTime CreatedAt { get; set; }       // UTC
    public DateTime Since { get; set; }           // UTC: when the stage or the holder last changed ("how long")
    public DateTime? ClosedAt { get; set; }       // UTC
    // what the site's own check proposes to do, as an action of the Approvals catalogue (About = "{type} {target}") and
    // its payload: the department's agent may take it as it is (accept_suggestion) or do the work its own way
    public string? Suggestion { get; set; }
    public List<CaseEvent> Events { get; set; } = [];
    public string Reference => $"C-{Id}";
}

/// New → With a department → Working → Waiting for Marieke → (back to the department) → Done.
public enum CaseStage { New, WithDepartment, Working, WaitingForMarieke, Done }

/// One step of a case's timeline. Text may name a customer (a hand-off note), so it lives here and not in the
/// append-only audit log: Erase (#94) can still clear it.
public class CaseEvent
{
    public int Id { get; set; }
    public int CaseId { get; set; }
    public DateTime At { get; set; }              // UTC
    public string Actor { get; set; } = "";       // an agent scope ("agent-support"), "marieke@loopcasts.admin", "site"
    public string Kind { get; set; } = "";        // created, triaged, taken, handed, acted, refused, asked, approved, rejected, held, closed
    public string Text { get; set; } = "";
}
