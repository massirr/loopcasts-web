# Admin dashboard and navigation by department  (#92)
Status: done · Area: admin · Tests: unit + full suite

## Goal
The admin opens on a visual overview instead of plain lists: tiles with numbers and a small trend, a "needs
attention" list and a side navigation grouped by department. Each employee sees only their own parts (#90).
As Marieke (and each employee for their department), I want the admin to open on a visual overview with clear
navigation, so that I see at a glance what needs attention and reach every part in one click.

## Acceptance criteria
1. [x] `/Admin` is a dashboard for every staff member. Tiles show a number and a small trend (inline SVG, last 6
   months, or "vs last month"): income this month, active members, new orders, approvals waiting, courses without
   lessons, agents (running / failing, link to Admin › Agents; the 3D office comes in #105). A tile is shown only to
   people whose department may open the page it links to; a tile whose data doesn't exist yet (tickets) isn't shown.
2. [x] A side navigation grouped by department (Overview, Finance, Customers and support, Content, Marketing,
   People and security) replaces the link row on every admin page. It shows only what the user may open; an empty
   group isn't shown. Below 720px it collapses into one menu button.
3. [x] "Needs attention": approvals waiting for my department and failing agents (tickets #96 and mismatches #97 add
   theirs later). Each item links straight to the item. Nothing waiting = a short "All clear" line.
4. [x] Orders, Invoices and Courses get a search box, filter chips (status) and status badges; filters are GET
   parameters (shareable links), checked on the server.
5. [x] Follows `loopcasts-ui` (own CSS, no Bootstrap, no chart library). Charts are inline SVG with a text
   alternative.
6. [x] Keyboard and screen reader: headings, landmarks (`nav` with a label), tiles are links with text, the current
   page marked with `aria-current`.
7. [x] Tests: the numbers behind the tiles (month boundaries in Brussels time), who sees which tile and nav group,
   needs-attention items, list filters.

## Affected code
- `Pages/Admin/Index` (dashboard) + `Services/Dashboard.cs` (tiles, needs attention, Brussels months, sparkline points)
- `Services/StaffService.cs`: `Navigation` + `NavigationFor`, `/Admin/Index` for every department, `Home` = dashboard
- `Pages/Admin/_ViewStart` + `_AdminLayout` (the nav is drawn once) + `_AdminNav` (grouped side nav, `<details>` < 720px)
- `Pages/Admin/Orders`, `Invoices`, `Courses` + `_ListSearch`, `_FilterLinks`, `FilterLinks.cs`; `Input.Search`
- `wwwroot/css/site.css` (side nav, filter links; `.subnav` removed); migration: none
- Security: tiles, nav and attention from `StaffService.MayOpen` / `Approvals.ListAsync` / `AgentRunner.MayManage`;
  filters allowlisted in each page model (unknown = all), search trimmed and capped (100)

## Out of scope
- Tickets (#96), payment mismatches (#97), the 3D office (#105).

## Reviews
- Reviewer (Business): all 7 criteria met; one crash risk on future-dated rows (fixed: month queries have an upper
  bound, tested) and a UTC-vs-Brussels date mismatch on invoice dates. Left: Invoice.IssuedOn (and the other business
  dates: expiry, seats) are UTC dates app-wide, so an invoice paid 00:00-02:00 Brussels on the 1st counts in the
  previous month (follow-up: one change for all business dates); no trend on the Approvals, Courses and Agents tiles.
- Reviewer (Security): tiles, nav, attention and filters authorised and validated server-side; nothing leaks to a
  department that can't open the page. Left: `%` and `_` in a search are LIKE wildcards (harmless, same rows).
- Reviewer (UX): follows loopcasts-ui; labelled nav, `aria-current`, hidden sparkline text, no sideways scroll.
  Left: the search box has a visually-hidden label and a placeholder (shortened on Invoices).

## Notes
- Decisions by Koze: teacher feedback 02/12/2026 ("lists are not visually appealing and not easy to navigate");
  Marieke is the main user and sees everything.
- Tests: `DashboardTests` (9): tiles per department, Brussels month boundary (23:30 UTC on 30/11 = December),
  future-dated rows ignored, needs attention per department, sparkline points, nav per department + every admin page
  in the nav, Orders/Invoices/Courses filters. `StaffTests`: Home = dashboard. Full suite 376 green.
- Manual check done 02/12/2026: Marieke 1320 (6 tiles, all groups but Marketing), Lotte 360 (5 tiles, menu button,
  Courses 403), 720/721 switch, filters combine, Courses tile opens `?status=bare`, keyboard order header → nav → page.

## Manual check
- `http://localhost:5180/Admin` as Marieke → all tiles, side nav with every group → each tile opens its page.
- As Lotte → only Orders / Invoices / Approvals / Agents tiles and her groups; `/Admin/Courses` still 403.
- `/Admin/Orders?status=unpaid&q=…` → filtered list, chip marked; 360/720/1320 no sideways scroll; nav menu < 720px.
