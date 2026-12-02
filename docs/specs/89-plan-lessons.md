# My courses links to lessons (#89)
Status: in progress · Area: ui · Tests: unit + full suite

## Goal
A customer who bought a course must always find its lessons (and the presenter from #62) from My courses, or see
plainly that they are not ready yet. No dead clicks, so no "where are my videos?" e-mails to Lotte.
As a customer who bought a course, I want each plan on My courses to take me to its lessons or tell me they are not
ready yet, so that I am never left clicking something that does nothing.

## Acceptance criteria
1. [ ] Given an active plan for a course with lessons, when I open My courses, then its card has a "Watch lessons"
   link to lesson 1 of that course (`/Lesson/{courseId}/1`).
2. [ ] Given an active plan for a course without lessons, when I open My courses, then its card says
   "Lessons coming soon" and has no link.
3. [ ] Given a plan that covers several courses (all-access, team), when I open My courses, then every course with
   lessons is still reachable (the Lessons section as today).
4. [ ] Given an ended plan, when I open My courses, then its card shows no watch link.
5. [ ] Given a course with lessons, when I look at its card on Courses, then the video count equals its number of
   lessons; without lessons the CSV number is shown, as today.
6. [ ] The link uses the lesson page's access rule (`CustomerData.CanWatchAsync` / `Subscription.Opens`), so it
   never leads to "no access".
7. [ ] Tests cover criteria 1, 2, 4, 5 and 6.

## Affected code
- `Pages/My.cshtml(.cs)`: per-plan lesson state on the card (to confirm)
- `Services/CustomerData.cs`: one place that answers "which course does this plan open, and can it be watched" (to confirm)
- `Services/CourseCatalogue.cs` `Recalculate`: video count from lessons (to confirm, may already be right)
- Migration: none
- Security: link only for the logged-in customer's own plans; same rule as `/Lesson` (no second copy of the rule)

## Out of scope
- Generating lessons for catalogue courses (that is the content agent, #100).
- Changing the lesson page itself.

## Reviews
- Reviewer (business/security/UX): all 7 criteria met; access rule shared with /Lesson, no new data exposure.
  Fixed: aria-label per card link, all-courses link says "Choose a lesson". Left: video count becomes empty after
  the last lesson of a course is deleted (existing #78 behaviour).

## Notes
- Decisions by Koze: from the issue; "we fix the videos first" (#103).
- Root cause (bugs): plan cards said nothing about lessons; the only way in was the Lessons list, hidden when empty.
  The rule now lives in `CustomerData` (`WatchableAsync` + `Subscription.LessonsOn`), shared by card and list.
- Tests: `LessonPageTests` (5 new: Card_*); criterion 5 already covered by `AdminCoursesTests` (Recalculate).

## Manual check
- Seed: as Admin, add 2 lessons to one course in `http://localhost:5180/Admin/Courses`; buy that course and one
  course without lessons as a test customer (mock payment in Development).
- `http://localhost:5180/My` → course with lessons shows "Watch lessons" → opens `/Lesson/{id}/1` with the presenter.
- Same page → the other course shows "Lessons coming soon", nothing clickable.
- `http://localhost:5180/Courses` → the course with 2 lessons shows "2 videos".
