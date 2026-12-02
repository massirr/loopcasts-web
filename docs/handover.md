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
- **MCP server** at `/mcp` (#84, docs/mcp.md): needs `Mcp:Key` (not set locally yet).
- Koze demos to the teacher **every week**; final exam = the big presentation.

## Roadmap (since 02/12/2026)
- **Build order + decisions: pinned issue #103.** Teacher: the website is done, run the business in the app
  (in-app agents as code, MCP, visual admin, 3D office). Take the first unchecked item there.
- Done: **#89** My courses: each plan card links to its lessons or says "coming soon" (PR #107).
- Done: **#88** account name = Identity user claim `name` (Account settings › Name and e-mail); orders no longer rename.
- Done: **#90** staff logins: roles per department, Admin › People (setup links, access off). Who opens which admin
  page: `StaffService.PageDepartments`. Handbook team seeded on `@loopcasts.example` without passwords.
- Next: **#91** audit log + approvals (migration), then #104 agent runtime, #92 dashboard, #93 MCP.
- #87 newsletter decisions are in the issue (footer form, no checkout box, plain text, keep history).

## Secrets Koze still sets (features work without them: template text / feature off)
- `N8n:ApiKey` (#95), `GitHub:Token` (#106, Azure `GitHub__Token`), optional `Anthropic:ApiKey` (text polish)

## Known leftovers
- `Course.Price` (CSV `single_price`) imported but unused (#68 prices by level in code).
- Koze to confirm: #68 (price by level), #62 decisions (`docs/specs/done/62-lesson-page.md` Notes).

## Team (handbook)
Marieke De Smet (founder, Admin, finance), Lotte Janssens (orders, accounts, support), Pieter Claes (content),
Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe (IT/security, demo leaver).
