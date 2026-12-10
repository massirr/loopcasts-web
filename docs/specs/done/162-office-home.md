# The Office becomes Marieke's home page: one card per case  (#162)
Status: done · Area: admin, ui · Tests: unit + full suite

## Goal
Since #159 every piece of work is a case and since #161 real agents move them. Marieke should see that happen in one
place: the Office shows one card per case, in its stage and its department, and the arm carries a card when an agent
hands it on. Her home leads with what waits for her and what just happened.
As a LoopCasts founder, I want the Office to be my home page with one readable card per case, so that I see every
case move between departments and stages as it happens.

## Acceptance criteria
1. [x] Office: columns = case stages (New, Waiting, Working, Waiting for Marieke, Done today); rows = the orchestrator
   and the five departments, each named with its agent. A card shows what (reference + title), who has it, how long.
2. [x] A click (or Enter) on a card opens the case timeline (Admin › Case). A card that changes row or column between
   two polls is carried by the arm; with Reduce motion it just appears in its new place.
3. [x] The accessible view is the same cards in an HTML grid (no separate table): phones, Reduce motion and no WebGL
   get it; the 3D labels are never cut off (long titles shortened with the full text in the card).
4. [x] The admin home (where "Admin" leads) is the Office and it starts with "Waiting for you" (the gate items, each
   linking to its request) and a live activity feed (the latest case steps, who did what, refreshed with the board).
5. [x] Admin › Approvals lists only gate items (refunds, promises, held messages); Admin › Agents is gone from the
   menu: the agents are People › AI agents and their pages (#160).
6. [x] Tests cover the board JSON (rows, columns, cards, links), the feed, the gate filter and the menu.

## Affected code
- `Services/Office.cs` (rewritten around cases), `Pages/Admin/Office.cshtml(.cs/.css)`, `wwwroot/js/office.js`
- `Services/Approvals.cs` (`GateTypes`, `ListAsync` gate only), `Services/StaffService.cs` (`Home`, `Navigation`,
  `PageDepartments`: Office Admin only), `Services/Cases.cs` (`ActorName`: a staff e-mail → the person's name)
  - Approvals: the decided history is the gate only; a pending proposal of another type still shows (none are made
    since #159), so criterion 5 holds in practice without stranding anything.
- Tests: `OfficeTests` rewritten: cases in stage columns and agent rows, cap per cell (oldest first, Done newest first),
  the light rule (`LightState`) + real pauses, "Waiting for you" = the fresh gate only (with a closed case's title),
  the feed (12 newest, names not e-mails, text shortened), Approvals history, home + menu, and office.js rules (row
  colours, `LINES = Cap`, lazy three.js, carry on row or column change, review of what waits for Marieke, cards are
  links, saved board). `StaffTests`/`DashboardTests` (home, menu count, Agents off the menu), `AgentWritesLessonsTests`
  (Office part gone). Full suite 633 green. Playwright (local): 0 label overlaps, 0 outside the stage, no sideways
  scroll at 360px, grid with Reduce motion, Enter on a card opens its case, a test hand-off carried by the arm. `OfficeTests` (rewritten), `StaffTests`, `DashboardTests`, `AuditApprovalsTests`, `AgentWritesLessonsTests`
- Migration: none · Security: Admin only (was every department); card text = case titles, written as text (textContent)

## Out of scope
- Flows on live with the Simulation (#163); the UI pass of People and other pages (#165).

## Reviews
- reviewer agent (10/12): no blocking bug. Fixed: a blocked `localStorage` stopped the page; an hour-old saved board
  replayed when 3D started late; the feed jumped to the top on a new step; two cards on one slot when a full cell got a
  moving card; a closed case's title missing in "Waiting for you"; a pending non-gate proposal would be unseen
  (Approvals keeps showing every pending one a person may decide; only the history is the gate); "N more" in the grid
  now links the agent's page.
- Business: criteria 1-6 met by the code and tests; decisions consistent (Admin only, 4 a cell, stages as columns).
- Security: Office page and JSON Admin only (folder convention), `no-store`; customer text only as text, no
  `innerHTML`; nothing secret or personal in the diff; `sessionStorage` = the 3D board per login, per tab.
- UX: the grid is the accessible version, focus kept on redraw; phones and Reduce motion get the grid; state never
  by colour alone.
- Left: a case moving into a full cell (4) is counted in "N more" and not carried; Tab order inside the 3D stage is
  creation order (the grid is in order); department staff keep an Approvals entry that is empty in practice; the
  board is tight at 721-900px; 3D labels are 11px; no overlap guard on the 4-second poll.

## Notes
- Decisions by default (Koze to confirm):
  - The Office is **Admin only** now (was every department): case titles quote customers, and Marieke is the only person.
    Other staff logins keep the dashboard as their home.
  - Columns: New, With a department, Working, Waiting for Marieke, Done today (the case stages; "Waiting" in criterion 1 =
    "With a department"). Rows: Triage (the orchestrator) + Support, Finance, Content, Marketing, IT (`Cases.Agents` order).
  - **4 cards a cell** (was 8) in both views, so the 3D board (one card a line) and the grid show the same cards.
  - 3D card labels are **one line** ending in "…" (two lines overlapped the next card at 1280×800); the full text is in
    the tooltip, the label's accessible name and the grid. Criterion 3 "never cut off" = never overlapping or outside
    the stage, measured with Playwright (0 overlaps, 0 outside).
  - The grid replaces the table and the side panel (a card opens its case instead). 3D stays the default on wide screens;
    a "3D board" toggle switches, remembered in `localStorage`.
  - "Waiting for you" = pending gate requests of the last 7 days; the feed = the latest 12 case steps. Each request links
    to its card on Approvals.
  - Admin › Agents (the site's own checks) leaves the menu but stays reachable from the dashboard tile.
  - Presence ("last seen", #146) is still written but no longer shown anywhere: every employee but Marieke is an agent.
    Removing it is left to #165.
  - The light flashes for any new step by that agent (from the feed's ids), not per run (Hermes runs aren't stored).
- Tests:

## Manual check
- `http://localhost:5180/Admin/Office` as Marieke: "Waiting for you", the board with case cards, the feed.
- A hand-off (the orchestrator or `python3 hermes/fake_agent.py`) moves a card to another row: the arm carries it.
- Reduce motion on (or 360px): the same cards as an HTML grid; a card opens Admin › Case.
