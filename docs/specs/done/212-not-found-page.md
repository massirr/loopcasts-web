# Wrong links show a friendly not-found page instead of a blank one  (#212)
Status: done · Area: ui · Tests: full suite

## Goal
A wrong link or a course that is gone ends on an empty white page, so a customer is stuck and mails support. After
this, every empty error status on a page shows a short LoopCasts page with a way back.
As a visitor or customer, I want a friendly "page not found" page, so that I'm never stuck on a blank screen.

## Acceptance criteria
1. [x] Given a page that doesn't exist, or a course id that doesn't exist / isn't live, when I open it, then I get
   status 404 with a LoopCasts page: what happened + links to the home page and the courses.
2. [x] Other empty error statuses on pages (e.g. 400, 405) get a short LoopCasts page with their real status code.
3. [x] The JSON endpoints (`/api/...`, `/mcp`, `/webhooks/...`) keep their own responses: no HTML added.
4. [x] Pages that already render their own error body (the 403 "no access" lesson page) are unchanged.
5. [x] Tests cover criteria 1–4 on the real app.

## Affected code
- `Program.cs`: `UseStatusCodePagesWithReExecute("/Status/{0}")` inside `UseWhen` (skips `/api`, `/mcp`, `/webhooks`
  and paths with a file extension)
- `Pages/Status.cshtml(.cs)`: 404 / 429 / generic copy, `noindex`, real status kept (also when opened directly)
- Migration: none
- Security: only the (clamped) status code is shown; no request details; `NoStore`

## Out of scope
- Error pages for 500s (already `/Error` outside Development).

## Reviews
- Reviewer (business): criteria 1–5 met. Left: a re-executed PUT/DELETE/PATCH error stays blank (the site has no
  such page forms).
- Reviewer (security): nothing echoed, status clamped, JSON paths skipped; `/Status/{code}` crawlable → `noindex`
  added. Missing files (`/css/x.css`, `/wp-login.php`) stay a bare 404 (no full page on F1). Left: none.
- Reviewer (UX): generic copy was wrong for 429 → own 429 text, neutral generic text. Left: none.

## Notes
- Decisions by Koze: act autonomously (16/12); scope from the defence deck's limitations.
- Tests: `NotFoundPageTests` (12 cases, all on the real app via `AppHost`).

## Manual check
- Done 16/12 locally (Playwright, 1200px + 360px, no sideways scroll): `/Courses/999999` → 404 page.
- `http://localhost:5180/nope` → 404 page with links home and to the courses.
- `http://localhost:5180/Courses/999999` → same page, status 404.
- `http://localhost:5180/api/public/nope` → no HTML.
