# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **10/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`); green CI on `main` deploys (deploy-azure.md).
- **Live:** Stripe test mode (`Stripe__SecretKey`, webhook `/webhooks/stripe`, ADR 0004); login e-mail (#64) `Smtp__*` →
  Mailtrap sandbox (50 mails/month, resets the 20th): test with Mailpit, never a live test mail.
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
- **AI agents on the VM** (#161, `hermes/README.md`): Hermes profiles `loopcasts-orchestrator/-support/-finance/
  -content/-marketing/-it` (Haiku, 40 steps a run, only the site's tools), job `check-inbox` every minute ticked by
  Koze's gateway; the model runs only on `wake` (`AgentWakes`: new work, not its own steps). Update: copy `hermes/`
  to `~/.loopcasts/hermes`, `bash setup.sh` (keys `~/.loopcasts/agents.env`). qwen failed (Hermes needs 64K context).

## Roadmap now: #168 "Agent orchestration" (teacher 09/12; ADR 0008/0009). Order: #167 → #157 → #158 → #159
→ #160 → #161 → **#162 next** (the Office as Marieke's home: cards per case, hand-off animation, "Waiting for you",
live feed) → #163 → #164 → #165 → #166. Freeze 27/12. Done: **#167** sign-up page
AdminOnly (`AppHost` = the real app in memory for HTTP tests). **#157** staff = `<firstname>@loopcasts.admin`, one
login each (`TidyTeamAsync`). **#158** n8n on the VM. **#159** work board, **#160** agent pages, **#161** agents (above).
- Done before (details in `docs/log/`): #103 Office + Simulation (ADR 0007), #89/#88/#90 roles, #91 audit +
  approvals (new action = `Approvals.Catalogue` entry + test), #104 agents, #92 dashboard (new admin page =
  PageDepartments + Navigation line), #93 MCP scoped keys (new tool = `McpTools.cs` + `McpScopes.Tools` + docs/mcp.md
  row), #94 Erase (`CustomerRemoval.cs`), #95 Offboard (`StaffChanges.cs`, revoked keys), #96 tickets, #97 Finance,
  #105/#129 Office (old lanes until #162), in-app agents #98-#106 (case sources, Dry run), #87 newsletter.

## Secrets Koze still sets (features work without them: template text / feature off)
- Done 09/12: MCP `content` key + the six `agent_*` keys (Azure + VM env file, chmod 600); n8n `.env` (#95).
- Koze: Hermes uses the Claude Code login (OAuth, no per-key cap): a hard cap = an Anthropic API key with a monthly
  limit as `ANTHROPIC_API_KEY` in the six profiles' `.env`. The Groq key in the VM's n8n (Credentials → Groq).
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token, `public_repo` + `project`. Optional `Anthropic:ApiKey`
  (in-app text, model `Anthropic:Model`); then one Run now. Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- Live data (09/12): 29 of 54 live courses have no lessons (old CSV had totals only); Content opens lesson cases.
- `Import.cshtml.css` styles `<form>` tags (isolation never reaches them). `Course.Price` unused: Koze confirms #68, #62.
- F1 CPU: 3.3 / 16.8 / 9.8 CPU-min on 8-10/12 (budget 60); measure again after a full day of agents (#163).
- The VM powers off at 22:00 UTC (Koze's root crontab) and was deallocated on 10/12 (restarted): n8n mails and the
  agents only run while it is on. Static IP + DNS name, so a restart keeps the n8n URL. Koze decides the hours.
- Business dates (invoice date, account start/end, expiry, seats) are UTC dates app-wide; the dashboard counts
  Brussels months, so an invoice paid 00:00-02:00 Brussels on the 1st lands in the previous month. Fix all at once.
- #94/#95 Left: seats of a disabled buyer stay on; a disabled customer who pays again stays locked; a revoked MCP key
  switches that client off until a new key is set. #102: the approval card says "Approved" even if n8n then refuses.
- #159: a refund has no credit note yet; the guard holds any digit (false alarms on purpose); check-ins in memory.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (support), Pieter Claes (content), Yasmine El Amrani
(marketing), Tom Verhaeghe (IT). One login each, `<firstname>@loopcasts.admin` (#157); only Marieke is Admin.
