# Staff manage courses and lessons in the admin panel  (#63)
Status: done · Area: admin · Tests: full suite

## Goal
Pieter keeps the catalogue in the site instead of Excel: he adds a course and its lessons (title, position, duration,
chapters, status), and the course's video count and total duration follow from its lessons, no hand-added totals.
As LoopCasts staff (Pieter), I want to add a course and its lessons in the admin panel, so that I no longer keep the
catalogue in Excel, add up durations by hand, or mail Tom to copy-paste a page per video.

## Acceptance criteria
1. [x] Given an admin, when they open Admin → Courses, then they see all courses (any status) with level, status, number of lessons and total duration.
2. [x] Given an admin, when they add a course (title, level, status), then it is saved and listed; a duplicate title is refused.
3. [x] Given an admin, when they add a lesson (title, position, duration mm:ss, chapters as "mm:ss Title" lines, status Live / Being generated), then it is saved and the course's video count and total duration are recalculated from its lessons.
4. [x] Given invalid input (empty title, bad duration, bad chapter line, chapter past the end, duplicate position), when they save, then the form shows the error server-side and nothing is saved.
5. [x] Given an admin, when they delete a lesson, then the course totals are recalculated.
6. [x] Given a non-admin, when they open or post to Admin → Courses, then access is refused.
7. [x] Given a course from the catalogue CSV without lessons, then it keeps its CSV totals; once it has lessons, the next start-up import does not overwrite the lesson totals.
8. [x] Tests: chapter parsing, totals from lessons, validation, import keeps lesson totals.

## Affected code
- `Models/Video.cs` (new) + `Course.Videos`; migration `AddVideos` (skill `ef-migration`)
- `Pages/Admin/Courses.cshtml(.cs)` (list + add course), `Pages/Admin/Course.cshtml(.cs)` (lessons: add, delete), `_AdminNav`
- `Services/CourseCatalogue.cs`: duration + chapter rules, `Recalculate`
- `Data/CourseCsvImporter.cs`: keeps video count + duration of courses that have lessons
- Security: `/Admin` folder is `AdminOnly`; every POST validated server-side; antiforgery

## Out of scope
- Uploading video files, Vimeo, editing a lesson in place (delete + add again), deleting courses (orders refer to them), course price (by level, #68).

## Reviews
- Reviewer (business, security, data, UX): admin-only on all handlers, delete scoped to the course (IDOR test), only `Input` bound, migration only creates `Videos`. Fixed: duration overflow (hours max 2 digits), stale totals after deleting the last lesson (now null), test for criterion 6, concurrent duplicate position → field error instead of 500. Left: the start-up import still overwrites Level/Status/Price of CSV courses (harmless: no course edit yet; keep them when course edit is built); totals under 30 s round to 0 min.

## Notes
- Decisions (Claude, working autonomously; Koze reviews): editing a lesson = delete + add again; no course delete; lessons count in the totals whatever their status.
- Tests: `AdminCoursesTests` (25 cases: duration, chapters, totals, add/validation, delete scope, last-lesson delete, import keeps totals, admin folder); suite 270 green.
- Checked in a browser on a throwaway database with a temporary admin: add course → add lesson → 1 video, 6 min; duplicate position + late chapter refused; no sideways scroll at 360px.

## Manual check
- `http://localhost:5180/Admin/Courses` as admin → add course "Test course" → open it → add lesson "Intro", 1, 05:30, chapters "00:00 Hello\n02:10 Setup" → list shows 1 lesson, 6 min.
- Same URL logged out / as member → login / access denied.
