namespace LoopCastsWeb.Models;

/// #91: a change an agent (in-app #104, or an outside AI client via MCP #93) wants. It does nothing until an employee
/// of the right department approves it; then the site runs it with its normal rules (Services/Approvals.cs).
public class Proposal
{
    public int Id { get; set; }
    public string Type { get; set; } = "";         // a key of Approvals.Catalogue, e.g. "course.publish"
    public string Target { get; set; } = "";       // what it is about, e.g. a course id
    public string Payload { get; set; } = "";      // extra data as JSON (draft text, amounts), checked by the action
    public string Reason { get; set; } = "";       // why the agent proposes it, shown to the approver
    public string Department { get; set; } = "";   // who approves: taken from the catalogue, never from the proposer
    public string ProposedBy { get; set; } = "";   // "agent: Content agent", "mcp: <client>"
    public DateTime CreatedAt { get; set; }        // UTC; pending for more than 7 days → Expired
    public ProposalStatus Status { get; set; }     // concurrency token: two approvals at once → only one runs
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? Note { get; set; }              // reject note, or what running it did / why it failed
    public int? CaseId { get; set; }               // #159: the case that asked (a gate request); the decision goes back to it
}

public enum ProposalStatus
{
    Pending,
    Approved,
    Rejected,
    Expired,
    Failed,
}
