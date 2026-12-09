# Each employee's page shows their agent at work  (#160)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Teacher (09/12): Marieke must see what every agent does at every stage. The work board (#159) records it; this item
shows it: one page per AI agent (Lotte/Support, Pieter/Content, Yasmine/Marketing, Tom/IT, Finance, the orchestrator)
with what it does now, what waits for it, what it did, and a switch to stop it.
As a LoopCasts founder, I want a page per employee agent, so that I can see what each agent is doing at every stage
and stop it.

## Acceptance criteria
1. [x] Each agent's page shows: now doing (its Working cases), its queue (what waits for it), recent actions (each
   linked to the case's timeline), hand-offs in (cases passed to it) and out (cases it passed on).
2. [x] A case page shows one case's whole timeline (every step, who, when) and its requests to Marieke.
3. [x] Each page shows active/paused with a switch, the last check-in and the actions today (of the daily limit).
   People can pause or resume all agents at once. A paused agent gets the clear refusal of #159 at its next call.
4. [x] On People, an employee who works as an AI agent shows "last check-in" (not "online / last seen") and links
   to their agent's page; the two agents without a person (Finance, orchestrator) are reachable from People too.
5. [x] Only an Admin sees these pages and can pause/resume (a POST from anyone else is refused); each switch is audited.
6. [x] Tests cover each criterion.

## Affected code
- `Pages/Admin/People` (AI agents table, Pause all, "Last check-in" on the cards of people who work as an agent)
- `Pages/Admin/Agent` + `_CaseList`/`_StepList` (new), `Pages/Admin/Case` (new, the timeline)
- `Services/Cases.cs` (`StatusAsync`, `PageAsync`, `TimelineAsync`), `Services/Office.cs` + `wwwroot/js/office.js` (check-ins);
  `StaffService.PageDepartments` unchanged (not listed = Admin only)
- Migration: none (pause and check-ins exist since #159)
- Security: Admin only (pages and POST handlers); agent text on the page is HTML-encoded (it may quote customers)

## Out of scope
- The Office as Marieke's home page and replacing Admin › Agents (#162); the Hermes profiles (#161).

## Reviews
- Reviewer (business): criteria 1, 2, 4, 5 met; 3 with a caveat (Resume all left individually paused agents paused but
  said "all work again"); 6 incomplete (no test from the switch to the agent's key, none for the case's requests);
  "Handed on" came from the last 20 steps only. Left: spec ticks until spec-close.
- Reviewer (security): Admin-only by default for the pages and POSTs, antiforgery in place, output encoded, no
  personal data in the audit log. Left: a weak POST-refusal test (no token), culture-sensitive prefix matching.
- Reviewer (UX): structure, status text beside the colour, empty states and containment fine. Left: no way back from
  a case, "Not yet" vs "Not since the site started", an empty "With Marieke" cell for the orchestrator.
- Fixed after review: "Handed on" = its own query; "handed to" = the start of the step's text only, in SQL;
  Resume all says agents paused one by one stay paused; tests: page switch → the agent's key sees `paused: true`,
  a request to Marieke on the case page, a Support login's POST with a valid token refused, a quoted "→ Support:" in
  a note is no hand-off; a back link on the case page; one wording for no check-in; "–" for the orchestrator.
- Left: People runs ~30 small queries (6 agents × 5) on an admin page that isn't polled; one grouped query if it
  gets heavy. The queue and Marieke lists show the oldest 50 (the counts are complete).

## Notes
- Decisions by default (Koze to confirm):
  - The pages are `/Admin/Agent/<scope>` and `/Admin/Case/<id>`, Admin only (case titles may quote customers).
  - "Actions today" = MCP calls, the same count the daily limit uses (300), refused ones included.
  - "Handed to <department>" is read from the step's text (the site writes "{from} → {to}:"): no new column.
  - A held or asked case shows under "Waiting for Marieke" on its department agent's page, not under "Now doing".
  - People: an AI agents table (all six, also Finance and the orchestrator) + Pause all; Lotte, Pieter, Yasmine and
    Tom's cards show "Last check-in" and "Works as an AI agent" instead of "Last login". Office: "checking in" /
    "last check-in 14:05" for them (text stays the same while the agent checks in every minute: no redraw).
  - Admin › Agents (the in-app checks' Run now / Dry run) stays until #162.
  - Test-host fix: `McpScopesTests` shared one in-memory SQLite connection with the Content run that `publish_course`
    starts on `Task.Run` (#159): flaky. It now uses a temp file like `AppHost` (one connection per DbContext).
- Tests: `AgentPagesTests` (5: page data incl. hand-offs and Marieke list, admin view + pause/resume + the key sees
  it, People table + Pause all, staff refused, checking in); 637 green twice.

## Manual check
- Done 09/12 (screenshots sent): `/Admin/People` → the AI agents table, "Last check-in" on the cards; no sideways
  scroll at 360px on People, Agent and Case pages.
- Run `python3 hermes/fake_agent.py`, then open `/Admin/Agent/agent-support` → the case it worked on is under recent
  actions and hand-offs in; click it → `/Admin/Case/<id>` shows every step. Pause Support → run the fake agent again
  → its support step is refused with "Paused"; Resume → it works again. Done 09/12: Pause in the browser → the
  key's inbox says `paused: true`, `my_work` answers "Paused: …"; Resume → Active.
