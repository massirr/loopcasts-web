# Staff add courses and lessons through an MCP server  (#84)
Status: done · Area: admin · Tests: full suite

## Goal
Pieter adds a course or a lesson by asking an AI assistant (Claude Desktop, Claude Code, n8n) instead of filling in
forms. The site offers an MCP server at `/mcp` with the same rules as Admin → Courses, so nothing can be added that the
admin page would refuse.
As LoopCasts staff, I want to add courses and lessons through an AI assistant, so that catalogue work needs no form-filling.

## Acceptance criteria
1. [x] Given the right key (header `X-LoopCasts-Mcp-Key` = setting `Mcp:Key`), when a client lists tools, then it sees `list_courses`, `add_course`, `add_video`.
2. [x] Given no key, a wrong key or no `Mcp:Key` configured, when a client calls `/mcp`, then 401 and nothing changes.
3. [x] Given `add_course`, then the course is a **draft** with the chosen level; a duplicate title or unknown level is refused with a clear message.
4. [x] Given `add_video`, then the Admin → Course rules apply (duration, chapters, free position), the totals are recalculated and the course is marked edited in the admin.
5. [x] The rules live in one shared place used by the admin page and the MCP tools.
6. [x] Tests cover criteria 1–5.

## Affected code
- `Services/CourseCatalogue.cs`: `CheckCourseAsync`/`AddCourseAsync`/`CheckLesson`/`AddLessonAsync`/`NextPosition`
- `Pages/Admin/Course.cshtml.cs`, `Pages/Admin/Courses.cshtml.cs` use them
- New `Api/McpTools.cs`; `Program.cs` (stateless MCP at `/mcp`, endpoint filter = key check); `AutomationApi.SecretMatches` shared
- Package: `ModelContextProtocol.AspNetCore` (approved by Koze)
- Migration: none
- Security: constant-time key compare; no key configured = closed; publishing stays a human step

## Out of scope
- Publishing, deleting or editing lessons through MCP; OAuth logins.

## Reviews
- Reviewer (Business): chapter errors collapsed to the first one on the admin page (regression) → criteria 4, 5. Fixed + test. Endpoint 401 only unit-tested → criterion 6: checked by hand on the running app (POST 401/200; GET/DELETE not mapped in stateless mode). Left: duplicate-title race (as before), title not echoed trimmed on a failed post.
- Reviewer (Security): set Stateless explicitly, cap chapters (4000 chars, also on the admin form), strict level parsing ("Beginner,Advanced" refused) → criteria 2, 3, 4. All fixed. Left: no rate limit on key guessing (same as N8n:Secret).
- Reviewer (UX): only the chapter-error regression → fixed. Left: none.

## Notes
- Decisions by Koze (29/11): official C# SDK; auth = secret API key (like `N8n:Secret`).
- Tests: `McpToolsTests` (17: tool names, key check, add_course draft/duplicate/level, add_video rules/totals/admin flag/unknown course), `AdminCoursesTests.AddLesson_TwoBadChapterLines_BothShown`. Full suite 299 green.
- Endpoint checked by hand on a DB copy: no/wrong key 401, right key → 3 tools; add_course + add_video + list_courses OK.

## Manual check
- `dotnet user-secrets set "Mcp:Key" "<random>"`, `dotnet watch`.
- `curl -X POST localhost:5180/mcp` without key → 401.
- Claude Code: see `docs/mcp.md`
  → "add a beginner course 'Test MCP' and a lesson 05:30" → `http://localhost:5180/Admin/Courses` shows the draft with 1 lesson.
