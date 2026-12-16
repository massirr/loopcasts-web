# Customer can't buy a course they can already watch  (#? — issue not created yet)
Status: in progress · Area: orders · Tests: full suite

## Goal
A customer who can already watch a course still sees "Buy" and can pay for it a second time; Marieke then has to
refund the duplicate by hand. After this, the site shows "Watch lessons" instead and the server refuses the order.
As a customer, I want "Watch lessons" instead of "Buy" for a course I can already watch, so that I never pay twice.

## Acceptance criteria
1. [ ] Given I am logged in and can watch a course (own single-course order, subscription or team seat), when I open
   the course list or the course page, then that course shows a "Watch lessons" link (to its lessons) instead of "Buy".
2. [ ] Given I can't watch a course, or I'm not logged in, then "Buy" shows as before.
3. [ ] Given the order e-mail already has access to the course, when a single-course order for it is posted (logged
   in, as a guest, or a hand-made POST), then the server refuses it: no order, invoice or payment is created.
4. [ ] The refusal text is neutral ("Log in to see your courses") and never says which e-mail owns which course.
5. [ ] Only access that still runs counts: a refunded order or an expired subscription gives no access, so Buy returns.
6. [ ] Tests cover criteria 1–5.

## Affected code
- `Pages/Shared/_CourseCard.cshtml`, `Pages/Course.cshtml(.cs)`, `Pages/Courses.cshtml.cs` (to confirm)
- `Pages/Order.cshtml.cs` → server-side refusal (to confirm)
- One access check reused by both, probably next to the one `/Lesson` already uses (to confirm)
- Migration: none
- Security: decided server-side from the DB, never from the browser; no ownership leak in the refusal text

## Out of scope
- Duplicate subscriptions or team plans (later issue).

## Reviews
<!-- closing lines of agent `reviewer`; only reviews that ran -->

## Notes
- Decisions by Koze (16/12): Watch link (not a label); guests refused with neutral text; single courses only;
  create a user-story issue (GitHub refused it from the cloud session → Koze creates it, spec gets the number).
- Source: defence deck, "Limitations" slide.
- Tests: (to fill)

## Manual check
- `http://localhost:5180/Courses` logged out → every course shows Buy.
- Log in as a customer with one bought course → `/Courses` and `/Courses/<id>` show "Watch lessons" for that course,
  Buy for the others; the link opens its lessons.
- Logged out, `/Order?plan=single&course=<id>` with that customer's e-mail → refused with the neutral text, no new
  order in Admin.
