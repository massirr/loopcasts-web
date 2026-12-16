# Customer can't buy a course they can already watch  (#? — issue not created yet)
Status: done · Area: orders · Tests: full suite

## Goal
A customer who can already watch a course still saw "Buy" and could pay for it a second time; Marieke then had to
refund the duplicate by hand. Now the site shows "Watch lessons" instead and the server refuses the order.
As a customer, I want "Watch lessons" instead of "Buy" for a course I can already watch, so that I never pay twice.

## Acceptance criteria
1. [x] Given I am logged in and can watch a course (own single-course order, subscription or team seat), when I open
   the course list or the course page, then that course shows a "Watch lessons" link (to its lessons) instead of "Buy".
2. [x] Given I can't watch a course, or I'm not logged in, then "Buy" shows as before.
3. [x] Given the order e-mail already has access to the course, when a single-course order for it is posted (logged
   in, as a guest, or a hand-made POST), then the server refuses it: no order, invoice or payment is created.
4. [x] The refusal text is neutral ("Log in to see your courses") and never says which e-mail owns which course.
5. [x] Only access that still runs counts: a refunded order or an expired subscription gives no access, so Buy returns.
6. [x] Tests cover criteria 1–5.

## Affected code
- `Services/CustomerData.cs`: `OpenCoursesAsync` (same `Opens` rule as `/Lesson`) + `LoginEmailAsync`
- `Pages/Shared/_CourseCard.cshtml` (reads `ViewData["OpenCourses"]`), `Pages/Courses.cshtml.cs`, `Pages/Index.cshtml.cs`,
  `Pages/Course.cshtml(.cs)` (`Open`)
- `Pages/Order.cshtml.cs`: refusal via `CustomerData.CanWatchAsync` before any VIES call or save
- Migration: none
- Security: decided server-side from the DB; a logged-in order always uses the login's e-mail

## Out of scope
- Duplicate subscriptions or team plans (later issue).

## Reviews
- Reviewer (business): criteria 1–5 met in code; thin tests for team seat, expiry at Order POST, `/`, the
  coming-soon HTML and invoice count → added. Left: none.
- Reviewer (security): server-side decision from the DB is correct; the text leaks no owner, but accept/refuse on a
  guest POST is an inherent ownership oracle (criteria 3, 4). Left: accepted per Koze's guest decision; no rate limit
  on POST /Order yet.
- Reviewer (UX): "Log in…" misled logged-in customers → they now get "You can already watch this course. Find it
  under My courses." (only their own access). Left: none.

## Notes
- Decisions by Koze (16/12): Watch link (not a label); guests refused with neutral text; single courses only;
  create a user-story issue (GitHub refused it from the cloud session → Koze creates it, spec gets the number).
- Owned course without lessons yet: "In your courses. Lessons coming soon." instead of a Watch link (would 404).
- Source: defence deck, "Limitations" slide.
- Tests: `DuplicatePurchaseTests` (12 tests, 2 on the real app via `AppHost`); `UiPassTests`, `AdminCoursesTests`
  updated for the new page constructors.

## Manual check
- Done 16/12 locally (Playwright, scratch DB): guest buys + mock-pays a course → same e-mail as guest → refused with
  the neutral text, no 2nd order; after login the card and `/Courses/{id}` show "In your courses. Lessons coming soon.";
  with one lesson added both show "Watch lessons", which opens `/Lesson/{id}`.
