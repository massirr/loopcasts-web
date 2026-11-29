# Live site uses the laptop's n8n through Tailscale Funnel  (#80)
Status: done · Area: infra · Tests: full suite

## Goal
The live site gets invoice e-mails, renewal reminders and the chat assistant from the n8n on Koze's laptop, reached
through Tailscale Funnel. €0, no paid n8n host, and n8n's e-mails stay in the local Mailpit (no Mailtrap quota).
As a developer demoing LoopCasts, I want the live site to use my laptop's n8n, so that every automation works live for free.

## Acceptance criteria
1. [x] Given Funnel is on, when the live site sends an event, then it reaches n8n on `https://<mac>.<tailnet>.ts.net/webhook/…`; the n8n editor is **not** reachable from the internet.
2. [x] Given a live order is paid, when n8n sends the invoice e-mail, then it lands in the local Mailpit.
3. [x] Given the chat is embedded on the live site, then the Chat Trigger accepts the live origin and its links point to the live site.
4. [x] Given n8n is in live mode, when the renewal reminder runs, then it calls the live site's API with the shared secret.
5. [x] Given the laptop is off, when a customer pays, then order and invoice still work (only the e-mail is skipped, logged).
6. [x] Switching local ↔ live = one `.env` change + `docker compose up -d`; steps in `docs/n8n.md`, decision in ADR 0005.

## Affected code
- `docker-compose.yml` (comment only; the `.env` switch already worked), `.env` (git-ignored)
- `n8n/workflows/loopcasts-assistant.json`: Chat Trigger allowed origins + the live site
- No C# change: `N8nNotifier`, `_Chat.cshtml`, `AutomationApi` already read `N8n:*` / `Chat:Url`
- `docs/n8n.md` §6 (replaces "On a server (later)"), `docs/deploy-azure.md`, `docs/decisions/0005-n8n-via-tailscale-funnel.md`
- Migration: none
- Security: only `/webhook/` public; the e-mail webhook checks `X-LoopCasts-Secret`; no tailnet name in the repo

## Out of scope
- Hosting n8n on Azure (Container Apps) or ACR: rejected in ADR 0005.
- Login e-mails: stay on Mailtrap (#64).

## Reviews
- Reviewer (Business): duplicate §6, contradicting old §6, no re-import step for allowedOrigins, misleading ADR line on the chat widget → criteria 2, 3, 5, 6. All fixed.
- Reviewer (Security): Funnel scope and secret check sound; no secrets or tailnet name in the repo; docs now say every published webhook is public → criterion 1. Left: non-constant-time secret compare in the n8n IF, open chat webhook (Groq quota), both accepted in ADR 0005.
- Reviewer (UX): laptop off can add up to 10 s to checkout and shows a failing chat bubble → criterion 5. Left: documented, not changed in code (Funnel relay normally fails fast).

## Notes
- Decisions by Koze: Tailscale Funnel for n8n; n8n mails to local Mailpit; login mails stay on Mailtrap (chat, 29/11/2026).
- Tests: no new test (config + docs). Full suite 279 green; `check-answer.test.mjs` green. Chat CORS checked on the local n8n: localhost and live origin echoed, a foreign origin not.
- Criteria 1, 2, 4 on the real Funnel: verified once Koze enabled Funnel (Manual check below); path mapping from Tailscale docs.

## Manual check
- Local mode unchanged: `http://localhost:5180/Order` → pay → invoice e-mail in http://localhost:8025.
- Live mode: `curl -s -o /dev/null -w '%{http_code}' https://<mac>.<tailnet>.ts.net/` → 404 (editor hidden);
  live order on https://loopcasts-koze.azurewebsites.net → invoice e-mail in local Mailpit; chat answers on the live site.
