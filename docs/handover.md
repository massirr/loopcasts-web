# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **09/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`); green CI on `main` deploys (deploy-azure.md).
- **Live:** Stripe test mode (`Stripe__SecretKey`, webhook `/webhooks/stripe`, ADR 0004); login e-mail (#64) `Smtp__*` →
  Mailtrap sandbox (50 mails/month, resets the 20th): test with Mailpit, never a live test mail.
- **n8n:** on the laptop, live site reaches it via **Tailscale Funnel** (#80, ADR 0005, n8n.md §6); `caffeinate -dis`.
- **MCP server** `/mcp` (#84, #93, docs/mcp.md): a key per client (`Mcp:Clients:<scope>:Key`, `-` → `_`), own tools
  only, changes = proposals. Only `content` has a key (local + Azure); Claude Desktop: `loopcasts-local` / `-live`.

## Roadmap (since 02/12/2026; Koze demos every week, the final exam is the big presentation)
- **#103, #129, #134, #136, #138 done**, no open story. Agents also wake on events (#136); the content agent writes the
  lessons of an approved outline itself, one a minute (#138, `WhileWork`). Demo: just open Admin › Office: a course in
  Agent working ("n of N lessons written"), drafts finish → "publish?" in Waiting; approve → the arm carries it.
- Done: **#89**, **#88**, **#90** roles, **#91** audit + approvals (ADR 0006; new action = `Approvals.Catalogue` entry
  + test), **#104** agents, **#92** dashboard; new admin page = PageDepartments + Navigation line.
- Done: **#93** MCP scoped keys (one client per department). A new tool = a method in `Api/McpTools.cs` + its scope in
  `McpScopes.Tools` + the row in `docs/mcp.md` (DocsTests). Shared reads: `CourseCatalogue`, `CustomerData`, `Dashboard`.
- Done: **#94** Customers Disable/Enable/Erase (`CustomerRemoval.cs`). **#95** Offboard/Onboard (`StaffChanges.cs`):
  leaver's MCP keys refused (`RevokedMcpKeys`) until rotated; n8n "Staff changes" (n8n.md §1 if the volume resets).
- Done: **#96** tickets: `/Contact` + chat "Ask a person" → Admin › Tickets (Support) → reply mailed via n8n,
  customer answers on /My (`Services/Tickets.cs`). **#97** Admin › Finance (`Services/Finance.cs`): daily Stripe sync
  (only this site's sessions: `success_url` = `App:BaseUrl`), mismatches + dashboard item, charts, month CSV.
  **#100** Content agent: lesson outlines for empty courses (`course.lessons`, 5/day), **Dry run** for every agent.
  **#105** Admin › Office (`Services/Office.cs`, `wwwroot/js/office.js`, three.js 0.187 in `wwwroot/lib/three/`);
  ~40 queries per 4 s poll, pauses after 15 min idle. **#98** Customer service agent (Lotte): ticket reply drafts
  (`ticket.reply`, `CustomerServiceAgent.Assess`), event `TicketNew`. **#99** Finance agent (Marieke): mismatch causes,
  `order.markpaid` proposals, last week on Admin › Finance + mailed once a week (n8n `agent.report`, `ReportAsync`).
  **#101** Security agent (Tom): six rules, `staff.offboard` only, daily mail; password lockout (`LoginLockout.cs`).
  **#123** office model (removed again in #129). **#129** the board: `Office.CardsAsync` + `Office.Board`
  (rows = departments, columns = stages), table = accessible version, 3D board + robot arm drawn in `office.js`. **#106** Coder agent (Tom, `CoderAgent.cs`, `GitHub.cs`): app problems →
  issue proposals, board tidy; no token = log only. **#87** newsletter (double opt-in, Admin › Newsletter). **#102**
  Marketing agent (`MarketingAgent.cs`): monthly draft `newsletter.send`, edit via `/Admin/Newsletter?draft=<id>`,
  report a week later; MCP `propose_newsletter`, `newsletter_stats`.

## Secrets Koze still sets (features work without them: template text / feature off)
- Done 09/12: MCP `content` key (local + Azure); n8n `.env` (#95) `LOOPCASTS_N8N_API_KEY` (API answers 200) and
  `LOOPCASTS_N8N_TRANSFER_PROJECT` (Koze's Personal project). Other MCP keys only for a client you connect (docs/mcp.md).
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token with `public_repo` + `project` (a fine-grained one may
  not read a user's board: the run log then says "board couldn't be read"). Optional `Anthropic:ApiKey` (agent text polish,
  Azure `Anthropic__ApiKey`; model `Anthropic:Model`, default `claude-opus-5-5`). After setting it: one Run now to
  confirm the real call works (only tested against a fake so far). Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- Live data (09/12, via MCP): 29 of 54 live courses have no lessons (old CSV had totals only; content agent, 5/day →
  approve). Course 61 "jhbjhb" live, 0 lessons: no "live needs a lesson" rule, course edits not audited. Retire it.
- `Import.cshtml.css` styles `<form>` tags (isolation never reaches them). `Course.Price` unused: Koze confirms #68, #62.
- Agents: F1 sleeps (daily runs at the first visit after their time); #136: an offboard approved in Approvals raises no event; #138: lessons are written only while the site is awake. A new n8n event needs the workflow re-imported
  (n8n.md §1), else n8n says OK and drops it; "LoopCasts e-mails" was re-imported locally on 03/12 (`newsletter.mail`).
- Business dates (invoice date, account start/end, expiry, seats) are UTC dates app-wide; the dashboard counts
  Brussels months, so an invoice paid 00:00-02:00 Brussels on the 1st lands in the previous month. Fix all at once.
- #94/#95 Left: seats of a disabled buyer stay on; a disabled customer who pays again stays locked; a revoked MCP key
  switches that client off until a new key is set. #102: the approval card says "Approved" even if n8n then refuses.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (orders, accounts, support), Pieter Claes (content),
Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe (IT/security, demo leaver).
