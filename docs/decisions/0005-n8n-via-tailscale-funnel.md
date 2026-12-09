# 0005: The live site uses the laptop's n8n through Tailscale Funnel

Date: 29/11/2026 · Status: superseded by [ADR 0009](0009-n8n-and-agents-on-the-hermes-vm.md) (09/12/2026) · Issue: #80

## Context
The live site (Azure App Service F1, free) needs n8n for the invoice e-mail, the daily renewal reminder and the chat
assistant. n8n runs in Docker on Koze's laptop (`docker-compose.yml`). F1 can't run containers, and Mailtrap's
sandbox allows only 50 mails a month: weekly demos plus the final exam must not use them up.

## Options
| Option | Cost | Notes |
|---|---|---|
| **Tailscale Funnel** to the laptop | €0 | public https, only `/webhook/` forwarded; n8n's mails stay in local Mailpit. Works only while the laptop is on. |
| Azure Container Apps (public n8n image) | paid after the free grant | needs an Azure Files volume for n8n's SQLite data, and a public n8n editor to protect. |
| Azure Container Registry (ACR) | ~€5/month | not needed at all: the public `n8nio/n8n` image can be pulled directly. |
| ngrok / Cloudflare Tunnel | €0 | ngrok's free address changes; Cloudflare needs a domain. Tailscale is already installed. |

## Decision
Tailscale Funnel with `--set-path /webhook`: the site reaches `https://<mac>.<tailnet>.ts.net/webhook/…`; the n8n
editor is not reachable from the internet. n8n keeps sending to the local Mailpit. Login e-mails stay on Mailtrap
(they must work when the laptop is off, and an SMTP port open to the internet would invite spam).
Steps: `docs/n8n.md` §6.

## Consequences
- €0, no new Azure resource, one n8n for local and live (switch in `.env`).
- Laptop off → no invoice e-mail, chat or reminder; the order and invoice still work (`N8nNotifier` logs a warning,
  checkout can wait up to its 10 s timeout). The chat bubble stays visible and fails; empty `Chat__Url` hides it.
- The e-mail webhook checks `X-LoopCasts-Secret`; the chat webhook is public by design (anyone could spend the free
  Groq quota, 1 000 requests/day). Fine for a prototype; a real business hosts n8n with rate limits.
- Real hosting later = Container Apps + a volume, a real SMTP account instead of the Mailpit credential; the site only
  needs new `N8n:*`/`Chat:Url` values.
