# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **13/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`), green CI on `main` deploys; Stripe test
  mode (ADR 0004); login e-mail `Smtp__*` → Mailtrap sandbox (50/month): test with Mailpit, never a live test mail.
- **n8n + Mailpit (production):** Docker on the Hermes VM behind Caddy (#158, ADR 0009, n8n.md §6; only `/webhook/*`
  public; editor + Mailpit via SSH tunnel). RAM 09/12: 6.0 GiB of 7.7 free with everything on. Laptop = development.
- **MCP server** `/mcp` (docs/mcp.md): a key per client (`Mcp:Clients:<scope>:Key`), own tools only. `content` =
  Marieke's Claude Desktop; one key per Hermes agent (`agent-*`) + `GET /api/agents/inbox` = "anything for me?".
- **Work board** (#159, ADR 0008, `Services/Cases.cs`): every piece of work is a case (New → WithDepartment → Working
  → WaitingForMarieke → Done) + timeline. Agents act via MCP (same checks); refunds/discounts/promises/FAQ entries and
  held customer text (money, digits, deadlines) wait in Admin › Approvals (= the gate). Pause + 300 calls/day per
  agent. Test: `WorkBoardTests`, `hermes/fake_agent.py`. #160: People = agents; Admin › Agent/<scope>, Case/<id>.
- **Office = Marieke's home** (#162, Admin only, `Services/Office.cs` + `wwwroot/js/office.js`): "Waiting for you"
  (gate requests), the latest 12 steps, and the board: a column per stage, a row per agent, a card per case (4 a cell);
  3D with the arm (carries a hand-off) or an HTML grid (phones, Reduce motion, toggle). Approvals' history = the gate.
- **AI agents on the VM** (#161, `hermes/README.md`): Hermes profiles `loopcasts-orchestrator/-support/-finance/
  -content/-marketing/-it` (Haiku, 40 steps a run, only the site's tools), job `check-inbox` every minute ticked by
  Koze's gateway; the model runs only on `wake` (`AgentWakes`: new work, not its own steps). Update: copy `hermes/`
  to `~/.loopcasts/hermes`, `bash setup.sh` (keys `~/.loopcasts/agents.env`; again after any tool change; ssh is fine).
- **Flows on live** (#163, `docs/specs/done/163-live-flows.md`): Simulation "A customer wants a refund" (~6 min) and
  Course "Ask Content to write the lessons" (→ newsletter, ~12 min); IT: a `security.check` case a day. F1 19.0
  CPU-min / 24 h (of 60), $0.015 a refund, $0.022 a course (Haiku), VM 1.3 / 7.9 GB.
- **Chat → board + FAQ** (#164): "Ask a person" → ticket → case; `recent_questions` → `propose_faq` → the gate → FAQ.
- **UI pass** (#165, spec in done/): Courses search + level, `/Courses/{id}` lessons, People grid, no chat on /Admin.
- **12/12 live test fixes** (#184 →, roadmap #168): per finding what changed and how it was checked =
  `docs/analysis/e2e-retest.md` (also the retest of 15/12). Chat: the FAQ rides in every question (#186, VM applied).
  An order's status = `Order.State` + `_OrderStatus` (#188). A request card + decision bar = `_RequestCard` (#189:
  Approvals and the case page). #190: agents = "<Dept> agent (AI)", `Cases.Cover`, `resend_invoice`. #196 (ADR 0010):
  the C# "agents" are Automatic checks (`/Admin/Agents`), they only open cases; Coder reads no tickets. #197: New task
  (agent page, Office), Add note (wakes), `ask_question` + answer box (case page; first answer counts). Next: #198, #199.

## Roadmap now: #168 (ADR 0008/0009): #167 → … → #165 done; 12/12 test fixes, then **#166** (docs/orchestration.md,
demo script, cost table, docs/analysis/automating-a-company.md). Freeze 27/12. New action = `Approvals.Catalogue` entry
+ test; new admin page = PageDepartments + Navigation line; new MCP tool = `McpTools.cs` + `McpScopes.Tools` + docs/mcp.md
row (+ `setup.sh` on the VM). `AppHost` = the app in memory.

## Secrets Koze still sets (features work without them: template text / feature off)
- Koze: Hermes uses the Claude Code login (OAuth, no per-key cap): a hard cap = an Anthropic API key with a monthly
  limit as `ANTHROPIC_API_KEY` in the six profiles' `.env`. The Groq key in the VM's n8n (Credentials → Groq).
- #184: the VM's n8n has no API key since the 12/12 owner reset: n8n › Settings › n8n API → key → VM `.env`
  `LOOPCASTS_N8N_API_KEY` (umask 077) → `up -d n8n` (n8n.md §6). Transfer project set 13/12. Without it: "manual".
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token, `public_repo` + `project`. Optional `Anthropic:ApiKey`
  (in-app text, model `Anthropic:Model`); then one Run now. Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- 29 of 54 live courses had no lessons (09/12; Content opens lesson cases). `Course.Price` unused: Koze confirms #68, #62.
- #163 Left: a finding that stays true = a new IT case each day; simulated subscribers count until Simulation › Remove.
  Business dates are UTC, the dashboard counts Brussels months. #162/#165 Left: see their specs (Reviews).
- The VM powers off at 22:00 UTC (Koze's crontab): n8n and the agents run only while it is on. Koze decides the hours.
- #94/#95 Left: a disabled buyer's seats stay on; a disabled customer who pays again stays locked. #159: no credit
  note; check-ins in memory. #187 Left: spelled-out numbers without a currency word pass the safety net. #188: a
  failed Stripe refund leaves the order Refunded + an audit line (refund it in the Stripe dashboard); no credit note.
- #164 Left: `recent_questions` cut at ~20; public FAQ newest 30 (#186). #196: old instruction overrides unread in db.

## Team (handbook)
Marieke De Smet (Admin), Lotte (support), Pieter (content), Yasmine (marketing), Tom (IT): `<firstname>@loopcasts.admin`.
