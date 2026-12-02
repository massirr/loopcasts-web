# Handover: current state

Replaced at the end of each session; max ~60 lines. History: `docs/log/`. Plans: `docs/architecture.md`.
Last update: **02/12/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live** since 04/11/2026: https://loopcasts-koze.azurewebsites.net (Azure for Students, F1, `belgiumcentral`).
  Deploy: green CI on `main` → `.github/workflows/deploy.yml`. Lessons: `docs/deploy-azure.md` Notes.
- **Payments live (test mode):** `Stripe__SecretKey` on Azure, webhook `/webhooks/stripe` (ADR 0004).
- **Login e-mail live (#64):** `Smtp__*` on Azure → Mailtrap **sandbox** inbox (50 mails/month, resets the 20th).
  Test mail changes locally with Mailpit.
- **n8n:** on the laptop, reachable from the live site through **Tailscale Funnel** (#80, ADR 0005, docs/n8n.md §6).
  Demo: laptop awake (`caffeinate -dis`).
- **MCP server** at `/mcp` (#84, #93, docs/mcp.md): one key per client (`Mcp:Clients:<scope>:Key`), each client only
  its own tools (`Api/McpScopes.cs`), changes = proposals. No keys set locally yet; old `Mcp:Key` = content key.
  A `-` in a scope becomes `_` in the setting name (Azure allows no `-`): `Mcp:Clients:customer_service:Key`.
- Koze demos to the teacher **every week**; final exam = the big presentation.

## Roadmap (since 02/12/2026)
- **Build order + decisions: pinned issue #103.** Teacher: the website is done, run the business in the app
  (in-app agents as code, MCP, visual admin, 3D office). Take the first unchecked item there.
- Done: **#89** plan cards → lessons · **#88** account name (claim `name`) · **#90** staff roles + Admin › People.
- Done: **#91** audit log + approvals inbox (ADR 0006: agents only propose, the catalogue's department approves).
  New agent action = a catalogue entry in `Services/Approvals.cs` + a test. **#104** agents in the app
  (`Services/Agents/`, Admin › Agents): Content agent (Pieter), daily 08:00. Add an agent: ADR 0006 point 1.
- Done: **#92** `/Admin` dashboard (`Services/Dashboard.cs`), side nav by department (`StaffService.Navigation`),
  list filters as GET parameters. A new admin page = PageDepartments + one Navigation line (a test checks).
- Done: **#93** MCP scoped keys: clients customer-service, finance, content, marketing, security, coder. A new tool =
  a method in `Api/McpTools.cs` + its scope in `McpScopes.Tools` + the row in `docs/mcp.md` (DocsTests checks).
  Shared reads live in `CourseCatalogue` / `CustomerData` / `Dashboard`, so site, agents and tools agree.
- Done: **#94** Admin › Customers (Admin + Support): Disable / Enable / Erase (`Services/CustomerRemoval.cs`); Disable
  also as proposal (MCP `propose_disable_customer`), Erase never by an agent; n8n mails; no customer text in the audit.
  The n8n e-mails workflow is re-imported on this laptop (docs/n8n.md §1 again if the n8n volume is reset).
- Next: Phase 2: #95, #96, #97. Tickets (#96) and mismatches (#97) add "needs attention" items and tiles in
  `Dashboard.LoadAsync` and their MCP tools. #87 newsletter must skip disabled customers (claim `customer_disabled`).
- #87 newsletter decisions are in the issue (footer form, no checkout box, plain text, keep history).

## Secrets Koze still sets (features work without them: template text / feature off)
- MCP client keys, one per client you connect (docs/mcp.md): `dotnet user-secrets set "Mcp:Clients:content:Key"
  "$(openssl rand -hex 24)"` (same for finance, `customer_service`, …); Azure `Mcp__Clients__content__Key`.
- `N8n:ApiKey` (#95), `GitHub:Token` (#106, Azure `GitHub__Token`), optional `Anthropic:ApiKey` (agent text polish,
  Azure `Anthropic__ApiKey`; model `Anthropic:Model`, default `claude-opus-5-5`). After setting it: one Run now to
  confirm the real call works (only tested against a fake so far).
- MCP servers for agents: `Agents:Mcp:<name>:Url`, `:Tools` (read tools only), `:Key`, `:KeyHeader`. None set = off.

## Known leftovers
- `Course.Price` (CSV `single_price`) imported but unused (#68 prices by level in code).
- Koze to confirm: #68 (price by level), #62 decisions (`docs/specs/done/62-lesson-page.md` Notes).
- `Pages/Admin/Import.cshtml.css` styles `<form>` tags; CSS isolation never reaches them (button row not flex).
- Agents: F1 sleeps, so the daily run happens at the first visit after 08:00; no agent raises/listens to app events
  yet; Run now waits for the run (cap AI calls per run if #100 makes it long).
- Business dates (invoice date, account start/end, expiry, seats) are UTC dates app-wide; the dashboard counts
  Brussels months, so an invoice paid 00:00-02:00 Brussels on the 1st lands in the previous month. Fix all at once.
- Audit: append-only only through EF (raw SQL could bypass); People entries best effort; Courses edits not audited.
- #94 Left (spec Reviews): seats of a disabled buyer stay on; a disabled customer who pays again stays locked.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (orders, accounts, support), Pieter Claes (content),
Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe (IT/security, demo leaver).
