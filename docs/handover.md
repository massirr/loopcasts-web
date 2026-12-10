# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **10/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`), green CI on `main` deploys; Stripe test
  mode (ADR 0004); login e-mail `Smtp__*` → Mailtrap sandbox (50/month): test with Mailpit, never a live test mail.
- **n8n + Mailpit (production):** Docker on the Hermes VM behind Caddy (#158, ADR 0009, n8n.md §6; only `/webhook/*`
  public; editor + Mailpit via SSH tunnel). RAM 09/12: 6.0 GiB of 7.7 free with everything on. Laptop = development.
- **MCP server** `/mcp` (#84, #93, docs/mcp.md): a key per client (`Mcp:Clients:<scope>:Key`, `-` → `_`), own tools
  only. `content` = Marieke's Claude Desktop (`loopcasts-local` / `-live`). #159: one key per Hermes agent
  (`agent-orchestrator/-support/-finance/-content/-marketing/-it`) + `GET /api/agents/inbox` = "anything for me?".
- **Work board** (#159, ADR 0008, `Services/Cases.cs`): every piece of work is a case (New → WithDepartment → Working
  → WaitingForMarieke → Done) with a timeline (`CaseEvent`). Tickets open at New (orchestrator triages); the in-app
  agents open cases for their department with a suggestion (`accept_suggestion`). Agents act themselves via MCP
  (`Approvals.RunNowAsync`, same checks); refunds/discounts/promises and a held customer text (guard: money, digits,
  deadlines) wait in Admin › Approvals (= the gate). Pause one/all + 300 calls/day per agent (`Cases.PausedAsync`,
  `DailyLimit`). Test: `WorkBoardTests`, `python3 hermes/fake_agent.py` (keys from user-secrets). **#160**: People =
  AI agents table + Pause all; Admin › Agent/<scope> (now, queue, with Marieke, steps, hand-offs, pause), Admin › Case/<id>.
- **Office = Marieke's home** (#162, Admin only, `Services/Office.cs` + `wwwroot/js/office.js`): "Waiting for you"
  (gate requests), the latest 12 steps, and the board: a column per stage, a row per agent, a card per case (4 a cell);
  3D with the arm (carries a hand-off) or an HTML grid (phones, Reduce motion, toggle). Approvals' history = the gate.
- **AI agents on the VM** (#161, `hermes/README.md`): Hermes profiles `loopcasts-orchestrator/-support/-finance/
  -content/-marketing/-it` (Haiku, 40 steps a run, only the site's tools), job `check-inbox` every minute ticked by
  Koze's gateway; the model runs only on `wake` (`AgentWakes`: new work, not its own steps). Update: copy `hermes/`
  to `~/.loopcasts/hermes`, `bash setup.sh` (keys `~/.loopcasts/agents.env`). qwen failed (Hermes needs 64K context).

## Roadmap now: #168 "Agent orchestration" (teacher 09/12; ADR 0008/0009). Order: #167 → #157 → #158 → #159
→ #160 → #161 → #162 → **#163 next** (flows on live with the Simulation: refund, course idea → newsletter, each step in
the Office within ~1 min; then tickets, the daily Stripe check, IT on the audit log) → #164 → #165 → #166. Freeze
27/12. Done: #167 sign-up AdminOnly (`AppHost` = the app in memory for HTTP tests), #157 one login each
(`<firstname>@loopcasts.admin`), #158 n8n on the VM, #159-#162 (above). Before (details in `docs/log/`): new action =
`Approvals.Catalogue` entry + test; new admin page = PageDepartments + Navigation line; new MCP tool = `McpTools.cs` +
`McpScopes.Tools` + docs/mcp.md row; Erase `CustomerRemoval.cs`, Offboard `StaffChanges.cs`, in-app agents #98-#106.

## Secrets Koze still sets (features work without them: template text / feature off)
- Done 09/12: MCP `content` key + the six `agent_*` keys (Azure + VM env file, chmod 600); n8n `.env` (#95).
- Koze: Hermes uses the Claude Code login (OAuth, no per-key cap): a hard cap = an Anthropic API key with a monthly
  limit as `ANTHROPIC_API_KEY` in the six profiles' `.env`. The Groq key in the VM's n8n (Credentials → Groq).
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token, `public_repo` + `project`. Optional `Anthropic:ApiKey`
  (in-app text, model `Anthropic:Model`); then one Run now. Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- Live data (09/12): 29 of 54 live courses have no lessons (old CSV had totals only); Content opens lesson cases.
- `Import.cshtml.css` styles `<form>` tags (isolation never reaches them). `Course.Price` unused: Koze confirms #68, #62.
- F1 CPU: 3.3 / 16.8 CPU-min on 8-9/12, 11.1 on 10/12 by 17:00 UTC (~0.6/h at rest; budget 60); measure a full day (#163).
- #162 Left: a case moving into a full cell is counted in "N more", not carried; "last seen" (#146) is written but no
  longer shown (decide in #165); Approvals stays in the departments' menu although it is empty for them in practice.
- The VM powers off at 22:00 UTC (Koze's root crontab) and was deallocated on 10/12 (restarted): n8n mails and the
  agents only run while it is on. Static IP + DNS name, so a restart keeps the n8n URL. Koze decides the hours.
- Business dates (invoice date, account start/end, expiry, seats) are UTC dates app-wide; the dashboard counts
  Brussels months, so an invoice paid 00:00-02:00 Brussels on the 1st lands in the previous month. Fix all at once.
- #94/#95 Left: seats of a disabled buyer stay on; a disabled customer who pays again stays locked; a revoked MCP key
  switches that client off until a new key is set. #102: the approval card says "Approved" even if n8n then refuses.
- #159: a refund has no credit note; the guard holds any digit (false alarms on purpose); check-ins in memory.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (support), Pieter Claes (content), Yasmine El Amrani
(marketing), Tom Verhaeghe (IT). One login each, `<firstname>@loopcasts.admin` (#157); only Marieke is Admin.
