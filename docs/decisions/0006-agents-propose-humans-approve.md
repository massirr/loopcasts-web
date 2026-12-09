# 0006: Agents live in the app as code, propose; people approve; the site executes

Date: 02/12/2026 · Status: superseded by [ADR 0008](0008-agents-act-marieke-approves-refunds-and-promises.md) (09/12/2026) · Issues: #91 (approvals), #104 (agent runtime), #93 (MCP)
Replaces ADR 0001 rule 8 ("AI → n8n") **for agents**. The chat assistant stays in n8n.

## Context
Teacher feedback (02/12/2026): the website is done; now run the whole business in the app, with agents per
department. The risk with agents is that they change money, access or customer data on their own, or that a
language model decides what happens. LoopCasts is small (five people) and must stay free on Azure (F1 + SQLite).

## Options
| Option | Who decides | Cost | Notes |
|---|---|---|---|
| AI agent framework (e.g. Microsoft Agent Framework) | a language model picks tools | paid model endpoint | not predictable, can't be unit-tested, not free |
| n8n workflows per department | n8n | free (laptop) | one more server that can be down; no tests; ADR 0001 rules 1-4 forbid it for money/data/access |
| **Agents as C# code in the app** | **the code**, every run the same | free | tested in CI; runs when n8n or AI is down |

## Decision
1. **An agent is a C# class in the app** (#104): name, department, owner, instructions, a trigger (schedule or app
   event) and a fixed list of actions. One background service runs them. The **code** decides who and what, never
   an AI. Text (a reply, a newsletter) = a template filled with data, optionally polished by one AI call that only
   rewrites the text; without a key, or when the call fails, the template is used.
   Code: `Services/Agents/` (`AgentRunner` runs them, every run stored). **Add an agent** = one file like
   `ContentAgent.cs` (an `AgentDef`), one line in `AgentRunner.All`, and tests. Agents may read MCP servers that are
   allowlisted in config (read tools only).
2. **Agents only read and propose** (one follow-up, #138, below). A change is a `Proposal` (`Services/Approvals.cs`): an action from the fixed
   catalogue, a target, a payload and a reason. The **catalogue** says which department approves it, how the site
   checks it, and how it runs. The department comes from the catalogue, never from the agent.
   One follow-up (#138, decided by Koze 04/12): once a person approves a lesson outline (`course.lessons`), the
   content agent writes those lessons itself and sets them live, one a minute; that approval covers them. Only lessons
   that outline added (`Video.FromOutline`), never one a person added or re-records. Publishing the course is still a
   proposal. Never money or access.
3. **A person approves** in Admin › Approvals (their own department; Admin sees all) or rejects with a note.
   Pending for more than 7 days = expired. On approval the site **checks again** and runs the action with its normal
   rules, in one save with the status change, so it runs at most once.
4. **Everything is in the audit log** (`AuditEntry`, append-only): proposals, refusals, approvals, rejections,
   expiries (in the same save as the change), and the People actions (#90; best effort, a second save after
   Identity's own).
5. **Outside AI clients** (Claude Desktop, …) use the MCP server (#93) with the same catalogue and the same rules:
   they read and propose, they never execute.
6. **n8n keeps** mail delivery and outside services (invoice mail, reminders, the chat assistant), as in ADR 0001.

## Consequences
- No agent ever moves money or changes access by itself; the worst a broken agent can do is fill an inbox (and the
  same pending proposal is never made twice).
- Since #138 the content agent also sets lessons of an approved outline live with a template text: the worst it can
  do there is a weak lesson text on a course a person approved (audit `lesson.written`), never money or access.
- Every new agent action is a catalogue entry with a check and a test, reviewed like any other code.
- Approving is one more click for the employee; that click is the point.
