# Handover: current state

Replaced each session (max ~60 lines). History: `docs/log/`. Plans: `docs/architecture.md`. Updated **16/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`), green CI on `main` deploys; Stripe test
  mode (ADR 0004); login e-mail `Smtp__*` → Mailtrap sandbox (50/month): test with Mailpit, never a live test mail.
- **n8n + Mailpit (production):** Docker on the Hermes VM behind Caddy (#158, ADR 0009, n8n.md §6; only `/webhook/*`
  public; editor + Mailpit via SSH tunnel; mail kept over restarts, #191). Laptop = development.
- **MCP server** `/mcp` (docs/mcp.md): a key per client, own tools only; #198 (ADR 0011) keys made/revoked on Admin ›
  Connections (SHA-256 only, `Authorization: Bearer` too); the Hermes agents keep their Azure-setting keys.
- **Work board** (#159, ADR 0008, `Services/Cases.cs`): every piece of work is a case (New → WithDepartment → Working
  → WaitingForMarieke → Done) + timeline. Agents act via MCP (same checks); refunds/discounts/promises/FAQ entries and
  held customer text (money, digits, deadlines) wait in Admin › Approvals (= the gate). Pause + 300 calls/day per
  agent. Test: `WorkBoardTests`, `hermes/fake_agent.py`. #160: People = agents; Admin › Agent/<scope>, Case/<id>.
- **Office = Marieke's home** (#162, Admin only, `Services/Office.cs` + `wwwroot/js/office.js`): "Waiting for you",
  the latest 12 steps, the board (stage × agent), 3D with the arm or an HTML grid (phones, Reduce motion, toggle).
- **AI agents on the VM** (#161, `hermes/README.md`): Hermes profiles `loopcasts-orchestrator/-support/-finance/
  -content/-marketing/-it` (Haiku, 40 steps a run, only the site's tools), job `check-inbox` every minute ticked by
  Koze's gateway; the model runs only on `wake` (`AgentWakes`: new work, not its own steps). Update: copy `hermes/`
  to `~/.loopcasts/hermes`, `bash setup.sh` (keys `~/.loopcasts/agents.env`; again after any tool change; ssh is fine).
  #206: a wake with no MCP call since = its run had no tools: tried again after 5 min, and `inbox.sh` first re-adds
  the profile's MCP server (`heal.sh`). Never restart the gateway (it serves Koze's other profiles).
- **Flows on live** (#163): Simulation "A customer wants a refund" (~7 min, 13/12), Course "Ask Content to write the
  lessons" (→ live → Marketing, 5.5 min); F1 19 CPU-min/24 h of 60, $0.015 a refund, $0.022 a course (#163's spec).
- **12/12 live test fixes** (#184-#206, roadmap #168): per finding what changed, how it was checked and what to click
  = `docs/analysis/e2e-retest.md`, with the live retest of 13/12 (timings). ADR 0010: one agent system (#196: the C#
  checks only open cases), talking to agents through cases (#197), department people (#199, `Cases.MaySpeak`), a
  department = a PR (hermes/README.md). ADR 0011: MCP keys on Admin › Connections (#198). Next: **#166**.
- **Duplicate purchases** (16/12, spec `docs/specs/done/0-duplicate-purchases.md`, issue not created yet): a course
  the login can watch shows "Watch lessons" / "In your courses. Lessons coming soon." instead of Buy (/, /Courses,
  /Courses/{id}); POST /Order refuses it (`CustomerData.OpenCoursesAsync` + `CanWatchAsync`). 771 tests green.
  **Not pushed:** the cloud session had no GitHub write access; commits sit on `koze/clever-keller-h7m6le`.

## Roadmap now: #168: all done up to **#166** (docs/orchestration.md, demo script, cost table, automating-a-company.md;
demo clicks + timings = e2e-retest.md). New action = `Approvals.Catalogue` + test; admin page = PageDepartments +
Navigation; MCP tool = `McpTools.cs` + `McpScopes.Tools` + docs/mcp.md row (+ `setup.sh` on the VM).

## Koze's next steps
- Create the issue "Customer can't buy a course they can already watch" (label user-story), rename
  `docs/specs/done/0-duplicate-purchases.md` to its number, push `koze/clever-keller-h7m6le`, open the PR (`Closes #n`).
- Next limitations from the deck: a blank 404 (no `UseStatusCodePages`), the team section below the lessons on /My,
  a failed Stripe refund still shown Refunded (#188 Left). Optional: rate-limit POST /Order (duplicate-purchase oracle).

## Koze's steps before the defence (16/12)
- Start the VM (`az vm start -g RG-HERMES -n hermes-vm`): agents and n8n run only while it is on (off 22:00 UTC).
- People › Lotte › New setup link → set her password → log in as Lotte → open `/Admin/Case/71` (Finance) → 404.
- Claude Desktop: Admin › Connections → a `content` key → Add custom connector, Request headers
  `authorization: Bearer <key>` (beta; else `mcp-remote`, docs/mcp.md). The old Azure `content` key is revoked.

## Secrets Koze still sets (features work without them: template text / feature off)
- Koze: Hermes uses the Claude Code login (OAuth, no per-key cap): a hard cap = an Anthropic API key with a monthly
  limit as `ANTHROPIC_API_KEY` in the six profiles' `.env`. The Groq key in the VM's n8n (Credentials → Groq).
- #184: the VM's n8n has no API key since the 12/12 owner reset: n8n › Settings › n8n API → key → VM `.env`
  `LOOPCASTS_N8N_API_KEY` (umask 077) → `up -d n8n` (n8n.md §6). Transfer project set 13/12. Without it: "manual".
- `GitHub:Token` (#106, Azure `GitHub__Token`): classic token, `public_repo` + `project`. Optional `Anthropic:ApiKey`
  (in-app text, model `Anthropic:Model`); then one Run now. Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- `Course.Price` unused: Koze confirms #68, #62. #163 Left: a finding that stays true = a new IT case each day;
  simulated subscribers count until Simulation › Remove. #162/#165/#197-#199/#206 Left: their specs (Reviews).
- #94/#95 Left: a disabled buyer's seats stay on; a disabled customer who pays again stays locked. #159: no credit
  note; check-ins in memory. #187 Left: spelled-out numbers without a currency word pass the safety net. #188: a
  failed Stripe refund leaves the order Refunded + an audit line (refund it in the Stripe dashboard); no credit note.
- #164 Left: `recent_questions` cut at ~20; FAQ newest 30 (#186). #196: old overrides unread.

**Team (handbook):** Marieke De Smet (Admin), Lotte (Support), Pieter (Content), Yasmine (Marketing), Tom (IT).
