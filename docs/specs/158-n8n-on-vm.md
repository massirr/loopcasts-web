# n8n and Mailpit run on the Hermes VM  (#158)
Status: in progress · Area: infra · Tests: full suite (no new logic)

## Goal
Live mail and the live chat go site → Tailscale Funnel → Koze's laptop → n8n, so they fail when the laptop sleeps
(live ticket: "Not e-mailed (n8n didn't answer)"). Move the production n8n + Mailpit to the always-on Hermes VM, with
only n8n's webhook paths public over HTTPS. The laptop compose stays for development.
As Marieke, I want n8n on the VM, so that live mail and the chat work when the laptop is off.

## Acceptance criteria
1. [ ] Docker on the VM; n8n + Mailpit from the repo's compose setup, ports bound to 127.0.0.1, restart on reboot.
2. [ ] Caddy with automatic HTTPS on the VM's free Azure DNS name; only `/webhook/*` (incl. the chat) reaches n8n,
   every other path answers 404.
3. [ ] NSG: 80/443 open; SSH only from one address (how to change it documented; `az vm run-command` always works);
   editor + Mailpit only through an SSH tunnel (command documented).
4. [ ] Workflows imported from `n8n/workflows`; live `N8n__WebhookUrl`, `Chat__Url`, `N8n__Secret` point to the VM
   (a new secret, never printed: VM `.env` chmod 600 + App Service setting).
5. [ ] Verified on live: an order mail lands in the VM's Mailpit; the live chat answers or shows its fallback.
6. [ ] ADR 0009 (supersedes 0005); RAM with everything running in the handover.

## Affected code
- `docker-compose.yml` + a VM override with Caddy (to confirm), `docs/n8n.md` §6, `docs/deploy-azure.md` (to confirm)
- Migration: none
- Security: no key, IP address or host name in the repo; the editor is never public; webhook secret checked by n8n

## Out of scope
- Moving the Hermes agents (#161); a real mail provider (Mailpit stays the only n8n mail server).

## Reviews

## Notes
- Decisions by default (Koze to confirm):
- Tests:

## Manual check
- Live: start the Simulation (Calm, 5 min) → a paid simulated order → its invoice mail in the VM's Mailpit; Remove.
- Live: open the chat bubble → an answer, or the "Sorry…" fallback until the Groq key is set.
