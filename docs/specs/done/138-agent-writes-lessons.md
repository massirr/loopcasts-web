# Content agent writes approved lessons by itself  (#138)
Status: done · Area: admin, customer · Tests: full suite

## Goal
Koze approved 56 outlines (543 lessons) and every lesson stayed "being generated": nothing makes them, and Mark live
(#136) only moved the clicking to him. As LoopCasts staff, I want the content agent to write the lessons of an
approved outline by itself and set them live, so that approving the outline is the only step.

## Acceptance criteria
1. [x] Given an approved lesson outline, then the content agent writes its lessons by itself, about one a minute
   (text from the outline: what it covers, show and tell, an exercise, a key point), and sets each one live.
2. [x] Given a live lesson with a text, when a customer opens it, then the lesson page shows the text.
3. [x] Given the last lesson of a draft course is written, then a "publish?" card waits in Approvals.
4. [x] Given Admin › Office is open, then the course being written is in "Agent working" (lessons written so far),
   the other queued courses are in To do, and the card moves on to Waiting once all lessons are written.
5. [x] Given a dry run or a paused agent, then nothing is written.
6. [x] Tests cover each criterion.

## Affected code
- `Models/Video.cs` (`Text`, `FromOutline`) + migration `AddVideoTextAndOutline` (backfill: lessons matching an
  approved payload), `Services/CourseCatalogue.cs` (`AddDrafts` marks them), `Services/Agents/ContentAgent.cs`
  (`ToWrite`, `WriteLessonAsync`, `Script`), `Services/Agents/Agent.cs` + `AgentRunner.cs` (`WhileWork`,
  `WorkTrigger`), `Services/Office.cs` (cards), `Pages/Lesson.cshtml(.css)`, `Pages/Admin/Agents.cshtml(.cs)`
  (Recent runs), ADR 0006, `docs/architecture.md`
- Migration: yes (two new columns; the backfill only sets `FromOutline` on lessons an approved outline added)
- Security: the agent only writes lessons of an outline a person approved; publishing still needs an approval

## Out of scope
- A real video, an AI-written lesson (the polish prompt is one sentence; a lesson prompt is a later issue).
- Lessons a person adds by hand: they stay "being generated" until Mark live.

## Reviews
- Reviewer (business): ToWrite was per course, so a hand-added, MCP-added or re-recorded lesson in an approved course
  would be written → criteria 1, 3. Fixed: `Video.FromOutline` (set by `AddDrafts`, backfilled from the approved
  payload) + no text yet. The text promised an on-screen build → "In the video we…" + "written by our content agent".
  ADR 0006 item 2 heading and Consequences updated. Left: generic template text accepted for the prototype.
- Reviewer (security): authz, prices and secrets untouched; writes audited (`lesson.written`) → criteria 1, 5.
  Left: F1 sleeps without visitors, so lessons are written only while the site is awake (an open Office tab keeps it
  awake); an event or Run now run can write one extra lesson.
- Reviewer (UX): card accessible and encoded → criterion 2. Fixed: no "working" card while paused; work runs left
  out of Recent runs (Take 30) unless failed, a note points to the audit log. Left: none.
- Reviewer (tests): fixed: hand-added and re-recorded lessons stay, paused board, a written draft's card waits →
  criteria 4, 6. Left: criterion 2 is a source check + Playwright (no page-render test harness in the suite).

## Notes
- Decisions by Koze (04/12): "I don't want to do anything": the agent writes the lessons (approving the outline
  is the approval); publishing a course still needs one approval per course.
- Tests: `AgentWritesLessonsTests` (a lesson a run, live first, hand-added/re-recorded untouched, publish after the
  last lesson of a draft; runner while work waits, dry run, paused; `Script`; Office working/todo/paused/waiting). 536
  green. Playwright on a copy of the local db: the backfill marked 543 lessons, runs a minute apart wrote them.
- Each work run also runs the publish and outline checks (cheap, capped); "N more wait" is logged every minute.

## Manual check
- Office open → within a minute a course card sits in "Agent working" with "n of N lessons written", the content
  light flashes every minute; `/Lesson/<course>/1` of that course shows the text and the player.
- The last lesson of a draft course written → its card moves to Waiting ("publish?").
