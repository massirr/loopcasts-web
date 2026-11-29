# Admin changes a course's status and level  (#78)
Status: done · Area: admin · Tests: full suite

## Goal
A course Pieter adds as a draft can go live (and an old one can be retired) from Admin → Course, without a developer.
Once staff change a course in the admin, the start-up catalogue import no longer overwrites it.
As LoopCasts staff (Pieter), I want to change a course's status and level in Admin → Courses, so that a draft can go on
the site and an old course can be retired without a developer.

## Acceptance criteria
1. [x] Given an admin on Admin → Course, when they change status or level and save, then it is saved and /Courses shows (live) or hides (draft, retired) the course right away.
2. [x] Given a course from the catalogue CSV, when an admin changes it (status, level or lessons), then the next start-up import leaves that course alone.
3. [x] Only "draft", "live", "retired" and the three levels are accepted (server-side); non-admins are refused (`/Admin` folder).
4. [x] A retired course that someone bought stays on the buyer's "My courses".
5. [x] Tests: status change shows/hides on /Courses; import keeps the admin's change; invalid status refused.

## Affected code
- `Models/Course.cs`: `EditedInAdmin`; migration `AddCourseEditedInAdmin` (sets it for courses that already have lessons)
- `Pages/Admin/Course.cshtml(.cs)` + `Course.cshtml.css`: "Course details" form (level, status, one row); lessons also set the flag
- `Data/CourseCsvImporter.cs`: skip courses with `EditedInAdmin` (replaces the "keep lesson totals" rule)
- `Services/CustomerData.cs`: no change; it reads the course through the order, no status filter (test added)
- Security: `/Admin` folder policy; only `Input` DTO bound

## Out of scope
- Renaming a course (orders show the title), deleting a course, price per course (#68: by level).

## Reviews
- Reviewer (business, security, UX): authz + CSRF fine, handler params (no over-posting), status whitelist, migration safe. Fixed: missing/garbage level saved as Beginner (now `CourseLevel?`, refused), stale texts after deleting the last lesson, a log line for courses the import skips, architecture map, next free position after a refused save. Left: a CSV fix no longer reaches a course changed in the admin (by design, logged at start-up); no way to hand a course back to the CSV (reset the flag in the database).

## Notes
- Decisions (Claude; Koze reviews): one flag per course instead of per field; once edited in the admin, the CSV no longer touches that course.
- Tests: `AdminCoursesTests` (+9: status shows/hides on /Courses, unknown status or level refused, import leaves admin-changed course alone, retired course stays on My courses); suite 279 green. Browser on a throwaway db: draft → live → on /Courses.

## Manual check
- Admin → Courses → add "Test course" (draft) → open → set status live → `/Courses` shows it → retired → gone.
