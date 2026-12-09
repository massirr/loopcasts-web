# Office arm carries every approved card to its new column  (#145)
Status: done · Area: admin · Tests: unit

## Goal
On Admin › Office, approving a card (on the board or in Approvals) changes its column, but the robot arm does
nothing. The arm must pick that card up and carry it to its new column every time, also when the approval happened in
another tab.
As a LoopCasts admin watching Admin › Office, I want the robot arm to carry every card I approve to its new column, so
that the board shows the approval happening.

## Acceptance criteria
1. [x] Given a card in "Waiting for a human", when it is approved on the board, then on the next poll the arm picks it
   up and carries it to its new column (Agent working or Done).
2. [x] Given the approval happens in Admin › Approvals in another tab, then the arm does the same on the next poll.
3. [x] The card keeps one key whatever its column, so a move is detected (a test pins the key).
4. [x] The accessible table shows the card in its new column at the same poll.
5. [x] With Reduce motion on, the card moves without the animation.

## Affected code
- `Services/Office.cs` (`Card.DoneAt`, Done newest first), `wwwroot/js/office.js` (saved board per tab),
  `Pages/Admin/Office.cshtml` (`data-viewer`)
- Migration: none

## Out of scope
- New arm animations.

## Reviews
- Reviewer (Business): criteria 1-5 met, #134 order intact (Failed, Since, then DoneAt). Fixed: architecture.md
  Office row now says Done newest first + the saved board. Left: the source test pins the JS, behaviour is the
  Playwright check (Notes).
- Reviewer (Security): no secrets, no new endpoint, `data-viewer` (own Identity id, admin page) fine. Fixed: the saved
  board holds only columns, lanes and agent states (no instructions, runs or logs), is written only while the 3D board
  shows, and another login's board in the tab is removed. Left: none.
- Reviewer (UX): fixed: a saved board from before a deploy (other rows/columns) or one that fails to draw falls back to
  today's board instead of hiding the stage (checked in the browser). Left: agents that ran while you were away flash
  "just ran" once; more than 4 moves at once slide (as before).

## Notes
- Root cause (bugs): (1) the board has no Approve of its own: a card links to Admin › Approvals in the same tab; back
  on Office the page loads fresh and the first draw has no "before" (`update(null, state)`), so the card is just drawn
  in its new column. (2) Done kept the 8 *oldest* cards (all `Since` null → source order), so on a busy day a fresh
  approval went into "N more" and only shrank away. Keys were fine (`ticket:5` in every column).
- Decisions (by default, Koze to confirm): office.js keeps the last board in `sessionStorage` (this tab only, keyed by
  the login, ignored after the 15-minute idle pause) and draws it first; Done shows the newest first (`DoneAt`: a
  decision, a staff answer, a newsletter send). Reduce motion already shows only the table (no 3D, no three.js).
- Measured locally (Playwright): same tab, T-7 drawn at its old spot (846,398), lifted, set down in Done (973,385);
  other tab, T-5 lifted 385→349, carried 845→977, set down. Table: both in "Done today" at the same poll.
- Tests: `OfficeTests.Board_Done_NewestFirst_CapKeepsTheLatest`, `Load_ApprovedCard_SameKey_FirstInDone`,
  `Arm_TabComesBack_CarriesWhatChangedMeanwhile`.

## Manual check
- `http://localhost:5180/Admin/Office`: a proposal waiting → Approve on the board → the arm carries it to Done.
- Second tab: approve in `/Admin/Approvals` → the Office tab's arm carries it within one poll (4 s).
- Reduce motion on (macOS) → the card just moves.
