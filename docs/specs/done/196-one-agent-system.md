# One agent system: the Hermes agents, and automatic checks  (#196)
Status: done · Area: agents · Tests: unit + full suite

## Goal
Findings 16 and 17 of the 12/12 test: there are two agent systems. The Hermes profiles are the real AI agents, while
Admin › Agents still shows C# "agents" with owners, instructions and "may propose" settings that never reach Hermes,
and the Coder check labels course questions as bug reports (T-59/64/66). As Marieke, I want one agent system, so that
nobody edits settings that do nothing and nothing proposes work outside the gate.

## Acceptance criteria
1. [x] Admin › Agents becomes "Automatic checks": per check what it checks, when it runs, its last run and the
   cases it opened. No instructions, owners, "may propose" or dry run on the page.
2. [x] No automatic check proposes anything outside the gate: a finding opens a case for the department's AI agent.
3. [x] The Coder check no longer labels course questions as bug reports: retired (or kept with a test that a
   course question is not a bug).
4. [x] `docs/architecture.md` describes the one system; ADR 0010 records decisions A-D; ADR 0008 gets a note
   (agents per department with a person watching; supersedes "every employee except Marieke is an AI agent").
5. [x] Tests: the page shows no owner/instructions fields; a check run opens a case, no proposal outside the gate;
   the Coder labelling is gone.

## Affected code
- `Services/Agents/*` (AgentDef, AgentRunner, ContentAgent, CustomerServiceAgent, FinanceAgent, SecurityAgent,
  CoderAgent, MarketingAgent), `Pages/Admin/Agents.cshtml(.cs)`, `Services/Dashboard.cs` (tile title; the page is
  not in the side nav), the `TicketNew` raises in `Pages/Contact`, `Pages/My`, `Pages/Admin/Simulation`,
  `Services/Simulation.cs`
- No migration: `AgentSetting.Instructions` stays in the database, unread
- `hermes/setup.sh` (PATH, found on the VM run of #190)
- `docs/architecture.md`, `docs/decisions/0010-*.md` (new), `docs/decisions/0008-*.md`
- Security: Admin only, as now

## Out of scope
- New task / `ask_question` (#197), Connections (#198), department logins (#199).

## Reviews
- reviewer agent (13/12): stopped by a rate limit (resets 11:40) before it reported; I reviewed the diff myself in
  one pass instead. Business: every criterion met; no check calls ProposeAsync (all go through
  `AgentContext.OpenCaseAsync`), proven by `EveryCheck_OpensCasesForItsDepartment_NeverAProposal`. Security: Run now
  and Pause still checked on the server (`AgentRunner.MayManage`); the removed handlers change nothing when posted
  by hand (test); no secrets. UX: fixed: "Runs" showed raw event names (`on CourseChanged`): now in words ("when a
  course changes"), pinned in the page test. 360px: no sideways scroll (screenshot).
- Left: the address stays `/Admin/Agents` (links, tests, docs keep working; the title says Automatic checks).
- Left: the Dry run code path stays in `AgentRunner.RunOnceAsync`/`AgentContext` for the tests; no button calls it.

## Notes
- Decisions by Koze (defaults, prompt 13/12): minimum = the page and texts changed, nothing outside the gate
  proposes, Coder labelling off. Stored instructions/owners stay in the database (no destructive migration) unless
  removing them is free; the page just stops showing and using them.
- Decisions (defaults, no Koze to ask): names "Content/Finance/Security/Coder/Marketing check"; the audit actor of a
  check is its name ("Content check"), no longer "agent: Content agent"; "Cases opened" = the last 30 days of
  `AgentRun.Proposals` (that column already counts cases since #159); the Coder check is kept for its own problems
  (a failing check, high security findings, a failed Stripe sync) and only its ticket rule retired; the `TicketNew`
  event was raised for nobody after that and is gone.
- Tests: `AutomaticChecksTests` (page: what/when in words/cases, no owner/instructions/dry run, old handlers dead;
  every check on the seeded site opens cases for its own department, never a proposal); `CoderAgentTests` (a ticket
  full of bug words is no problem; three events, not `TicketNew`; the 5-a-run cap still covered with a 6th item);
  `AgentRuntimeTests`, `FinanceAgentTests`, `DashboardTests`, `LiveFlowsTests` updated. Full suite 742 green.

## Manual check
- Local: Admin › Automatic checks lists each check with what/when/last run/cases; no owner or instruction fields;
  Run now on the Security check opens (or updates) an IT case.
- Done 13/12 (local, Playwright): as Marieke, Run now on the Security check → "Done: 2 handled, 0 new cases" (today's
  IT case was already open: once a day); no Dry run button, no textarea. As Lotte: the page, no buttons (no check is
  Support's). Screenshots before/after + 360px sent.
