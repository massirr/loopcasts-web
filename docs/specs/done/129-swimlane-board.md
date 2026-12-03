# Admin › Office becomes a live swimlane board with a robot arm  (#129)
Status: done · Area: admin · Tests: full suite

## Goal
Admin › Office shows one board instead of the isometric office: a row per department, its work in To do → Agent
working → Waiting for a human → Done today, a health light per agent, and a robot arm that moves a card only when its
state really changes. The list stays the accessible version; the 3D is decoration on the same data.
As LoopCasts staff (Marieke, Admin), I want one live board of all work, so that I see what waits for a person without opening five pages.

## Acceptance criteria
1. [x] Every open work item and every proposal is one card in its department's row (support, content, marketing, finance, approvals = Admin decisions, it) and column: pending = waiting, decided today = done, a failure = red and stays in its column. Real data only.
2. [x] Each row has a health light per agent (working / failed on its last run / paused / idle); while one runs, the row's To do cards are under Agent working. Agents without cards show only the light.
3. [x] Cards show references only (T-12, Order 45, course titles, staff names), never customer names, e-mails or ticket text; links only to pages the viewer may open; at most 8 cards per cell plus "N more".
4. [x] The list (step 2) groups the same rows and columns and works without 3D; phones and reduced motion get only the list.
5. [x] A static 3D board with cards and labels replaces the office scene (step 3); the office model, its decoder and credit go.
6. [x] A voxel arm (2-bone IK) moves a card that changed column (reach, grab, lift, move, drop, check); idle: inspects a card now and then; never moves without a change (step 4).
7. [x] Clicking a card or row opens the side panel; polling, idle stop and logout handling stay.
8. [x] Tests cover each criterion.

## Affected code
- `Services/Office.cs` (`Rows`, `CardsAsync`, `Board`), `Pages/Admin/Office.cshtml(.cs)`, `Pages/Admin/Office.cshtml.css`, `wwwroot/js/office.js` (`renderList`, `start3d`: board, cards, arm)
- Removed: `wwwroot/models/*.glb`, `wwwroot/lib/three/addons/` (loader, decoder); `wwwroot/models/README.md` keeps the history
- Migration: none · Security: same page access as today (StaffService); links follow `StaffService.MayOpen`

## Out of scope
- Moving cards by hand, history before today, new libraries (three.js r187 only).

## Reviews
- Step 1 (reviewer, 03/12/2026): Business: mapping right and complete; the cap could hide red cards (fixed: red first). Security: links and customer data clean; offboard name + Identity id visible to all staff (fixed: name only for Admin, key `proposal:<id>`). Fixed too: test for approved + failed follow-up → red in Done, lighter queries (no Payload, ticket ids only). Left: a running agent marks its lane's whole To do as working (the runner doesn't say which item); a failed card leaves the board at Brussels midnight; mismatch key = hash of its text; Assess reads every New ticket per poll.
- Steps 2-4 (reviewer, 03/12/2026): Business: criteria 1-8 met; the arm moves only on a real column change, idle never attaches; no new library. Security: text only (`textContent`), no new endpoint or data. UX: table stays the accessible version, stage `aria-hidden`. Fixed: a click on the 3D board scrolls the panel into view (it sits under the board now), panel hint reworded, a card that goes A→B→A while queued is not carried. Left: a card that leaves while held is dropped (with a check) before it shrinks; 4 waiting + 1 running moves; a stage hidden by a narrow window freezes the arm until it shows again; the arm test reads the source (no JS test runner), the moves are checked with Playwright.

## Notes
- Decisions by Koze (03/12/2026, prompt for #129): the design above (rows, columns, lights, card labels, arm, queue, idle inspection); one PR per step; review the data shape after step 1.
- Decisions while building (autonomous, Koze can change): one card per item, key = the item (`ticket:12`, `course:5`, `order:45`, `newsletter:2026-12`; a proposal without its own item = `proposal:<id>`), so To do → Waiting → Done is the same card; per key the column with open work wins (waiting > working > todo > done); a Stripe payment without invoice becomes the card of its order; a ticket the support rules mark "needs a person" waits for a human; a failed approval stays red in Waiting, an approved proposal whose follow-up failed stays red in Done; "today" = Brussels day; reception and coder rows dropped (the coder agent's light sits in IT). A pending offboarding shows "An employee" except to whoever decides it (Admin); red cards come first in a cell, so "N more" never hides one.
- Research (03/12/2026): `Object3D.attach` reparents and keeps the world transform (no non-uniform scale in the arm); ortho framing = left/right/top/bottom from the aspect + `updateProjectionMatrix`; `setAnimationLoop` as today; three.js has only `CCDIKSolver` (iterative, SkinnedMesh), so the arm uses the analytic law-of-cosines 2-bone solution.
- Tests: step 4: `OfficeTests.Arm_CarriesOnlyARealChange` (only a real column change starts a job, law-of-cosines elbow, grab before drop, check, idle look never attaches); IK check of 384 targets (worst error 6e-15, gripper level); Playwright on a harness (4 queued moves with checks, the rest slide, a new card pops in, idle look) and on the real page with a copy of the local DB (approve "n8n basics" → the arm carries it to Done today with a check; 1440 / 1100 / 390 px, no console errors, no sideways scroll). Step 3: `OfficeTests.EveryRow_HasAColour_NoModelLeft`, `Load_AgentsAndTheirLightsPerRow`; Playwright: board at 1400 px, clicks on a card, a light and a row open the panel, a card picked in the table turns yellow on the board. Step 2: `OfficeTests.Page_ListIsTheBoard_StageHiddenOnPhones` + Playwright on a harness of the real page (1400 px table, 390 px stacked, no sideways scroll, panel for card/row/agent). Step 1: `OfficeTests.Board_MergesCardsPerItem` (merge, red, running agent, cap, lane order, links) and `Load_BuildsTheBoardFromRealData` (tickets, courses, Stripe mismatch → order, proposals of today, newsletter, lights, links by role, no customer data in the JSON).

## Manual check
- Step 1: `http://localhost:5180/Admin/Office?handler=State` (logged in) → `lanes` with cards per column, no customer names.
- Steps 2-4: `http://localhost:5180/Admin/Office` → the list grouped by department and column; wide screen: the 3D board; approve a draft in Approvals → its card moves to Done today.
