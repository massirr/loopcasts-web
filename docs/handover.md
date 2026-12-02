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
- Koze demos to the teacher **every week**; final exam = the big presentation.

## Roadmap (since 02/12/2026)
- **Build order + decisions: pinned issue #103.** Teacher: the website is done, run the business in the app
  (in-app agents as code, MCP, visual admin, 3D office). Take the first unchecked item there.
- Done: **#89** plan cards link to lessons · **#88** account name (claim `name`) · **#90** staff roles + Admin › People.
- Done: **#91** audit log (Admin › Audit, Admin + IT) + approvals inbox (Admin › Approvals, per department).
  ADR 0006: agents only propose; a person of the catalogue's department approves; the site re-checks and runs it once.
  New agent actions = a catalogue entry in `Services/Approvals.cs` (title, department, check, run, describe) + a test.
- Done: **#104** agents live in the app (`Services/Agents/`, Admin › Agents). First agent: Content agent (Pieter),
  daily 08:00, proposes publishing drafts whose lessons are all live. Add an agent: ADR 0006 point 1.
- Done: **#92** `/Admin` = dashboard for every staff member (tiles + needs attention, `Services/Dashboard.cs`), side nav
  grouped by department (`StaffService.Navigation`, drawn once in `Pages/Admin/_AdminLayout`), search + filter links on
  Orders / Invoices / Courses (GET parameters). A new admin page = PageDepartments + one Navigation line (a test checks).
- Done: **#93** MCP scoped keys: clients customer-service, finance, content, marketing, security, coder. A new tool =
  a method in `Api/McpTools.cs` + its scope in `McpScopes.Tools` + the row in `docs/mcp.md` (DocsTests checks).
  Shared reads live in `CourseCatalogue` / `CustomerData` / `Dashboard`, so site, agents and tools agree.
- Next: Phase 2: **#94** remove a customer (adds `propose_disable_customer`), #95, #96, #97. Tickets (#96) and
  mismatches (#97) add "needs attention" items and tiles in `Dashboard.LoadAsync` and their MCP tools.
- #87 newsletter decisions are in the issue (footer form, no checkout box, plain text, keep history).

## Secrets Koze still sets (features work without them: template text / feature off)
- MCP client keys, one per client you connect (docs/mcp.md): `dotnet user-secrets set "Mcp:Clients:content:Key"
  "$(openssl rand -hex 24)"` (same for finance, customer-service, …); Azure `Mcp__Clients__content__Key`.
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
- Audit: append-only only through EF (raw SQL could bypass); People entries are best effort; hand edits in
  Admin › Courses are not audited yet.

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (orders, accounts, support), Pieter Claes (content),
Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe (IT/security, demo leaver).
