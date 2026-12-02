# Agent runtime in the app: code-driven agents, runs, Admin › Agents  (#104)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Department agents live inside the site as C# code: instructions, a trigger and a fixed list of allowed actions. The
code decides every step; changes only go out as proposals (#91, ADR 0006). The business runs in one place and keeps
working when n8n or an AI service is down.
As Marieke, I want the department agents to live inside the app as code, so that every step is predictable, tested
and still runs when n8n or an AI service is down.

## Acceptance criteria
1. [x] An agent has: name, department, owner (employee), instructions (plain text; Admin edits them in Admin › Agents),
   a trigger (schedule such as "daily 08:00" Brussels time, or an app event such as `PaymentReceived`), and a fixed
   list of allowed actions. An agent that tries an action outside its list is refused (and that is logged).
2. [x] One background service runs the agents. Each run is stored: agent, start, end, status (ok / nothing to do /
   failed), items handled, proposals made and a short log. The runs of one agent never overlap; a failing run never
   stops the service or the other agents.
3. [x] The agent's code decides everything. Changes go only as proposals (#91); read-only work needs no approval.
4. [x] Text is a template filled with data. Optional AI polish: one short call that only rewrites the text (key in
   secrets, timeout). No key or a failed call → the template text, and the run never fails because of AI.
5. [x] Agents can read MCP servers through the official C# SDK client (no new package). The code calls named tools;
   servers are allowlisted in config (URL + key from secrets); none configured = MCP reads off. Every call is in the
   audit log.
6. [x] Admin › Agents: per agent the state (idle / running / paused / failing), last and next run, Pause/Resume, Run
   now and the run history. The same status as JSON for the office view (#105), staff only.
7. [x] First agent (proves the runtime): the Content agent (owner Pieter) daily proposes publishing draft courses that
   already have lessons, with a reason; Pieter approves in Admin › Approvals.
8. [x] ADR 0006 and the code map say where agents live and how to add one.
9. [x] Tests: schedule (due / not due, no overlap), template fallback when AI fails, allowed actions only, run stored,
   paused agent doesn't run, the first agent's proposals.

## Affected code
- `Services/Agents/`: `Agent.cs` (AgentDef, trigger, Schedule, AgentContext), `AgentRunner.cs` (background service,
  runs, Admin actions, status), `TextPolish.cs`, `McpReader.cs`, `ContentAgent.cs`
- `Models/AgentRun.cs` (AgentRun, AgentSetting) + migration `AgentRuns`; `Approvals.Outcome.Created`
- `Pages/Admin/Agents`; `StaffService.PageDepartments` (all staff see it; Admin or the owner's department may
  pause / run now; only Admin edits instructions)
- Not done: `PaymentService` raising `PaymentReceived`. No agent listens yet; the issue that adds one raises its event.
- Security: actions checked against the agent's list server-side; secrets never logged; AI prompt without personal data

## Out of scope
- The other department agents (#98, #99, #100, #101, #102, #106), the office view (#105), MCP scoped keys (#93).

## Reviews
reviewer (02/12/2026), no blocking findings. Fixed after the review: a declined proposal is not asked again for a week;
nothing escapes a run (database failure → logged, other agents go on); the run log keeps only the error type (it is
shown to all staff); page-map comment restored.
- Reviewer (Business): all 9 criteria met. Left: a paused agent resumed later the same day catches up at once; Run now
  waits for the run (fine for a few proposals, cap AI calls if #100 grows the agent). Both in architecture.md limits.
- Reviewer (Security): server-side authz + audit, per-agent actions, MCP allowlist, no secrets or personal data in
  prompts and logs. Left: the Claude request shape is only tested against a fake; verify once with a real key.
- Reviewer (UX): roles on flashes, labels, aria-labels, state as text, `.table-scroll`, Run now disabled while
  paused. Left: textarea maxlength counts a newline as 1 character, the server as 2 (clear error near the limit).

## Notes
- Decisions by Koze: #103 and #104 Notes (code drives, templates + optional Claude polish, allowlisted MCP reads,
  no Microsoft Agent Framework, stay free: F1 + SQLite, schedules in the app).
- Default chosen while building (Koze may change it): the first agent is the small Content agent of criterion 7;
  #100 extends that same agent with lesson outlines.
- Tests: `AgentRuntimeTests` (19): Brussels schedule + once per slot, event runs only its listeners, run stored,
  failure stored without exception text and the next run works, no overlap, action outside its list refused,
  pause / run now / resume, who may manage, polish (no key, error, refusal, bad JSON, unreachable, works), MCP off when
  not configured, real in-process MCP server (allowed read tool works, other tool refused, key header sent), Content
  agent (only drafts with all lessons live, once, not after a rejection). Full suite 367 green.
- No new package: the Claude call is plain REST like Stripe (Koze's rule: ask before a new package). Model
  `claude-opus-5-5` by default, `Anthropic:Model` to change it.

## Manual check
- `http://localhost:5180/Admin/Agents` as Marieke → Content agent idle, next run tomorrow 08:00 → Run now → a run
  with "1 proposal" when a draft course has lessons → `/Admin/Approvals` shows it → Pause → Run now refused.
- As Lotte → the page lists the agents, but Pause / Run now for the Content agent are refused.
- Without `Anthropic:ApiKey`: the proposal reason is the template text; the run is ok.
- Done 02/12/2026 locally: scheduled run at startup (nothing to do), not repeated after a restart; two live test
  lessons on a draft → Run now (Marieke) "1 new proposal", shown in Approvals with name and reason; Pause disables
  Run now; Resume; JSON status; Lotte sees no buttons and a forged Run now POST is refused; instructions saved;
  no sideways scroll at 360/720/1320. Test data removed afterwards.
