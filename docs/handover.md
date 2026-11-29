# Handover: current state

Replaced at the end of each session; max ~60 lines. History: `docs/log/`. Plans: `docs/architecture.md`.
Last update: **29/11/2026**.

## Current state
- Repository: `massirr/loopcasts-web`, default branch `main`, public. `main` protected (PR + green `build-test`).
- **Live** since 04/11/2026: https://loopcasts-koze.azurewebsites.net (Azure for Students, F1, `belgiumcentral`).
  Deploy: green CI on `main` → `.github/workflows/deploy.yml`. Lessons: `docs/deploy-azure.md` Notes.
- **Payments live (test mode):** `Stripe__SecretKey` on Azure, webhook `/webhooks/stripe` (ADR 0004). Test payment
  on 29/11 marked the order paid.
- **Login e-mail live (#64, merged):** `Smtp__*` on Azure → Mailtrap **sandbox** inbox. Invoice/reminder mails go
  via n8n, still on the laptop.
- Koze demos to the teacher **every week** (feedback → new issues); final exam = the big presentation.
- **Mail quota:** Mailtrap sandbox 50 mails/month (resets the 20th). Test mail changes locally with Mailpit; use the
  live site only for demo rehearsals.

## Open PRs (Koze reviews them together; merge in this order)
1. PR #69 = #66 Session timeout 1 h sliding + reset-link warning (base `main`).
2. PR #70 = #67 Prices incl. VAT from the start (stacked on #69).
3. PR #71 = #68 Price per course level (stacked on #70). Merging + deleting a branch retargets the next PR to `main`.
Manual checks for each are in the spec under `docs/specs/done/`.
**Decision to confirm (#68):** single-course price by level in code (29/39/49), not the catalogue `single_price` column.
Leftovers: n8n assistant system prompt still says "prices are excl. VAT" (true for its tool); `Course.Price` unused until #63.

## Roadmap after that (one issue = one PR)
1. #63 Video (lesson) table + Admin → Courses (Pieter: catalogue, chapters, durations).
2. MCP server in the site: `add_course` / `add_video` (C# SDK = new package: ask first). Issue to come.
3. Newsletter (Yasmine): subscribe + one-click unsubscribe in code, sending via n8n. Issue to come.
4. #62 Lesson page with AI presenter (SVG/CSS, members only, demo, €0). Depends on #63.
5. Host n8n (Docker → ACR → Azure) so invoice/reminder mails work live; Tailscale Funnel = demo fallback.
6. Later, paid: chatbot on Microsoft Fabric.
- Team from the handbook: Marieke De Smet (founder, records, invoicing), Lotte Janssens (orders, accounts,
  support), Pieter Claes (editing, upload, catalogue), Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe
  (website).
