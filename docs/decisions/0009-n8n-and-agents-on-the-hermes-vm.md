# 0009: n8n and the agents run on the Hermes VM

Date: 09/12/2026 · Status: accepted (Koze approved the design, 09/12) · Issues: #158, #161
Supersedes [ADR 0005](0005-n8n-via-tailscale-funnel.md) (n8n on the laptop through Tailscale Funnel).

## Context
The live site sent its invoice mails and chat questions to n8n on Koze's laptop (site → Tailscale Funnel → laptop).
When the laptop slept, or a network blocked Tailscale, mails and the chat failed (live ticket: "Not e-mailed (n8n
didn't answer)"). Koze already pays for one always-on Azure VM, `hermes-vm` (Standard_B2s_v2: 2 burstable vCPU,
7.7 GB RAM, Belgium Central), which runs his Hermes Agent profiles and a local Ollama model. The agents of ADR 0008
run there too. The App Service stays F1 (free, no containers).

## Options
| Option | Cost | Notes |
|---|---|---|
| Keep the laptop + Funnel | €0 | fails whenever the laptop sleeps |
| Azure Container Apps for n8n | paid after the free grant | a volume for n8n's data, one more resource to secure |
| **Docker on the existing VM, Caddy in front** | €0 extra (the VM is already paid) | free HTTPS on the VM's Azure DNS name; the VM is shared with Koze's other work |

## Decision
1. n8n + Mailpit run on the VM from the repo's own compose file, plus `docker-compose.vm.yml` (restart on reboot,
   Caddy). Ports of n8n (5678) and Mailpit (8025) are bound to 127.0.0.1.
2. **Caddy** gets a Let's Encrypt certificate for the VM's free Azure DNS name (`<label>.belgiumcentral.cloudapp.azure.com`)
   and forwards **only `/webhook/*`** (the e-mail webhook with its secret, the chat). Everything else answers 404.
3. Network (NSG): 80/443 open; SSH only from one address; the n8n editor and Mailpit only through an SSH tunnel.
   `az vm run-command invoke -g RG-HERMES -n hermes-vm` always works with the Azure login (no SSH needed).
4. Live settings `N8n__WebhookUrl`, `Chat__Url` and a **new** `N8n__Secret` point to the VM. The secret was generated
   on the VM (`.env`, chmod 600) and copied to the App Service setting without being shown.
5. Mailpit stays the only mail server n8n uses (ADR 0007: simulated customers, no live test mail). The site's own
   login e-mails stay on Mailtrap (they must work even when the VM is down, ADR 0001 rule 4).
6. The laptop compose (`docker-compose.yml` alone) stays for development.

## Consequences
- Live mail and the chat no longer depend on the laptop. The VM is now production: back up `~/.hermes` and the
  `n8n_data` volume before big changes; never touch Koze's other Hermes profiles.
- The DNS name and the VM's address are not in the repo (public); they live in Azure settings and the VM's `.env`.
- The chat webhook is public by design (as before): anyone could spend the Groq free quota. A real business adds a
  rate limit in Caddy or n8n.
- One VM = one point of failure for mail, chat and agents. The site itself keeps working without it (orders,
  invoices and payments are code, ADR 0001); n8n events are logged as "not e-mailed".
