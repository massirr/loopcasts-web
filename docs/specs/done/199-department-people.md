# Department people watch their own agent  (#199)
Status: done · Area: work board, auth · Tests: unit + full suite

## Goal
ADR 0010 C and D. Each AI agent has a person of its department who watches it (Lotte Support, Pieter Content,
Yasmine Marketing, Tom IT; Marieke covers Finance). As a department person, I want to see my department's cases and
my agent's page, give it a task, add notes, answer its questions and pause it, so that every agent has a person who
sees what it does, while Marieke keeps the decisions. Adding a department stays a code change (a PR).

## Acceptance criteria
1. [x] A department person opens their own agent's page and their department's cases (list + timeline); they may give
   a task, add a note, answer a question, and pause or resume their own agent.
2. [x] They may not decide the gate (Approve/Reject), change an agent's tools or keys, or open another department's
   case or agent: the server checks "Admin or that department" on every case and agent page and handler (404/403),
   never only a hidden link.
3. [x] Tests: a Support login gets 403/404 on a Finance case by id, on approving a refund (also on its own case), and
   on pausing another department's agent; it opens its own department's case and agent.
4. [x] D: `hermes/README.md` "Add a department" (tools in `Api/McpScopes.cs`, rules `hermes/agents/<dept>.md`, a key,
   setup.sh); setup.sh loops over `hermes/agents/*.md`; a test that `StaffService.Roles` (minus Admin),
   `Cases.Agents` and `hermes/agents/*.md` name the same departments.
5. [x] The live check as Lotte is in Manual check (it needs the deploy and her live password).

## Affected code
- `Services/StaffService.cs` (`PageDepartments` for `/Admin/Agent` and `/Admin/Case`; `NavigationFor`: "Your agent"),
  `Pages/Admin/_AdminNav.cshtml` (a link with a scope), `Services/Cases.cs` (`MaySpeak` = the one check)
- `Pages/Admin/Agent.cshtml(.cs)` (`Mine` on every handler; People links only for Admin), `Pages/Admin/Case.cshtml(.cs)`
  (`MaySpeak` on GET, `MineAsync` on every POST; ticket/course/agent links only when they open), `_RequestCard`
  (no decision bar without `Approvals.MayDecide`)
- `hermes/setup.sh` (one profile per `agents/*.md`), `hermes/README.md` ("Add a department"), ADR 0010 Built
- Tests: `DepartmentPeopleTests` (new), `AgentPagesTests`, `DecisionBarTests`, `DashboardTests` (the old "Admin only" rule)
- Security: server checks on every handler; another department's case or agent = 404 (as if it didn't exist)

## Out of scope
- Department people deciding the gate; changing instructions/tools/keys; a department made on a page.

## Reviews
- Reviewer (Business): all criteria covered by the diff and tests; nothing out of scope built. Fixed: the test also
  checks `agents/orchestrator.md` exists (setup.sh makes the orchestrator from it). Left: a department person can
  resume their agent after Marieke paused it (criterion 1 allows it; the audit log names who).
- Reviewer (Security): every handler checks the department, another department's case or agent is 404, the gate stays
  Admin only, Office/People/Connections closed. Fixed: a case the agent handed on to another department shows on its
  agent page only as "Now with Finance." (no link, no step text).
- Reviewer (UX): nav, "Waiting for Marieke", hidden People links right. Fixed: no dead case links (same fix).

## Notes
- Decisions by Koze (prompt 13/12): minimum = a department person sees their department's cases read-only and adds
  notes; the server check and its tests; D in full. Finance has no person but Marieke (Admin).
- Decisions made by default (Koze to confirm):
  - Another department's case or agent answers 404, not 403: it doesn't tell that the case exists.
  - A department person gets "Your agent" at the top of their menu; Marieke doesn't (she has the Office and People).
  - "All agents paused" stays Marieke's (People); a person pauses only their own agent.
  - A New case (no department yet) stays Admin only; so does the orchestrator's page.
  - The live check as Lotte needs her live password: Koze sets it once (People › New setup link), unless the stored
    local one works on live.
- Tests: `DepartmentPeopleTests` (3): Lotte opens her agent and Support cases, gives a task, adds a note, pauses and
  resumes her agent; a Finance case/agent and the orchestrator are 404 on GET and every POST (note, task, pause) with
  a valid token; Approve on her own case is refused and stays pending; a handed-on case shows only "Now with
  Finance."; no Office/People/Connections; Marieke sees all. Departments are named alike in `StaffService.Roles`,
  `Cases.Agents`, `McpScopes.Tools` and `hermes/agents/*.md`. Changed: `AgentPagesTests` (other department = 404),
  `DecisionBarTests` (refused by Approvals), `DashboardTests` (nav). Full suite 756 green.

## Manual check
- Local (done 13/12, main on :5181 = before, this branch on :5180 = after), as Lotte: her agent, Support case C-18,
  Finance case C-22, Finance agent → before: all "access denied"; after: 200, 200, 404, 404. "Your agent" first in
  her menu, no People link; screenshots 1320 + 360 (no sideways scroll). Approve/pause refusals: tests.
- Live (after the deploy): Lotte opens her agent and a Support case, a Finance case by id → 404. Needs her live
  password: Koze sets it once (People › New setup link) unless the stored local one works on live.
