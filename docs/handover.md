# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **10/12/2026**.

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
  to `~/.loopcasts/hermes`, `bash setup.sh` (keys `~/.loopcasts/agents.env`). qwen failed (Hermes needs 64K context).
- **Flows on live** (#163, `docs/specs/done/163-live-flows.md`): Simulation "A customer wants a refund" (~6 min) and
  Course "Ask Content to write the lessons" (→ newsletter, ~12 min); IT: a `security.check` case a day. F1 19.0
  CPU-min / 24 h (of 60), $0.015 a refund, $0.022 a course (Haiku), VM 1.3 / 7.9 GB.
- **Chat → board + FAQ** (#164, `docs/specs/done/164-chat-feeds-board.md`): the chat's "Ask a person" = /Contact
  ?from=chat → ticket "Chat: …" → case. Support reads `recent_questions` (last 30 tickets + approved FAQ answers);
  a question 2+ others asked → `propose_faq` → the gate → `FaqEntry` → `/api/public/faq` (Admin › Tickets: Remove).
  Live: 8 pause tickets → Marieke decided once → entry approved → the next one answered in 2 min 46 s, ≈ $0.008.
- **Hermes keeps an MCP server's first tool list** (reconciles by name): after a deploy that changes an agent's
  tools, re-run `bash setup.sh` on the VM; it takes that profile's server out for ~75 s and back (`readd_mcp`).

## Roadmap now: #168 "Agent orchestration" (teacher 09/12; ADR 0008/0009). Order: #167 → #157 → #158 → #159
→ #160 → #161 → #162 → #163 → #164 → **#165 next** (UI pass; People's department checkboxes as a fixed table, the
chat bubble over cards at 1280; full list in the issue) → #166 (orchestration doc, demo, cost table). Freeze 27/12.
New action = `Approvals.Catalogue` entry + test; new admin page = PageDepartments + Navigation line; new MCP tool =
`McpTools.cs` + `McpScopes.Tools` + docs/mcp.md row (+ `setup.sh` on the VM). `AppHost` = the app in memory.

## Secrets Koze still sets (features work without them: template text / feature off)
- Done 09/12: MCP `content` key + the six `agent_*` keys (Azure + VM env file, chmod 600); n8n `.env` (#95).
- Koze: Hermes uses the Claude Code login (OAuth, no per-key cap): a hard cap = an Anthropic API key with a monthly
  limit as `ANTHROPIC_API_KEY` in the six profiles' `.env`. The Groq key in the VM's n8n (Credentials → Groq).
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token, `public_repo` + `project`. Optional `Anthropic:ApiKey`
  (in-app text, model `Anthropic:Model`); then one Run now. Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- 29 of 54 live courses had no lessons (09/12; Content opens lesson cases). `Course.Price` unused: Koze confirms #68, #62.
- #163 Left: a finding that stays true = a new IT case each day; simulated subscribers count until Simulation › Remove.
- #162 Left: a case into a full cell counts in "N more"; "last seen" (#146) not shown (#165); Approvals in dept menus.
- The VM powers off at 22:00 UTC (Koze's crontab; also off 13-15 UTC on 10/12): n8n and the agents run only while
  it is on. Koze decides the hours.
- Business dates are UTC app-wide, the dashboard counts Brussels months (00:00-02:00 on the 1st = previous month).
- #94/#95 Left: a disabled buyer's seats stay on; a disabled customer who pays again stays locked. #159: no credit
  note; the guard holds any digit except "n8n", also in Marieke's own decision text ("12 months" held 5 replies on
  10/12: she writes policy without digits); check-ins in memory.
- #164 Left: no cap on approved FAQ entries in `recent_questions` (cut at ~20); VM backups `loopcasts-support/*.bak-164`.

## Team (handbook)
Marieke De Smet (Admin), Lotte (support), Pieter (content), Yasmine (marketing), Tom (IT): `<firstname>@loopcasts.admin`.
