namespace LoopCastsWeb.Models;

/// #95: one onboarding or offboarding, with a line per system (the report Marieke reads instead of a checklist).
/// Staff, not customers: their work e-mail is fine here.
public class StaffChange
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";      // Offboard or Onboard
    public string UserId { get; set; } = "";    // the staff login (switched off after an offboarding, never deleted)
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string By { get; set; } = "";        // who did it: "marieke@…", or the approver of a proposal
    public DateTime At { get; set; }            // UTC
    public List<StaffChangeStep> Steps { get; set; } = [];

    public const string Offboard = "offboard", Onboard = "onboard";
}

public class StaffChangeStep
{
    public int Id { get; set; }
    public int StaffChangeId { get; set; }
    public int Position { get; set; }           // the report's order
    public string System { get; set; } = "";    // "Site login", "MCP keys", "n8n", …
    public StepStatus Status { get; set; }
    public string Detail { get; set; } = "";
    public DateTime At { get; set; }            // UTC, last change (n8n reports later)

    public const string N8n = "n8n";
}

public enum StepStatus { Done, Manual, Failed }

/// #95: an MCP key the site refuses from now on (a leaver knew it). Only a SHA-256 fingerprint, never the key.
/// The key itself lives in App Service settings, which the site can't change: setting a new value switches the
/// client on again (the new key has another fingerprint).
public class RevokedMcpKey
{
    public int Id { get; set; }
    public string Scope { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public DateTime At { get; set; }
    public string Reason { get; set; } = "";    // "offboarding 3"
}

/// #198 (ADR 0011): an MCP key made on Admin › Connections. Only its SHA-256 (McpScopes.Fingerprint), never the key:
/// the page shows the key once. Revoked = RevokedAt set; its next call gets 401 (no restart).
public class McpKey
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string MadeBy { get; set; } = "";
    public DateTime MadeAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }   // who clicked Revoke, or "offboarding of …"
}
