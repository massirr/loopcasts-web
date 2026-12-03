# Coder agent: GitHub board and app signals → issue proposals for Tom  (#106)
Status: done · Area: admin · Tests: full suite

## Goal
A coder agent in the app watches the app's own signals and the GitHub repo/board, and proposes board changes (new
issue, move a card to Done, close a duplicate or stale issue). Tom (IT) or an Admin approves; only then the site does it
on GitHub. Bugs and follow-ups reach the backlog without anyone typing them over.
As Tom and Marieke, I want the coder agent to propose issues and board changes, so that the board stays tidy by itself.

## Acceptance criteria
1. [x] Runs daily and on events: an agent run failed, the security check has a High finding, a ticket looks like a bug, the Stripe sync failed.
2. [x] Proposes (department IT, Admin may approve): **new issue** (user-story format, labels, link to the source), **move card to Done** (its issue is closed), **close duplicate or stale issue** (with reason). Never closes an item referenced in #103.
3. [x] Reads issues through GitHub's MCP server when `Agents:Mcp:github:*` is set, else the REST API (public repo: works without a token).
4. [x] An approved proposal runs on GitHub with `GitHub:Token` (never logged); the issue link goes into the audit log. The check runs again first (e.g. the issue is already closed → refused).
5. [x] Duplicate guard: no new-issue proposal when an open issue already has that title or source.
6. [x] No personal data in issue texts (public repo): only internal ids, agent keys, rule names and admin links.
7. [x] Without `GitHub:Token` it still runs: what it would propose goes to its run log only (like a dry run).
8. [x] It stands in the office's Coder room (#105/#123).
9. [x] Tests cover each criterion (GitHub faked).

## Affected code
- `Services/Agents/CoderAgent.cs` (new: the run, `ProblemsAsync`, the github.* checks and `After`s)
- `Services/GitHub.cs` (new: REST issues, GraphQL board, writes) · `Program.cs` (typed HttpClient) · `appsettings.json` (`GitHub:Repo`, `GitHub:Project`)
- `Services/Agents/Agent.cs` (`OnEvents`, `Trigger`, `ReadGitHubAsync`, `Signal`), `AgentRunner.cs` (registered; `AgentFailed` after a failed run is saved), `McpReader.cs` (`Configured`)
- `Services/Approvals.cs` (3 actions) · event raisers: `SecurityAgent.cs` (`SecurityHigh`), `Finance.cs` `FinanceSyncService` (`StripeSyncFailed`), `CustomerServiceAgent.cs` (`TicketNew`, now `OnEvents`)
- Migration: none · Security: token only from settings, only in the Authorization header

## Out of scope
- Writing code or opening PRs; labels/milestones management; other repos or boards.

## Reviews
- Reviewer (business): criteria 1-9 built. Fixed after review: an MCP or REST answer it can't fully read now falls back (or proposes nothing) instead of counting issues as stale (1); a close checks its reason again at approval: stale = untouched since, duplicate = the older issue still open with the same title (2); tests for the MCP shapes, GitHub down and event runs (8). Left: the runner's `AgentFailed` raise is not tested end to end (a background run on the shared test connection is unsafe); a problem fixed and closed within 7 days is proposed again while its signal lasts.
- Reviewer (security): no token, personal data or #103 leak found; agents only propose and a person approves. Fixed: an event run without a problem doesn't read GitHub (a /Contact spammer can't burn the 60 reads an hour as easily); a token that can't read the board is logged in the run. Left: a classic token may be needed for a user's Projects v2 (check in the token run); a close whose PATCH fails after its comment comments twice on the retry.
- Reviewer (UX): no new pages. Fixed: the approve message says the site now checks GitHub and does it, the result is in the audit log; unexpected GitHub answers are audited, never a 500 (3, 4). Left: the approver sees an `After` refusal in the audit log, not on the Approvals card (as `order.markpaid`).

## Notes
- Decisions by Koze: the coder agent proposes, Tom/Marieke approve (#103, 02/12/2026); token `GitHub:Token` (fine-grained: issues + projects on this repo; a user's Projects v2 may need a classic token with `public_repo` + `project`).
- Decisions while building (autonomous, Koze can change): no token = run-log only (criterion 7); issue texts = ids, keys, rule names and links only, never ticket text, exception messages, names or e-mails; security findings → High only, rule name only (details stay in the app); stale = open, no update for 60 days, not in #103.
- Tests: `CoderAgentTests` (22: user stories without personal data, bug words EN/NL/FR, a run's proposals and the 5-a-run cap, never roadmap items, no token = log only, approve = created with the token in the header only, checks again at approval incl. the close reason, GitHub down, event run without problems, MCP shapes, events and the security signal), `OfficeTests` (the coder room). Full suite 482 green.
- Manual check: the 09:00 run on the local db (no token) read the real public repo and logged "Would propose github.issue security:high"; the real open issues parse with the strict reader. The dry run and office view behind the login weren't clicked through (the seed passwords stay with Koze); the token run waits for `GitHub:Token`.

## Manual check
- `http://localhost:5180/Admin/Agents` (as Marieke) → Coder agent → Dry run → its log lists proposals from local signals (no token set).
- Office → the Coder room has its robot.
- With a token (Koze): Run now → Approvals shows "Create GitHub issue …" → approve → the issue exists on GitHub, audit has its link.
