# Agents react within seconds when their work appears  (#136)
Status: done · Area: admin · Tests: full suite

## Goal
Today content, finance and security run once a day, and only the support agent reacts at once. Koze approved every
outline and nothing followed. Each agent now starts within seconds when its kind of work appears, and Admin › Office
shows it. As LoopCasts staff, I want agents to react at once, so that work moves the same day.

## Acceptance criteria
1. [x] Given a lesson "being generated", when Content clicks **Mark live** in Admin › Course, then it is live; the last one
   of a draft course → a "publish?" card waits in Approvals within seconds.
2. [x] Given a course or lesson is added, changed or deleted (Admin › Courses, Admin › Course, MCP add_course/add_video),
   then the content agent runs at once (event `CourseChanged`).
3. [x] Given an Admin changes staff in Admin › People (invite, departments, access, offboard), then the security agent
   runs at once (event `StaffChanged`); still at most one mail a day.
4. [x] Given a Stripe sync (Sync now, or the background sync), then the finance agent runs right after (event
   `StripeSynced`); the weekly mail still goes once.
5. [x] Given Admin › Office is open, when an agent finishes a run, then its light flashes "just ran" and the new cards
   of that run come out of its light.
6. [x] Tests cover each criterion; a unit test never starts an agent in the background.

## Affected code
- `Services/Agents/ContentAgent.cs`, `SecurityAgent.cs`, `FinanceAgent.cs` (triggers, shared daily cap),
  `Pages/Admin/Course.cshtml(.cs/.css)` (Mark live), `Pages/Admin/Courses.cshtml.cs`, `Pages/Admin/People.cshtml.cs`,
  `Pages/Admin/Finance.cshtml.cs`, `Api/McpTools.cs`, `Services/Finance.cs` (`Synced`, `FinanceSyncService`),
  `wwwroot/js/office.js` ("just ran" flash, cards from the light)
- Migration: none
- Security: Mark live = Content/Admin only (the page's folder rule); events only from logged-in staff, never from an
  anonymous request

## Out of scope
- Marketing stays monthly; a login lockout stays in the daily security check (no agent run per anonymous request).

## Reviews
- Reviewer (business): the cap ignored the morning run and Mark live promised a card that a waiting or declined
  publish can suppress → criteria 1, 2. Fixed: the morning run shares the cap, the message says "checks". A sync that
  didn't run no longer wakes finance → criterion 4. Left: an offboard approved in Approvals raises no `StaffChanged`
  (the agent proposed it; the daily check follows); a High finding after the day's mail is only logged + `SecurityHigh`.
- Reviewer (security): folder rule, antiforgery, the lesson must belong to the course, no anonymous run → criteria
  1-4. Left: none.
- Reviewer (UX): button, aria-label and wrap fine; the flash is only in the 3D view, a card made in the same poll by
  someone else also comes out of the light → criterion 5. Left: the table has no flash; the card origin is approximate.
- Reviewer (tests/concurrency): `_running`/`_again` holds → criterion 6. Fixed: behaviour tests for one mail after an
  event run. Left: an old microsecond race in `AgentRunner` (an event lost between two `TryRemove`s; the daily run catches it).

## Notes
- Decisions by Koze: "I wanted it to be real time" (04/12).
- Tests: `AgentsRealTimeTests` (Mark live → publish proposal; events + morning run share 5 outlines, Run now 5 more;
  who listens, where it is raised), `OfficeTests.Board_ShowsAnAgentThatJustRan`, `McpScopesTests` (runner not a tool
  argument), `SecurityAgentTests`/`FinanceAgentTests` (an event run after the mail: still one mail),
  `ContentLessonsTests` (next morning = proposals a day older). 532 green. Playwright on a copy of the local db.

## Manual check
- Office open; Admin › Course of a draft course with one "being generated" lesson → Mark live → within 4 s the
  content light flashes and a "publish?" card slides out of it into Waiting.
- Admin › People → change a department → the security light flashes; Admin › Finance → Sync now → the finance light flashes.
