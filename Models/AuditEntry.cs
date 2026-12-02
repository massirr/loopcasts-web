namespace LoopCastsWeb.Models;

/// #91: one important action by a person or an agent. Append-only: AppDbContext refuses to change or delete a row,
/// and no page offers it. Written by Services/Audit.cs.
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; }              // UTC
    public string Actor { get; set; } = "";       // staff e-mail, "agent: Finance agent", "mcp: <client>", "system"
    public string Action { get; set; } = "";      // e.g. "staff.roles", "proposal.approved", "course.publish"
    public string Target { get; set; } = "";      // e.g. "tom@loopcasts.example", "course 12", "proposal 5"
    public string Result { get; set; } = "";      // "ok", or what was refused / what happened
}
