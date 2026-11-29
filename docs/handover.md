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

## Done on 29/11 (merged)
- #66 login 1 h sliding + reset-link warning · #67 prices incl. VAT · #68 single course by level (29/39/49 excl. VAT,
  by level in code, not the catalogue `single_price` column: Koze to confirm in review).
- #72 Order summary shows the chosen course's price (merged).
- Open PRs, merge in order: #74 = #63 Admin → Courses (lessons, migration `AddVideos`) → #77 = #75 chat assistant
  quotes incl.-VAT prices (eval 17/18; #76 = card-warning flake) → PR for #78 course status/level in Admin
  (migration `AddCourseEditedInAdmin`). Each is stacked on the previous one.
- PR for #80 (stacked on #78): live site uses the laptop's n8n via **Tailscale Funnel** (ADR 0005, docs/n8n.md §6).
  No code change. **Koze's steps:** enable Funnel, `tailscale funnel --bg --set-path /webhook http://127.0.0.1:5678/webhook`,
  Azure `N8n__WebhookUrl` / `N8n__Secret` / `Chat__Url`, `.env` live values, re-import the assistant workflow.
  Then the manual check in `docs/specs/done/80-n8n-tailscale.md`. Demo: laptop awake (`caffeinate -dis`).
- Leftover: `Course.Price` (CSV `single_price`) imported but unused.

## Roadmap after that (one issue = one PR)
1. PR for #84 MCP server at `/mcp` (`list_courses`, `add_course` = draft, `add_video`; key `Mcp:Key`, docs/mcp.md). Koze: set `Mcp__Key` on Azure to use it live.
2. Newsletter (Yasmine): subscribe + one-click unsubscribe in code, sending via n8n. Issue to come.
3. #62 Lesson page `/Lesson/{course}/{n}` with AI presenter: PR open (base main), linked from /My. Koze to confirm the
   agent decisions in `docs/specs/done/62-lesson-page.md` Notes (403 message, drafts 404, admins may view).
4. Later, paid: chatbot on Microsoft Fabric.
- Team from the handbook: Marieke De Smet (founder, records, invoicing), Lotte Janssens (orders, accounts,
  support), Pieter Claes (editing, upload, catalogue), Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe
  (website).
