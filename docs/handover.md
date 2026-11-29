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
- Next (agreed direction 29/11): n8n for the live site via **Tailscale Funnel** to the laptop (only `/webhook/`
  public; n8n mails stay in local Mailpit; login mails stay on Mailtrap). ADR 0005 + issue to write.
- Leftover: `Course.Price` (CSV `single_price`) imported but unused.

## Roadmap after that (one issue = one PR)
1. MCP server in the site: `add_course` / `add_video`, reusing `CourseCatalogue` rules (C# SDK = new package: ask first). Issue to come.
2. Newsletter (Yasmine): subscribe + one-click unsubscribe in code, sending via n8n. Issue to come.
3. #62 Lesson page with AI presenter (SVG/CSS, members only, demo, €0). Uses the `Videos` table from #63.
4. n8n for the live site: Tailscale Funnel to the laptop (€0); Azure Container Apps (no ACR needed) = paid alternative.
5. Later, paid: chatbot on Microsoft Fabric.
- Team from the handbook: Marieke De Smet (founder, records, invoicing), Lotte Janssens (orders, accounts,
  support), Pieter Claes (editing, upload, catalogue), Yasmine El Amrani (marketing, newsletter), Tom Verhaeghe
  (website).
