# Office board shows people in charge, waiting time, escalation and real depth  (#134)
Status: done · Area: admin · Tests: full suite

## Goal
Admin › Office shows who is in charge of each department and who decides each waiting card, how long it has waited,
and what each agent is doing. Anything waiting more than a day is "late" and goes up to the Admin. The arm becomes
an honest reviewer (it points at what has waited longest), and the board gets real depth.
As LoopCasts staff (Marieke, Admin), I want to see who has to act and what waits too long, so that nothing waits a day without me knowing.

## Acceptance criteria
1. [x] Each row shows the person (or people) in charge of its department with an initials chip, on the 3D board and in the table; a department without its own person shows the Admin(s); the Approvals row shows the Admin(s).
2. [x] A card waiting for a human says who decides it and since when ("waits 2 h for Lotte Janssens"), in the panel and in the table; in a cell the oldest waiting cards come first (after red ones), so "N more" never hides the oldest.
3. [x] Waiting more than a day = late: the card says "late", Approvals marks late drafts and puts them first, and the Admin dashboard counts late items with a link. Admin already may decide everything; nothing is mailed (Mailtrap quota).
4. [x] Idle arm: about once a minute it points at the card that has waited longest (hover, never grabs) and shows "waits 2 h for Lotte" next to it; no waiting cards = it rests (the random looks go).
5. [x] Clicking an agent shows its owner with an initials chip, what it is doing now while it runs, and what its last run did (its log lines).
6. [x] The 3D board has real depth: a perspective camera and thicker cards; labels stay readable; phones and reduced motion still get only the table.
7. [x] Tests cover each criterion.

## Affected code
- `Services/Office.cs` (`Lane.People` via `PeopleOf` from `StaffService.ListAsync`, `Card.Since`/`Late`, `Agent.Now`/`LastLog`)
- `Services/Agents/AgentRunner.cs` (`Now`, `Status.Now`) + `Agent.cs` (`AgentContext.OnLog`)
- `Services/Approvals.cs` (`LateAfter`, `IsLate`, late first), `Pages/Admin/Approvals.cshtml`, `Services/Dashboard.cs`
- `wwwroot/js/office.js`, `Pages/Admin/Office.cshtml.css`
- Migration: none · Security: names of staff only (no customers); links still follow `StaffService.MayOpen`

## Out of scope
- Mails or reminders for late items, assigning a card to one person, real photos (initials only), new libraries.

## Reviews
- Reviewer (04/12/2026): Business: the late rule, who is named and the order are right and tested. Security: no e-mails,
  customers or leaver's name; log lines go to the same roles as the Agents page. UX: chips are aria-hidden with the name
  written, "Late" is text. Fixed: only a waiting card says "for <person>" (other open work: "Open for …") and the arm
  only points at those; no people = no "for ."; the panel shows the LAST lines of a run; the waiting time redraws when
  its text changes (not on the clock hour); tests for a running agent's "Now" via the Office JSON and the last lines.
  Left: late tickets keep their own "Unanswered for N h" line on the dashboard (two counts); ~30 small queries per poll
  for the staff list (cache it if polls get heavy); log lines now also travel in the Office JSON (same roles); Approvals
  and its "Late" badge use the real clock; the "Late: N h" badge on Approvals is checked with Playwright, not a test.

## Notes
- Decisions by Koze (04/12/2026): build all five ideas (names per row + who decides, arm as reviewer, real depth,
  escalation after a day, agent panel "now" + initials chip); one story, no review by Koze, screenshots in the chat.
- Tests: `OfficeTests.Load_PeopleInCharge_WaitingSinceAndLate`, `Board_OldestFirst_SinceOfTheEarliestPart`,
  `Load_RunningAgent_TellsWhatItDoesNow`, `Arm_ReviewsTheOldest_BoardHasDepth` (+ `Load_ShowsAgentStates…` last log,
  `Load_BuildsTheBoardFromRealData` leaver still "An employee"); `DashboardTests.Approvals_LateFirst_CountedOnTheDashboard`;
  `AgentRuntimeTests.Run_TellsWhatItIsDoingNow`. Playwright on the real page with a copy of the local DB: names per row,
  the arm pointing at T-1 ("Late: waits 30 h for Lotte"), panels, table at 390 px, Approvals "Late: 26 h" first,
  dashboard "8 late"; 1440 / 1100 / 390 px, a click on a 3D card opens it, no console errors, no sideways scroll.

## Manual check
- `http://localhost:5180/Admin/Office` → each row shows its person; click a waiting card → "waits … for …"; after ~1 min
  idle the arm points at the oldest waiting card; wide screen: the board has perspective.
- `http://localhost:5180/Admin/Approvals` → drafts older than a day say "late" and come first; `/Admin` dashboard counts them.
