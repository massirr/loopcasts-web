# MCP: same actions as the agents, scoped keys  (#93)
Status: done · Area: infra · Tests: unit + full suite

## Goal
Outside AI clients (Claude Code, Claude Desktop, n8n's MCP Client Tool) work with the business data under the same
rules as the in-app agents: each client has its own key and a fixed list of tools for its department, reads only
what that department needs, and changes nothing directly: a change is a proposal a person approves (#91).
As LoopCasts staff using AI agents, I want the MCP server to offer the same read and propose actions as the in-app
agents, each client with its own key and scope, so that an outside AI follows exactly the same rules and approvals.

## Acceptance criteria
1. [x] One key per client scope: `customer-service`, `finance`, `content`, `marketing`, `security`, `coder`, each
   with a department and a fixed list of tools (one map in code). Keys only in user-secrets / App Service settings
   (`Mcp:Clients:<scope>:Key`); a new key = a settings change, no code change. No key set = that client is off.
2. [x] A client only sees its own tools (`tools/list`). Calling a tool outside its scope is refused ("Forbidden",
   the MCP error result; JSON-RPC has no HTTP status per tool) and audit-logged (`mcp.refused`). A wrong key = 401.
3. [x] One action catalogue: propose tools call the same `Approvals` catalogue as the agents (#91/#104); the
   proposer is `mcp: <scope>`, taken from the key, never from the client's input. Read tools share their queries
   with the site (no logic twice).
4. [x] Read tools now: `income_summary` (finance), `list_members` (customer-service only), `courses_without_lessons`
   (content), `list_courses` (every scope, public data). Propose tool now: `propose_publish_course` (content).
   `add_course` / `add_video` (#84) stay, content only.
5. [x] Every call is audit-logged: scope, tool, arguments (never the key), result in a few words.
6. [x] `docs/mcp.md`: a tool table per scope, how to connect Claude Code and n8n's MCP Client Tool. A DocsTests check
   keeps the table in sync with the code map.
7. [x] Stays stateless HTTP on F1. Tests: scope filtering, refusal + audit, proposer from the key, read results.

## Affected code
- `Api/McpScopes.cs` (new): scope → tools map, key → scope, list/call filters, audit; `AddLoopCastsMcp` /
  `MapLoopCastsMcp` (used by `Program.cs` and the tests)
- `Api/McpTools.cs`: `income_summary`, `list_members`, `courses_without_lessons`, `propose_publish_course`
- Shared reads (one place for site + tools): `CourseCatalogue.WithoutLessons`, `CustomerData.FilterAccounts`,
  `Dashboard.IncomeAsync`; used by the dashboard, Admin › Invoices / Courses and the tools
- `docs/mcp.md`, `docs/architecture.md`, `DocsTests`; migration: none
- Security: key → scope on the server (constant-time compare), exact tool names only, personal data only in
  customer-service's `list_members`, the audit stores arguments and ok/error, never the answer

## Out of scope (each comes with the issue that adds its data or action)
- `reconciliation_issues` (#97/#99), `list_tickets`/`get_ticket` + `propose_ticket_reply` (#96/#98),
  `propose_disable_customer` (#94), `propose_offboard_staff` + `security_findings` (#95/#101), `propose_lesson`
  (#100), `newsletter_stats` + `propose_newsletter` (#87/#102). Key age for #101: later.

## Reviews
- Reviewer (Business): all 7 criteria met; ADR 0006 holds (propose tools only propose; add_course/add_video write
  drafts as before); no behaviour change in the Dashboard/Invoices/Courses refactor. Fixed: list_members now lists
  the accounts ending first (lifetime last). Left: Admin › Invoices still lists lifetime accounts first (unchanged).
- Reviewer (Security): keys only from config, constant-time; scope set server-side; out-of-scope calls refused and
  audited; personal data only for customer-service. Fixed: the tool name in the audit is capped; test for a
  changed-case and an unknown tool name, and that no e-mail from an answer reaches the audit. Left: list_members'
  search argument is logged (arguments are, by criterion 5; documented).
- Reviewer (UX): nothing found (API + docs; explicit "Forbidden: …" / "Not proposed: …" answers).

## Notes
- Decisions by Koze: #103 "MCP = the door for outside AI clients, with the same action catalogue"; agents only
  propose (ADR 0006). Autonomous (sequencing, not business): tools whose data doesn't exist yet come with their
  issue (above); the old `Mcp:Key` keeps working as the `content` key so the existing connection doesn't break.
- Tests: `McpScopesTests` (5, a real in-process server + MCP client: tools per key, wrong key, Forbidden + audit,
  other names refused and answers not logged, proposer from the key, read tools = the site's numbers);
  `McpToolsTests` (every tool in a scope, ScopeFor incl. the old key); `DocsTests.McpDoc_ClientTable_MatchesTheCode`
  (checked that it fails on a changed row). Full suite 382 green.
- Manual check done 02/12/2026 with throwaway env-var keys: no key 401; finance sees 2 tools, income_summary ok,
  add_course Forbidden + `mcp.refused`; content propose → Admin › Approvals "From mcp: content" + dashboard attention;
  rejected again. Koze still sets the real keys (handover).

## Manual check
- Local, `Mcp:Clients:finance:Key` + `Mcp:Clients:content:Key` set: `npx @modelcontextprotocol/inspector` →
  `http://localhost:5180/mcp` with the finance key → `tools/list` shows finance tools only; `income_summary` works;
  `add_course` → Forbidden; Admin › Audit shows `mcp.refused`. Content key → `propose_publish_course` → Admin ›
  Approvals has it, proposer `mcp: content`.
