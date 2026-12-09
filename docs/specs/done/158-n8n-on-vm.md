# n8n and Mailpit run on the Hermes VM  (#158)
Status: done · Area: infra · Tests: full suite (no new logic)

## Goal
Live mail and the live chat go site → Tailscale Funnel → Koze's laptop → n8n, so they fail when the laptop sleeps
(live ticket: "Not e-mailed (n8n didn't answer)"). Move the production n8n + Mailpit to the always-on Hermes VM, with
only n8n's webhook paths public over HTTPS. The laptop compose stays for development.
As Marieke, I want n8n on the VM, so that live mail and the chat work when the laptop is off.

## Acceptance criteria
1. [x] Docker on the VM; n8n + Mailpit from the repo's compose setup, ports bound to 127.0.0.1, restart on reboot.
2. [x] Caddy with automatic HTTPS on the VM's free Azure DNS name; only `/webhook/*` (incl. the chat) reaches n8n,
   every other path answers 404.
3. [x] NSG: 80/443 open; SSH only from one address (how to change it documented; `az vm run-command` always works);
   editor + Mailpit only through an SSH tunnel (command documented).
4. [x] Workflows imported from `n8n/workflows`; live `N8n__WebhookUrl`, `Chat__Url`, `N8n__Secret` point to the VM
   (a new secret, never printed: VM `.env` chmod 600 + App Service setting).
5. [x] Verified on live: an order mail lands in the VM's Mailpit; the live chat answers or shows its fallback.
6. [x] ADR 0009 (supersedes 0005); RAM with everything running in the handover.

## Affected code
- `docker-compose.vm.yml` (new: restart, `WEBHOOK_URL`, Caddy), `n8n/Caddyfile` (new), `docker-compose.yml` (comment)
- ADR 0009 (new), ADR 0005 (superseded), `docs/n8n.md` §1 + §6, `docs/deploy-azure.md`, `docs/architecture.md`, `docs/mcp.md`
- Migration: none
- Security: no key, IP address or host name in the repo; the editor is never public; webhook secret checked by n8n

## Out of scope
- Moving the Hermes agents (#161); a real mail provider (Mailpit stays the only n8n mail server).

## Reviews
- Reviewer (business): criteria 1-5 met and verified; fixed: RAM in the handover, a "first time on the VM" list, the
  SSH-key line (an explicit append, Koze only). Left: none.
- Reviewer (security): no host name, address or secret in the repo; Caddy proxies only `/webhook/*`. Left: the public
  chat can spend the Groq quota (ADR 0009); resource names in the docs (not secrets); git history not audited (HARD RULE 5).
- Reviewer (UX): errors stay visible ("not e-mailed", the chat's "Sorry"). Left: none.

## Notes
- Decisions by default (Koze to confirm): Caddy as a container in the same compose (no host install); one public path
  `/webhook/*`; a NEW n8n secret (made on the VM); the SSH rule now allows this laptop's current address (it allowed
  another one before); this laptop's key could not be added (a lasting access change: Koze's step, docs/n8n.md §6).
- Root cause of the credential warning: `import:credentials --separate` reads one object per file; the repo files are
  arrays, so they are imported one file at a time now.
- Measured 09/12 with n8n + Mailpit + Caddy + Hermes running: 1.5 GiB used, 6.0 GiB available (n8n 440 MiB, Caddy
  12 MiB, Mailpit 8 MiB). Live check: simulated order SIM-2026-0018 → its invoice mail in the VM's Mailpit; the chat
  answers "Sorry, the assistant isn't available right now" + Ask a person (no Groq key yet). Simulation removed.
- Tests: full suite 617 green (no new logic).

## Manual check
- Live: start the Simulation (Calm, 5 min) → a paid simulated order → its invoice mail in the VM's Mailpit; Remove.
- Live: open the chat bubble → an answer, or the "Sorry…" fallback until the Groq key is set.
