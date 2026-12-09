# A course needs a lesson to go live; course changes are audited  (#148)
Status: done · Area: admin · Tests: unit

## Goal
Koze found a live course without lessons (course 61): customers saw an empty course. Going live now needs at least one
lesson, wherever it happens (Admin, MCP, the publish approval), and every course change lands in the audit log.
As a LoopCasts admin, I want a course to need at least one lesson before it goes live, and course changes in the audit
log, so that customers never see an empty course and I can see who changed a course.

## Acceptance criteria
1. [x] Given a course with 0 lessons, when Admin › Course(s) sets it live, then it is refused with a clear message.
2. [x] The same for MCP and for approving a `course.publish` proposal: one rule in `CourseCatalogue`, used by all three.
3. [x] Given a course is added, edited or changes status (any of the three ways), then an audit entry says who did what.
4. [x] Course 61 on live is retired through an audited, idempotent fix that runs on deploy (or the admin), not by hand
   in the database.
5. [x] The imported live courses without lessons stay live (the content agent fills them); the rule only blocks the
   step to live.

## Affected code
- `Services/CourseCatalogue.cs` (`CheckGoLive`, `CheckDelete`, `RetireEmptyTestCourseAsync`), `Pages/Admin/Courses`
  (no status on Add: always draft), `Pages/Admin/Course` (details + lessons, audit `course.changed`),
  `Services/Approvals.cs` (`CheckPublishAsync`: propose incl. MCP `propose_publish_course`, and approve), `Program.cs`
- Migration: none
- Security: the rule is server-side in all three paths

## Out of scope
- Unpublishing the imported courses without lessons.

## Reviews
- Reviewer (Business): one rule (`CheckGoLive`) for Admin, the publish proposal at propose and approve, and MCP via
  the proposal. Fixed: deleting the last live lesson of a live course is refused (`CheckDelete`). Left: the CSV seeder
  can still import a live course without lessons (on a fresh database every catalogue row is new and lesson-less, so
  the rule would make all 60 drafts; it changes only with a reviewed CSV edit in the repo).
- Reviewer (Security): server-side in all paths, no new surface; the start-up fix is guarded by id + title + live +
  0 lessons, idempotent, and now never stops the start (try/catch). Left: none.
- Reviewer (UX): the refusal is visible and says the way out. Fixed: the Add form no longer binds a status; Save
  without a change writes no line and wakes no agent; the audit goes in the same save as the change (lesson add and
  course add: right after, their save is shared with MCP).

## Notes
- Decisions (by default, Koze to confirm): "a lesson" = a LIVE lesson (one still being generated shows nothing to
  customers). A new course is always a draft (Add has no status). Course 61 is retired by a one-time start-up fix
  (id 61 + title + live + no lessons; audit `course.changed` by system); delete the method after it ran. MCP needs no
  own course line: `mcp.call` already logs it.
- Tests: `CourseGoLiveTests` (the rule, Admin details refused/allowed, imported live course keeps its status, Add =
  draft + `course.added`, every change `course.changed` with who and what, no line for no change, the last-lesson
  delete, publish refused at propose and approve, the course-61 fix once and only there); fixtures in
  AuditApprovals/Dashboard/McpScopes/AdminCourses tests got a live lesson. 607 green. Playwright: refused, then live
  after a lesson; delete refused; audit lines; 360 px.

## Manual check
- `http://localhost:5180/Admin/Course?id=<a course without lessons>` → set live → refused with the reason; add a
  lesson → live works; Admin › Audit log shows `course.*` lines with who.
