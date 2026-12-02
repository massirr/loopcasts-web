# Live 3D office (three.js): see every department, employee and agent at work  (#105)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Marieke (and the teacher in demos) sees at a glance what the business is doing right now, without reading lists:
a low-poly 3D office with a room per department, the five employees at their desks and the agents at work.
As Marieke, I want a live 3D office of every department, its people and its agents, so that I understand at a glance
what the business is doing right now.

## Acceptance criteria
1. [x] `/Admin/Office` opens for every staff role; everyone sees the whole office. Rooms: Finance, Support, Content,
   Marketing, IT/Security, Coder, Approvals, Reception. Each sign shows the department and its open work count.
2. [x] Each agent is a small figure: idle = in its room; just ran = walks to the room of its data carrying a card in
   its department's colour; made a proposal = walks the card to Approvals; failing = red marker; paused = grey. The
   five employees stand at their desks with a badge for the approvals waiting for their department.
3. [x] Clicking (or Enter on) an agent or a room opens a side panel: instructions, last runs, the number of open proposals, people,
   with links only to pages the viewer may open (Admin › Agents / Approvals / the department's page).
4. [x] Live: polls one JSON every few seconds; stops while the tab is hidden. No SignalR, no extra service.
5. [x] three.js vendored in `wwwroot/lib/three/` (one exact version + licence; no npm, no CDN). Simple geometry, no
   model files, smooth on a school laptop.
6. [x] Accessible: the same information as a list (department → people, agents → state, open work), usable with the
   keyboard; under 720px and with `prefers-reduced-motion` only the list shows (no canvas).
7. [x] `loopcasts-ui` colours for rooms, cards and labels; level colours not used.
8. [x] Tests: the office JSON (counts per department, agent states, no data beyond what the viewer may see); docs.

## Affected code
- New `Services/Office.cs` (the JSON), `Pages/Admin/Office.cshtml(.cs/.css)`, `wwwroot/js/office.js`, `wwwroot/lib/three/`
- `Services/StaffService.cs` (page access + nav), `Program.cs` (service); `AgentRunner.StatusAsync` reused unchanged
- Migration: none. Security: read-only page; counts only; details and links follow `StaffService.MayOpen`

## Out of scope
- Real-time push (SignalR); avatars or photos; editing anything from the office.

## Reviews
Reviewer (02/12/2026): Blocking: none
Fix: 1 (dynamic import and a list that works without three.js), 2 (geometry leak in showPile and showPeople), 4 (focus
restore only inside the list), 5 (counts-only wording in criterion 3), 6 (tests for agent states, runs and role links)
Left: 3 (poll cost: ~40 queries per poll; add a short cache if Finance data grows), 7, 8, 9 and 10 as minor
All fixed except 3 (now mitigated: polling pauses after 15 min without activity, which also stops the session from
being kept alive by a forgotten tab, finding 10) and the cache; 7 to 10 fixed too (panel signature, role="list",
3D starts when the window gets wide, no-store on the JSON).

## Notes
- Decision by Koze (02/12/2026): three.js 3D, new library approved (vendored).
- Decision (autonomous, review finding 5): the panel shows the number of open proposals, not the proposals; the
  office is visible to every staff role, the details stay in Approvals.
- Tests: `OfficeTests` (counts per room, people, agent states failing/paused, runs, details and links withheld,
  `RolesFor`), `DashboardTests` nav count. 428 green. Manual: 1320/1000/360 px, list without three.js on phones.

## Manual check
- `http://localhost:5180/Admin/Office` as Marieke → rooms with signs and counts → Content agent idle in Content →
  Admin › Agents › Run now (other tab) → within seconds the figure walks with a yellow card to Approvals → click it:
  panel with instructions, last runs, open proposals, links → as Lotte: same office, no Finance page link → 360px and
  reduced motion: the list only → tab hidden: no requests in the network panel.
