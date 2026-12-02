# Content agent drafts lessons for courses without lessons, Pieter approves  (#100)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Pieter stops writing lesson lists by hand for empty courses: the Content agent drafts them, he only approves.
As Pieter (editing, catalogue), I want an agent that fills courses without lessons with draft lessons (title,
duration, chapters, a short presenter script), so that every course a customer can buy has lessons to open.

## Acceptance criteria
1. [x] Daily (and on Run now) the Content agent finds the courses without lessons and makes **one proposal per
   course** with lessons that match the course (title, level) and its catalogue video count and length (none known
   → 4 lessons of 6 min). At most 5 courses per run, live ones first. A course with a pending (or declined this
   week) proposal gets no second one. Dry run = the same check, the lessons it would propose in the run log, no proposal.
2. [x] Pieter (Content) or Admin approves per course in Admin › Approvals: the site re-checks (course still empty,
   lesson rules of #63) and adds exactly the approved lessons; they open on the lesson page with the presenter (#62).
   Approved twice / course filled meanwhile → nothing added.
3. [x] Afterwards the course's video count and duration equal its real lessons (#89 card count).
4. [x] The agent never publishes a draft course and never edits a live course's existing lessons (publishing stays
   a human step, #84).
5. [x] Text = template filled with course data; the optional AI polish (Claude, #104) rewrites the reason Pieter
   reads and falls back to the template. Lesson titles and chapters stay template (predictable, checkable).
6. [x] Unit tests for who gets picked, what is proposed, approval and its re-check; docs updated.

## Affected code
- `Services/Agents/ContentAgent.cs` (`Outline`, `PerRun`), `Services/Approvals.cs` (action `course.lessons`, `Details`,
  `ProblemAsync`), `Services/CourseCatalogue.cs` (`LessonDraft`, `CheckDrafts`, `AddDrafts`)
- `Services/Agents/Agent.cs` + `AgentRunner.cs` (dry run), `Pages/Admin/Agents` (Dry run), `Pages/Admin/Approvals` (list)
- Migration: none
- Security: agent only proposes (ADR 0006); Content + Admin approve; the site re-checks at approval

## Out of scope
- Real videos or recordings; editing lessons of courses that already have some; the 3D office (#105).
- A presenter script field (no column yet: the chapters are the outline the presenter follows); an MCP
  `propose_*` tool for lessons (the content client already adds lessons with `add_video`, #84).

## Reviews
- Reviewer (business): criteria 1-4, 6 met, ADR 0006 respected. Fixed: dry run now runs the real check and logs the
  lessons; a position clash on approval gives a message, not a 500. Left: polish covers the reason only (criterion 5
  reworded); unknown catalogue length shows 4 lessons / 24 min on a live course (marked "being generated").
- Reviewer (security): nothing found (untrusted payload, 4000-character limit, encoding, Dry run access).
- Reviewer (UX): nothing found. Blocking: none. Left: a dry run still uses the AI polish when a key is set.

## Notes
- Decisions by Koze (02/12/2026, #103): agents live in the app as code, draft only, a human approves, templates +
  optional AI text; one approval per course (issue text).
- Tests: `ContentLessonsTests` (outline, picking + PerRun, approve once + re-check, dry run, bad payloads) and the
  #104 Content agent test adjusted; full suite 425 green. Manual check done locally as Pieter.
- Branch stacked on #97 (GitHub Actions outage kept #117 from merging); rebased onto main once #97 is in.

## Manual check
- `http://localhost:5180/Admin/Agents` as Pieter → Content agent → Dry run: lists the empty courses and the lessons
  it would propose → Run now → Admin › Approvals shows one proposal per empty course → approve one → Admin › Courses:
  the course has those lessons, card count matches → `/Lesson/{id}/1` opens with the presenter → Run now again: no
  new proposal for that course.
