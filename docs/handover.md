# Handover: current state

Replaced at the end of each session; max ~60 lines. History: `docs/log/`. Plans: `docs/architecture.md`.
Last update: **29/11/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live** since 04/11/2026: https://loopcasts-koze.azurewebsites.net (Azure for Students, F1, `belgiumcentral`).
  Deploy: green CI on `main` → `.github/workflows/deploy.yml`. Lessons: `docs/deploy-azure.md` Notes.
- **Payments live (test mode):** `Stripe__SecretKey` on Azure, webhook `/webhooks/stripe` (ADR 0004).
- **Login e-mail live (#64):** `Smtp__*` on Azure → Mailtrap **sandbox** inbox.
- **n8n:** on the laptop, reachable from the live site through **Tailscale Funnel** (#80, ADR 0005, docs/n8n.md §6).
  `.env` holds the live URLs; remove those two lines for local mode. Demo: laptop awake (`caffeinate -dis`).
- Koze demos to the teacher **every week** (feedback → new issues); final exam = the big presentation.
- **Mail quota:** Mailtrap sandbox 50 mails/month (resets the 20th). Test mail changes locally with Mailpit.

## Merged on 29/11
- #66 login 1 h sliding · #67 prices incl. VAT · #68 single course by level · #72 order summary price ·
  #63 Admin → Courses lessons · #75 assistant quotes incl.-VAT prices · #78 course status/level · #80 Tailscale ·
  #62 lesson page with AI presenter (`/Lesson/{course}/{n}`, linked from /My) · #84 MCP server at `/mcp` (docs/mcp.md).
- Koze still to do: `Mcp:Key` in user-secrets (+ `Mcp__Key` on Azure to use it live); confirm #68 (price by level
  in code, not the CSV `single_price`); confirm the #62 decisions in `docs/specs/done/62-lesson-page.md` Notes.
- Leftover: `Course.Price` (CSV `single_price`) imported but unused.

## Open PR
- #76 chat card warning: the "Check answer" node adds the warning (and hides card/bank numbers) when the question
  holds one. Eval Q15 3/3. **Koze after merge:** re-import + publish the assistant workflow, restart n8n
  (docs/n8n.md §1). Already done on the laptop during the test.

## Roadmap (since 02/12/2026)
- **Build order + decisions: pinned issue #103** (teacher: website done → run the business in the app: in-app agents, MCP, 3D office).
  Koze says "start" → take the first unchecked item there. First: #89 (lessons reachable), then #88.
- Later, paid: chatbot on Microsoft Fabric (Azure stays free for now).
- Team from the handbook: Marieke De Smet (founder, records, invoicing), Lotte Janssens (orders, accounts,
  support), Pieter Claes (editing, upload, catalogue), Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe
  (website).
