# Handover: current state

Replaced at the end of each session; max ~60 lines. History: `docs/log/`. Plans: `docs/architecture.md`.
Last update: **02/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live:** https://loopcasts-koze.azurewebsites.net (F1, `belgiumcentral`); green CI on `main` deploys (deploy-azure.md).
- **Payments live (test mode):** `Stripe__SecretKey` on Azure, webhook `/webhooks/stripe` (ADR 0004).
- **Login e-mail live (#64):** `Smtp__*` → Mailtrap sandbox (50 mails/month, resets the 20th); test with Mailpit.
- **n8n:** on the laptop, live site reaches it via **Tailscale Funnel** (#80, ADR 0005, n8n.md §6); `caffeinate -dis`.
- **MCP server** at `/mcp` (#84, #93, docs/mcp.md): one key per client (`Mcp:Clients:<scope>:Key`), each client only
  its own tools (`Api/McpScopes.cs`), changes = proposals. No keys set locally yet; old `Mcp:Key` = content key.
  A `-` in a scope becomes `_` in the setting name (Azure allows no `-`): `Mcp:Clients:customer_service:Key`.

## Roadmap (since 02/12/2026; Koze demos every week, the final exam is the big presentation)
- **Build order + decisions: pinned issue #103.** Teacher: the website is done, run the business in the app
  (in-app agents as code, MCP, visual admin, 3D office). Take the first unchecked item there.
- Done: **#89** plan cards → lessons, **#88** account name (claim `name`), **#90** staff roles + Admin › People,
  **#91** audit log + approvals inbox (ADR 0006: agents only propose); new agent action = a catalogue entry in
  `Services/Approvals.cs` + a test. **#104** agents (`Services/Agents/`, Admin › Agents); add one: ADR 0006 point 1.
- Done: **#92** `/Admin` dashboard (`Services/Dashboard.cs`), side nav by department (`StaffService.Navigation`),
  list filters as GET parameters. A new admin page = PageDepartments + one Navigation line (a test checks).
- Done: **#93** MCP scoped keys (one client per department). A new tool = a method in `Api/McpTools.cs` + its scope in
  `McpScopes.Tools` + the row in `docs/mcp.md` (DocsTests). Shared reads: `CourseCatalogue`, `CustomerData`, `Dashboard`.
- Done: **#94** Admin › Customers (Admin + Support): Disable / Enable / Erase (`Services/CustomerRemoval.cs`); Disable
  also as proposal (MCP `propose_disable_customer`), Erase never by an agent; n8n mails; no customer text in the audit.
- Done: **#95** Offboard/Onboard in Admin › People (`Services/StaffChanges.cs`) → report `/Admin/StaffChange?id=`;
  leaver's MCP keys refused (`RevokedMcpKeys`) until rotated; n8n "Staff changes" (n8n.md §1 if the volume resets).
- Done: **#96** tickets: `/Contact` + chat "Ask a person" → Admin › Tickets (Support) → reply mailed via n8n,
  customer answers on /My (`Services/Tickets.cs`). **#97** Admin › Finance (`Services/Finance.cs`): daily Stripe sync
  (only this site's sessions: `success_url` = `App:BaseUrl`), mismatches + dashboard item, charts, month CSV.
  **#100** Content agent: lesson outlines for empty courses (`course.lessons`, 5/day), **Dry run** for every agent.
  **#105** Admin › Office (`Services/Office.cs`, `wwwroot/js/office.js`, three.js 0.187 in `wwwroot/lib/three/`);
  ~40 queries per 4 s poll, pauses after 15 min idle. **#98** Customer service agent (Lotte): ticket reply drafts
  (`ticket.reply`, `CustomerServiceAgent.Assess`), event `TicketNew`. Next: Office look with the CC-BY "Isometric office"
  model (Koze downloads it, Sketchfab login; credit the author), then #99; #87 skips disabled customers.

## Secrets Koze still sets (features work without them: template text / feature off)
- MCP client keys, one per client you connect (docs/mcp.md): `dotnet user-secrets set "Mcp:Clients:content:Key"
  "$(openssl rand -hex 24)"` (same for finance, `customer_service`, …); Azure `Mcp__Clients__content__Key`.
- n8n `.env` (#95, not a site secret): `LOOPCASTS_N8N_API_KEY` (n8n › Settings › n8n API) and
  `LOOPCASTS_N8N_TRANSFER_PROJECT` (project id that gets a leaver's workflows); then `docker compose up -d n8n`.
- `GitHub:Token` (#106, Azure `GitHub__Token`), optional `Anthropic:ApiKey` (agent text polish,
  Azure `Anthropic__ApiKey`; model `Anthropic:Model`, default `claude-opus-5-5`). After setting it: one Run now to
  confirm the real call works (only tested against a fake so far). Agent MCP reads: `Agents:Mcp:<name>:*` (none = off).

## Known leftovers
- `Course.Price` imported but unused; Koze to confirm #68 (price by level) and #62 (`docs/specs/done/62-…` Notes).
- `Pages/Admin/Import.cshtml.css` styles `<form>` tags; CSS isolation never reaches them (button row not flex).
- Agents: F1 sleeps, so the daily run happens at the first visit after 08:00; no agent raises/listens to app events
  yet; Run now waits for the run (cap AI calls per run if #100 makes it long).
- Business dates (invoice date, account start/end, expiry, seats) are UTC dates app-wide; the dashboard counts
  Brussels months, so an invoice paid 00:00-02:00 Brussels on the 1st lands in the previous month. Fix all at once.
- #94/#95 Left (spec Reviews): seats of a disabled buyer stay on; a disabled customer who pays again stays locked;
  a revoked MCP key switches that department's client off until a new key is set. Audit: append-only via EF only.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (orders, accounts, support), Pieter Claes (content),
Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe (IT/security, demo leaver).
