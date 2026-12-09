# Office shows who is online or last seen  (#146)
Status: done · Area: admin · Tests: unit

## Goal
Admin › Office names who is in charge of each row, but not whether they are working right now. Each person on the
board shows "online now" or "last seen …", so an admin sees who is around without asking.
As a LoopCasts admin, I want each person on the Office board to show "online now" or "last seen …", so that I can see
who is working without asking.

## Acceptance criteria
1. [x] Given a signed-in colleague whose browser made a request in the last few minutes, then the Office shows them
   "online now".
2. [x] Given a colleague who was active earlier, then the Office shows "last seen <time>" (never: nothing extra).
3. [x] The last-seen time is written at most once a minute per person, not on every request (a test pins this).
4. [x] Shown in the 3D view (the row's names) and in the accessible table, in step at the same poll.
5. [x] Only staff are tracked and shown; the board JSON still holds no e-mail addresses.

## Affected code
- `Program.cs` (one middleware after `UseAuthorization`), `Services/StaffService.cs` (`SeenAsync`, `IsOnline`,
  `LastSeenClaim`, `Person.LastSeen`), `Services/Office.cs` (`View.People`), `wwwroot/js/office.js` + `Office.cshtml.css`
- Migration: none (a `last_seen` user claim, next to `last_login`)
- Security: only the person's own requests write it; no e-mails in the JSON

## Out of scope
- Live presence over WebSockets/SignalR; customers' presence.

## Reviews
- Reviewer (Business): criteria 1-5 met. Fixed: a failed insert no longer stays tracked in the request's context
  (`SeenAsync` detaches it; test); the manual check says a time. Left: an open Office tab keeps you "online" (it polls);
  two staff with the same name share one status (rows already work by name).
- Reviewer (Security): only staff, only their own claim, nothing sensitive logged; MCP/API keys and customers aren't
  tracked; access off is gone within a minute. Fixed: presence only for Admins. Left: no test runs the real middleware
  (no WebApplicationFactory in the project; a source check pins it after `UseAuthorization`).
- Reviewer (UX): words + ring, redraw only when the words change. Fixed: the 3D label overflowed with two people and
  long words (measured), now one person + short words; 720/360 px checked.

## Notes
- Decisions (by default, Koze to confirm): online = a request in the last 5 minutes (an open Office tab polls, so
  it counts); offline shows the time ("last seen 14:05", other days "08/12, 17:30"), not "3 min ago", so the words
  only change when someone comes or goes (no redraw or announcement every minute); never seen = no extra text; the
  throttle is in memory per app instance (F1 = one), the value a `last_seen` claim (no migration); access off = not
  shown (not in charge either). **Only Admins see presence** (working-time data about colleagues; the story is "as an
  admin"): other departments get the rows without it. The 3D row label has room for one person with words (measured:
  two need 230+ px, the row header has 144-177 px): an Admin sees whoever is online first + "+N", short words
  ("online", "seen 14:05", "seen 08/12"); the table and the row panel list everyone in full.
- Measured locally (Playwright): Marieke watching Office, Tom logged in from a second browser: table and 3D rows say
  "Marieke (online now)", "Tom (online now)" with a green ring; Lotte and Yasmine (not seen yet): nothing extra;
  5 minutes after Tom closed his browser: "Tom Verhaeghe (last seen 02:13)". Longest 3D label "Lotte (seen 08/12)"
  ends at 533 px, To do starts at 567 px; 720/360 px: table only, no overflow, no sideways scroll.
- Tests: `OfficeTests.Seen_WrittenAtMostOnceAMinute`, `Load_People_OnlineOrLastSeen`, `Seen_FailedWrite_LeavesNothingTracked`,
  `Seen_OnEveryStaffRequest_ShownInListAnd3D`.

## Manual check
- `http://localhost:5180/Admin/Office` as Marieke: her name says "online now"; log in as Lotte in a private window,
  click around → Support shows Lotte "online now"; stop for 5 minutes → "last seen 14:05" (3D: "seen 14:05").
