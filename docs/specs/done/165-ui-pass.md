# UI pass from the 09/12 walkthrough  (#165)
Status: done · Area: ui, admin · Tests: unit + full suite + Playwright walkthrough

## Goal
The pages the 09/12 walkthrough flagged become easy to scan and use, with one shared pattern per problem (loopcasts-ui).
As a customer and as Marieke, I want those pages easy to scan and use, so that finding a course, getting help,
following a case and approving a refund take fewer clicks.

## Acceptance criteria
1. [x] People cards: e-mails don't break mid-word, one action style, one department per person visible at a glance
   (by decision D3: still check boxes; radio buttons = Koze's call).
2. [x] People cards: the department checkboxes sit in a fixed grid like a table: straight lines left and right, the
   same columns on every card, nothing shifts with the label length (Koze, 10/12).
3. [x] Invoices & accounts no longer lists every account under the invoices.
4. [x] The admin menu fits at 1280×800 without scrolling; one "Courses" link per meaning; the chat bubble covers no control.
5. [x] Public Courses: search and a level filter, a course shows what is inside it before buying, even card widths.
6. [x] Customer pages (My courses, invoices, account settings) walked as a simulated customer; what is found is fixed.
7. [x] A Playwright walkthrough of the main tasks with click counts before and after (in the spec).
8. [x] 360, 720 and 1280 px: no sideways scroll; keyboard focus visible; tests stay green.

## Affected code
- `Pages/Admin/People.cshtml(.css)` (department grid, e-mail break, outline actions), `Pages/Admin/Invoices.cshtml(.cs)`
  (first 50 + count), `Services/StaffService.cs` Navigation ("Course editor") + `Pages/Admin/Courses.cshtml`,
  `wwwroot/css/site.css` (menu at 1280×800, even course grid, card title link), `Pages/Shared/_Layout.cshtml` (no chat on /Admin)
- `Pages/Courses.cshtml(.cs)` (search + level), new `Pages/Course.cshtml(.cs,.css)` (`/Courses/{id}`), `_CourseCard`
  (title → course page); `_ListSearch`, `_FilterLinks`, `FilterLinks.cs` moved to `Pages/Shared`
- `Pages/My.cshtml` (invoice number = link), Identity `ResetPassword` (e-mail wraps), `ResetPasswordConfirmation` (→ /My)
- Migration: none · Security: search/level = GET parameters checked server-side; the course page shows live courses
  and live lesson titles only (no video, no lesson text)

## Out of scope
- New features; the Office (#162) beyond the chat bubble overlap.

## Reviews
- Reviewer: Blocking: none. Fixed: the search placeholder said "a tool or a topic" but searches titles; the admin
  course page's back link still said "All courses". Done in the close step: the handover linked the spec in done/.
  Left: criterion 1 by D3 (Koze confirms); the ticked-department tint is faint (the tick itself shows it); a
  hand-typed `?level=beginner` filters but marks "All levels" (our links send the exact name); staff who set a
  password also land on /My (D6).

## Notes
- Decisions by default (Koze to confirm):
  - D1 Department checkboxes: a CSS grid with fixed equal columns inside a bordered box (table lines), same on every card.
  - D2 "What's inside" = the course's lesson titles on a course page (public, live courses only), no video.
  - D3 "One department per person": the handbook gives everyone one, but the site stores a list (Admin + another is
    allowed, `SetRolesAsync`) and Koze calls them check boxes (10/12), so they stay check boxes; the grid makes the one
    ticked department visible at a glance (tinted cell). Radio buttons = Koze's call.
  - D4 The chat button is not drawn on /Admin pages (it is for visitors; it covered the 3D toggle and card corners).
    On public pages it floats over the right edge of the content, as before; the footer keeps room for it.
  - D5 Admin "Courses" → "Course editor"; the top bar's "Courses" is the public catalogue.
  - D6 After choosing a password the "Log in" button returns to My courses (the flow is a customer's; staff are agents).
- Tests: 658 green. `UiPassTests`: public search + level (unknown level = all, header counts every live course),
  course page (live course, live lessons in order, draft = 404), Invoices first 50 of each list (newest invoice first,
  active accounts first), chat on /Courses but not on /Admin/People (AppHost, logged-in Admin).
- Walkthrough (`.playwright-mcp/walk165.mjs`, a new customer on a local run with the mock payment; admin tasks by hand):

  | Task | Before (main) | After |
  |---|---|---|
  | Find a beginner n8n course and see its lessons | not possible (scroll 54 cards; lessons only after buying) | 3 clicks |
  | Buy it, choose a password, log in, open lesson 1 | 10 clicks (login lands on Home) | 8 clicks |
  | Open the invoice from My courses on a phone | 1 click after scrolling the table sideways | 1 click |
  | Account settings / reach the contact form | 2 / 1 | 2 / 1 |
  | Admin: reach "Audit log" at 1280×800 | scroll the menu + 1 | 1 |
  | Admin: Invoices & accounts page height | 84,326 px (every account) | 4,408 px (first 50 + count) |
  | Admin: change a department / approve from the Office | 2 / 2 (chat button over the cards) | 2 / 2 |
- 360, 720, 1280 px: People, Invoices, Course editor, Office, Home, Courses (+ filtered, empty), Course page, My,
  Pricing, Contact, Account settings: no sideways scroll (ResetPassword with a long e-mail scrolled 10 px: fixed).

## Manual check
- `http://localhost:5180/Admin/People` at 1280 and 360: the checkbox columns line up on every card.
- `http://localhost:5180/Courses?q=n8n&level=Beginner` → only matching cards; click a title → its lessons + Buy.
- `http://localhost:5180/Admin/Office` at 1280×800: the whole menu shows, no chat button.
