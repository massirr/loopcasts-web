# Member watches a lesson with an AI presenter  (#62)
Status: done · Area: ui · Tests: unit

## Goal
A logged-in member opens a lesson of a course they paid for and sees an illustrated AI presenter, the chapters and
the course team. Chapters come from the `Videos` table (#63), so nobody types chapter lists into HTML any more.
As a customer, I want a page per lesson with an AI presenter, chapters and the course team, so that I can see how
LoopCasts lessons will look.

## Acceptance criteria
1. [x] Given a member with an active account for the course (subscription, or single course via `Order.CourseId`),
   when they open a lesson, then they see the presenter, title, "Lesson X of Y", chapters and credits
   ("Edited by Pieter Claes, recorded by Marieke De Smet").
2. [x] Given a visitor who is not logged in, when they open the lesson URL, then they are sent to login.
3. [x] Given a member without an active account for that course (none, other course, expired), when they open the
   lesson URL, then the server shows a no-access message (no lesson data in the page).
4. [x] Given the lesson page, when the member presses play, then an illustrated presenter (SVG/CSS) animates and a
   fake progress bar runs through the chapter timestamps; nothing is stored on the server.
5. [x] Given a lesson that is not live yet, when it is listed or opened, then it shows "Being generated…" with the
   orb loader instead of a play button.
6. [x] No external AI or video service is called (cost €0).
7. [x] /My links to the lessons of each course the member can watch.
8. [x] Tests cover the access rules (criteria 1–3) and chapter parsing.

## Affected code
- `Pages/Lesson.cshtml(.cs)` + `Pages/Lesson.cshtml.css` (CSS isolation; presenter, orb, fake playback inline script)
- `Services/CustomerData.cs`: `Subscription.Opens` (active today + covers the course) and `CanWatchAsync`, also used by /My
- `Services/CourseCatalogue.cs`: `ParseChapters`
- `Pages/My.cshtml(.cs)`: "Lessons" list of courses the member can open
- Migration: none
- Security: access checked server-side on every request; course id from the URL never trusted

## Out of scope
- Real video playback, voice, Vimeo, public preview lessons, watch progress.

## Reviews
- Reviewer (Business): Criteria 1–8 are met by the diff, and the tests cover the access rules and chapter parsing. Nothing from Out of scope was built. Left: criterion 5 (not-live lesson) is only covered by the manual check. Fixed: criterion 2 now has a test that `LessonModel` carries `[Authorize]`.
- Reviewer (Security): Access is checked on every request and prices are not involved. The page loads no lesson data when the member has no access. Output is encoded and nothing external is called. Left: none.
- Reviewer (UX): The page follows loopcasts-ui (tokens, reduced motion, stacked layout under 720px, visible focus). Left: the fake progress bar is not announced to screen readers.

## Notes
- Decision by agent, Koze to confirm: one page `/Lesson/{courseId}/{n}` shows lesson n plus the lesson list of the
  course (no separate list page).
- Decision by agent, Koze to confirm: no access shows a friendly no-access message (HTTP 403) with a link to
  Pricing; an unknown course or lesson number is a plain 404. A 403 for an existing course leaks nothing that
  /Courses doesn't already show.
- Decision by agent, Koze to confirm: Admins may view every lesson (to check what members see).
- Decision by agent, Koze to confirm: draft courses are 404 for members; retired courses stay open for owners.
- Decision by agent, Koze to confirm: "recorded by" uses `Course.Instructor` (default Marieke De Smet); "Edited by Pieter
  Claes" is fixed text. Fake playback runs any lesson in about 20 seconds.
- Tests: `LessonPageTests` (9 tests). Checked in a browser at 1280px and 360px (no sideways scroll), 403 for another course.

## Manual check
- `http://localhost:5180/Lesson/1/1` logged out → login page.
- Log in as a member with a subscription → /My → "Lessons" → lesson page with presenter, chapters, credits; press
  play → presenter animates, bar runs through the chapters.
- Same URL for a course the member has no account for → no-access message.
- A lesson with status "being generated" → orb loader, no play button.
