# Marketing agent: drafts the monthly newsletter for Yasmine  (#102)
Status: done · Area: admin · Tests: full suite

## Goal
A Marketing agent in the app drafts the monthly newsletter from the courses published since the last one, a tip from
a lesson and the real plan prices. Yasmine edits and approves it; only then it goes out (#87). A week later she gets
its numbers and one suggestion. She edits a draft instead of starting from an empty page.
As Yasmine (marketing), I want an agent that drafts the monthly newsletter, so that I edit a draft instead of starting from an empty page.

## Acceptance criteria
1. [x] On or after the first Monday of a month (Brussels), once that month: a draft proposal (`newsletter.send`, Marketing approves) with the courses published since the last newsletter, one tip from a lesson of those courses, and a call to action with the plan prices incl. VAT from `Plans` (never invented).
2. [x] No new course since the last newsletter → no draft; its run log says why.
3. [x] Yasmine (Marketing) or an Admin approves → it goes only to confirmed subscribers, each with the one-click unsubscribe from #87. She can edit the draft first (Admin › Newsletter, filled with the draft).
4. [x] A week after a newsletter went out: one report to Marketing + Admin with sent, unsubscribes since, and one suggestion for next month (rules, not invented). Once per newsletter.
5. [x] MCP for the marketing client: `propose_newsletter` (the same draft, as a proposal) and `newsletter_stats` (sent, unsubscribes per newsletter).
6. [x] Template text; the optional AI polish only rewrites the opening sentence, never prices, course names or numbers. No subscriber address in a draft, report or log.
7. [x] It stands in the office's Marketing room (#105); Dry run works (#100).
8. [x] Tests cover each criterion.

## Affected code
- `Services/Agents/MarketingAgent.cs` (new), `AgentRunner.All`; `Agent.cs` (`Schedule.Today`/`StartUtc`, `AgentContext.SiteUrl`)
- `Services/Approvals.cs` action `newsletter.send`; `Services/Newsletter.cs` (`Draft`, `Problem`, `StatsAsync`; send settles a draft)
- `Pages/Admin/Newsletter` (`?draft=<id>` fills the form); `Pages/Admin/Approvals.cshtml` (edit link text)
- `Api/McpTools.cs`, `Api/McpScopes.cs`, `docs/mcp.md` (marketing tools)
- `Services/Office.cs` (the Marketing room links to Admin › Newsletter; office.js already places every agent)
- Migration: none expected · Security: Marketing/Admin approve; prices only from `Plans`

## Out of scope
- Scheduled sending without approval, A/B tests, open/click tracking, segments.

## Reviews
- Reviewer (Business, 03/12/2026): criteria 1, 2, 4, 5, 7 met; criterion 3 had a double-send gap (stale edit page) and no once-a-month check at approval. Fixed: a decided draft isn't sent from the page; the page settles the draft before any mail (concurrency token); approval fails when a newsletter went out since the draft or nobody is subscribed. Left: none.
- Reviewer (Security, 03/12/2026): authz (Marketing/Admin), hidden `DraftId`, MCP scope, no secrets, no personal data in drafts, logs or reports fine. Left: none (the stale-draft double send is fixed).
- Reviewer (UX, 03/12/2026): draft banner, "Change it first" link and confirm dialog fine. Fixed: page-level test of Send with the draft. Left: the card says "Approved" when n8n then refuses (the approval text says the audit log has it and the agent drafts again).

## Notes
- Decisions by Koze (02/12/2026, #103/#102): agents live in the app as code, draft only, a human approves, templates + optional AI text.
- Decisions while building (autonomous, Koze can change): "first Monday" = on or after it, once a month (F1 may sleep on Monday); "new courses" = published since the last sent newsletter (the first time: the last 31 days); prices in the draft incl. Belgian VAT (21%, home market); Run now / Dry run (a person asks, a demo) draft any day of the month, the schedule waits for the first Monday; a polished opening with a number in it is not used; a waiting or rejected draft = no other one that month, a failed, expired or unsent (n8n) one is drafted again; the lesson comes from the new courses, else from any live course (a new course may have no lessons yet); `propose_newsletter` (MCP) drafts any day too.
- Tests: `MarketingAgentTests` (18 tests: first Monday, before it, Run now any day, draft content + real prices, once a month incl. rejected/expired, nothing new, Brussels day boundary, approve sends to confirmed only, nobody to send to, sent by hand meanwhile, n8n down + drafted again + page reopen, edit page fill + Send settles, stale page, page and approve at once, report a week later once, suggestion rules, polish only the opening, dry run, MCP propose + stats); `OfficeTests` (Marketing room agent); `NewsletterTests` (who sends); full suite 520 green.

## Manual check
- `http://localhost:5180/Admin/Agents` → Marketing agent → Dry run → its log shows the courses, the lesson and "would propose newsletter.send".
- Run now → Approvals: "Send the newsletter" card with the text → Edit → Admin › Newsletter filled → Send → Mailpit.
- Office → the Marketing room has its robot.
