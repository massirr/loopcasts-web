namespace LoopCastsWeb.Models;

/// #104: one run of an in-app agent (Services/Agents). Stored when it starts (Running), finished when it ends.
public class AgentRun
{
    public int Id { get; set; }
    public string Agent { get; set; } = "";       // AgentDef.Key, e.g. "content"
    public string Trigger { get; set; } = "";     // "schedule", "event PaymentReceived", "run now: <staff e-mail>"
    public DateTime StartedAt { get; set; }       // UTC
    public DateTime? EndedAt { get; set; }        // UTC
    public AgentRunStatus Status { get; set; }
    public int Handled { get; set; }              // items the agent looked at and acted on
    public int Proposals { get; set; }            // new proposals it made (#91)
    public string Log { get; set; } = "";         // a few short lines, never secrets or personal data
}

public enum AgentRunStatus { Running, Ok, NothingToDo, Failed }

/// #104: what people changed about an agent; everything else lives in its code. One row per agent, made on the
/// first change.
public class AgentSetting
{
    public string Agent { get; set; } = "";       // AgentDef.Key (primary key)
    public bool Paused { get; set; }
    public string? Instructions { get; set; }     // null = the default text from the code
}
