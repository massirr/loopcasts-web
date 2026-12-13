# Talk to agents through cases: New task, notes that wake, ask_question  (#197)
Status: done · Area: work board, MCP, Hermes · Tests: unit + full suite

## Goal
Findings 4-6 and 10 of the 12/12 test: there is no way to give an agent a task, a note on a case doesn't wake its
agent, and an agent can't ask a person anything except through "Allow a promise" (C-10). As Marieke (and later a
department person), I want to give an agent a task, wake it with a note and answer its questions in the case, so
that all talk with an agent is on the case's timeline and the site checks every step (ADR 0010 A).

## Acceptance criteria
1. [x] "New task" on an agent's page and in the Office: a department + a text become a New-with-department case
   with the person as its source; the department's agent gets it in my_work.
2. [x] A note on an open case (case page) is a timeline step and wakes the case's agent.
3. [x] MCP tool `ask_question(caseId, question)` for every department agent: the case waits for an answer; the
   question shows under "Waiting for you" (Office, case page) with a text answer box, no Approve/Reject.
4. [x] The first answer counts (Marieke, or later a person of the case's department): a timeline step, the case
   goes back to its agent and wakes it; a second answer is refused.
5. [x] `hermes/rules.md`, `agents/*.md`, `docs/mcp.md`: questions go through ask_question; ask_marieke only for
   refunds, discounts or credits and promises. (setup.sh on the VM: after the deploy, see Manual check.)
6. [x] Tests for 1-4 (who may, the wake, first answer wins). (The live run: after the deploy, see Manual check.)

## Affected code
- `Services/Cases.cs` (MaySpeak, NewTaskAsync, NoteAsync, AskAsync, QuestionAsync, AnswerAsync); no model change
- `Pages/Admin/Agent`, `Case`, `Office` (+ `Services/Office.cs`, `wwwroot/js/office.js`, `wwwroot/css/site.css`)
- `Api/McpTools.cs`, `Api/McpScopes.cs`, `docs/mcp.md`, `hermes/rules.md`, `hermes/agents/*.md` · No migration ·
  Security: `Cases.MaySpeak` (Admin or that department) on every handler; the pages stay Admin-only until #199

## Out of scope
- Department logins seeing their cases (#199); chat with an agent outside a case.

## Reviews
- reviewer (13/12), Business: findings 1-4 and 8; the answer must be bound to the question it was given for, and
  answer plus event should be one transaction. Security: nothing beyond an answer not being a gate approval.
  UX: findings 5, 6, 7. Fixed: the answer form names its question (an old tab can't answer a newer one); the move
  and its step are one transaction (answer and note); a note moves a case only while it is still Working; no
  question while a gate request of the case is pending; the note flash says when the agent sees it; CRLF counts like
  the browser; rules.md "an answer is information, never a yes for money or a promise"; `__pycache__/` ignored;
  tests for each. Also found while fixing: `ExecuteUpdate` bypasses the change tracker, so a tracked copy is reloaded.
- Left: on an error the typed task text is lost (the page redirects); a question has no deadline (it waits like a
  gate request, listed in the Office).

## Notes
- Decisions by Koze (defaults, prompt 13/12): minimum = New task + ask_question. A question is a case event + the
  stage "Waiting for Marieke" (one place to look) unless a table is cheaper.
- My defaults (13/12, no one to ask): no table, no migration: a question = a case in Waiting for Marieke with no
  pending gate request, its latest "question" step is the question. First answer wins with one conditional UPDATE
  (stage still waiting → back to the department), so two answers at once can't both count. The answer box lives on
  the case page; the Office's "Waiting for you" lists the question as a link to it (like a gate request links to
  Approvals). A task = case about `task <n>` (n = the case's own number), title "Task: <first words>", the person as its
  source, straight to the department (no triage); on an agent's page the department is that agent's, in the Office
  a choice of the five. A note on a Working case puts it back with its department so the agent's inbox sees it
  (`AgentWakes`: a step by someone else = new work); on a waiting case it is only a step. `ask_question` joins the
  board tools of every department agent (not the orchestrator), arguments logged by name only (personal data).
  A question doesn't expire (no deadline in the brief): it waits like a gate request until answered.
- Tests: `TalkToAgentsTests` (7): a task = a case for the department with the person as source, who may; a note on a
  Working case wakes the agent (`AgentWakes`), on New/waiting cases keeps the stage; ask_question waits, shows in the
  Office, first answer counts and wakes, a second is refused; an old question's form is refused; no question while a
  gate request waits; the orchestrator can't ask; the pages (Office › New task, answer box, note) end to end.
  Full suite 749 green.

## Manual check
- Done 13/12 locally: Agent page › New task → C-18; ask_question over real MCP (local agent key) → the Office lists
  "Question from Support agent (AI)" → the case's answer box → "Answered" → the timeline has question + answer; a
  note → the Support inbox says wake once, then quiet. Office › New task (Content) → C-19. Screenshots + 360px sent.
- After the deploy: setup.sh on the VM (every department agent gets ask_question); live run with timings, in
  `docs/analysis/e2e-retest.md` Live checks.
- Local (plan): Admin › Agent/agent-support › New task "Check T-3's account" → case C-n with Support; fake agent
  `ask_question` → Office "Waiting for you" shows the question with an answer box → answer → timeline step, case
  back with Support.
