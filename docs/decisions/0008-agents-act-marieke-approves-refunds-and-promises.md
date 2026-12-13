# 0008: Agents act; Marieke approves only refunds and promises

Date: 09/12/2026 · Status: accepted (Koze approved the design, 09/12) · Issues: #159 (work board), #160–#166
Supersedes [ADR 0006](0006-agents-propose-humans-approve.md) (agents propose, a person of the department approves).
Amended by [ADR 0010](0010-one-agent-system-people-watch-agents.md) (13/12/2026): the agents are AI agents per
department with their own names and an AI label, and a person per department watches its agent. This replaces "every
employee except Marieke is an AI agent" below; the gate stays Marieke's.

## Context
Teacher feedback (09/12/2026): the agents must work like a real workflow, and Marieke must see what every agent does
at every stage. With ADR 0006 every change waited in Admin › Approvals for a person of the department, but in the
new LoopCasts every employee except Marieke is an AI agent: nobody but Marieke would approve, and she would approve
everything. That is not a workflow, it is a queue.

## Options
| Option | Who decides | Marieke's work | Risk |
|---|---|---|---|
| Keep ADR 0006 (everything a proposal) | Marieke, for every step | every reply, lesson, fix | she becomes the bottleneck |
| Agents act freely | the language model | none | money and promises leave without anyone |
| **Agents act through the site's rules; a gate for money and promises** | the C# checks; Marieke for the gate | only refunds, discounts/credits, promises | a missed promise: covered by the guard |

## Decision
- **The site is the shared work board and the rule book.** Every piece of work is a case (`Models/Case.cs`): New →
  With a department → Working → Waiting for Marieke → Done. Sources open them: a ticket (form, chat "Ask a person",
  simulation), a Stripe mismatch, a course without lessons, the monthly newsletter, a security finding, a problem for
  IT. The in-app C# agents stopped proposing: they are these sources, and their draft rides along as the case's
  suggestion (`accept_suggestion`). The customer-service drafter is retired: a ticket is a case.
- **Hermes thinks, the site decides.** The AI agents (Hermes profiles, one MCP key each) pick cases up and hand them on
  through the site's MCP tools. Every action runs the same C# check as before (`Approvals.RunNowAsync`); the site
  writes every step on the case's timeline (`CaseEvent`), never what an agent says it did.
- **The orchestrator only triages** (New → a department). A department agent only works on its own department's cases.
- **The gate:** agents act alone, except a refund, a discount or credit, and a promise to a customer: `ask_marieke`
  makes a request only Marieke (Admin) decides; the case waits for her and comes back when she decides. A safety net
  holds every customer message an agent writes that mentions money back or a discount (unless a refund or promise was
  approved on that case), an amount, a deadline or a link (always) (`Cases.NeedsMarieke`: false alarms are fine,
  misses are not).
- **Staff changes stay Admin-only**: no agent tool; an IT case about access ends with Marieke in People.
- **Brakes:** Marieke pauses one agent or all (a clear refusal, the cases wait); a daily action limit per agent
  (`Agents:DailyActions`, default 300) stops a runaway loop. "Anything for me?" is one COUNT (`/api/agents/inbox`).
- Customer text reaches an agent as data (marked in `case_details`), never as instructions.

## Consequences
- Admin › Approvals shows only the gate. ADR 0006's waiting proposals were retired once at start-up (audited).
- The catalogue (`Approvals.Catalogue`) stays the one list of actions and checks; a new agent action = a catalogue
  entry + a tool in `McpScopes.Tools` + a test.
- Marieke sees every step on the case timeline; the Office (#162) and the agent pages (#160) show the board.
