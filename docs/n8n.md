# n8n: e-mails and reminders for LoopCasts

n8n does the automation around the site: the invoice e-mail, the daily renewal reminder and the chat assistant.
Locally it runs in Docker next to **Mailpit**, a fake mail server.
Login e-mails ("Forgot password?", "Change e-mail") are **not** in n8n: the site sends them itself over SMTP, so
nobody gets locked out when n8n is down (#27). What goes where, and why: [ADR 0001](decisions/0001-n8n-or-code.md).

> **Mailpit is the only mail server.** Every e-mail n8n and the site send ends up in Mailpit's web page
> (http://localhost:8025). No real inbox can receive anything, so testing with real customer
> addresses is safe: nothing leaves your computer.

| What | Where |
|---|---|
| n8n editor | http://localhost:5678 |
| Mailpit (all sent e-mails) | http://localhost:8025 |
| SMTP for n8n | `mailpit:1025` (inside Docker) |
| SMTP for the site (login e-mails) | `localhost:1025` (`Smtp:*` in appsettings.Development.json) |
| The site, seen from n8n | `http://host.docker.internal:5180` (`LOOPCASTS_SITE_URL`) |
| The site, seen by a visitor (chat links) | `http://localhost:5180` (`LOOPCASTS_PUBLIC_URL`; on a server: the public address = the site's `App:BaseUrl`) |
| Workflows / credentials | `n8n/workflows/*.json`, `n8n/credentials/*.json` (no secrets: the Groq key is added in the UI) |
| The live site's n8n (on the Hermes VM) | §6 below, [ADR 0009](decisions/0009-n8n-and-agents-on-the-hermes-vm.md) |
| Chat assistant (FAQ, prompt, tests) | `n8n/knowledge/`, `n8n/eval/`, `docs/ai-evaluation.md` |

## 1. First time (development, on the laptop)
```bash
# a shared secret: the site sends it to n8n, n8n sends it back to the site's API
echo "LOOPCASTS_SECRET=$(openssl rand -hex 24)" > .env          # .env is git-ignored
dotnet user-secrets set "N8n:Secret" "<the same value>"          # copy it from .env, don't print it in class
dotnet user-secrets set "N8n:WebhookUrl" "http://localhost:5678/webhook/loopcasts"

docker compose up -d                                             # n8n + Mailpit
for f in groq mailpit-smtp; do docker compose exec n8n n8n import:credentials --input=/loopcasts/credentials/$f.json; done   # Mailpit + an empty "Groq"
docker compose exec n8n n8n import:workflow --separate --input=/loopcasts/workflows
docker compose exec n8n n8n publish:workflow --id=lcEmailsFlow0001
docker compose exec n8n n8n publish:workflow --id=lcRenewalFlow001
docker compose exec n8n n8n publish:workflow --id=lcAssistant00001
docker compose exec n8n n8n publish:workflow --id=lcStaffFlow00001   # #95 "Staff changes"
docker compose restart n8n                                       # published workflows start after a restart
```
Then open http://localhost:5678 and create the n8n owner login (local only, your own e-mail + password).
For the chat assistant: Credentials → **Groq** → paste your API key (https://console.groq.com/keys) → Save, and
`dotnet user-secrets set "Chat:Url" "http://localhost:5678/webhook/6f0d3c1e-2b7a-4c8e-9a51-1c2d3e4f5a60/chat"`.
Start the site as usual (`dotnet watch`, port 5180).

## 2. Every day
```bash
docker compose up -d      # start (data stays in the Docker volume n8n_data)
docker compose down       # stop
docker compose logs -f n8n
```
Changed a workflow JSON? Run the `import:workflow` + `publish:workflow` + `restart` lines again (same ids → updated, not doubled).
Changed it in the n8n editor? Export it back into the repo:
`docker compose exec n8n n8n export:workflow --id=lcRenewalFlow001 --pretty --output=/tmp/w.json` and copy it out with `docker compose cp`.

## 3. Workflow "LoopCasts e-mails" (`lcEmailsFlow0001`)
`Webhook POST /webhook/loopcasts` → **Secret OK?** (header `X-LoopCasts-Secret` = `LOOPCASTS_SECRET`, else ignored)
→ **Which event?** → `invoice.created`: *Invoice e-mail* → Mailpit; `customer.disabled` / `customer.erased` (#94,
`to` + `name` only): *Disabled e-mail* / *Erased e-mail*; `staff.offboarded` / `staff.onboarded` (#95): the workflow
**Staff changes** (§3b); `ticket.replied` (#96): *Ticket reply e-mail* (plain text: our reply, and "answer on My
courses or the contact page": replies to the mail don't reach us); `agent.report` (#99): *Agent report e-mail* (an
agent's report to staff, e.g. the Monday finance summary: `to`, `subject`, `text`); `newsletter.mail` (#87): *Newsletter
e-mail* (a confirmation link or a newsletter, plain text written by the site: `to`, `subject`, `text`); any other event:
*Other event: ignore*.
A new event needs the workflow re-imported (§1: import, publish, restart), else n8n answers OK and drops it.

The site sends (`Services/N8nNotifier.cs`):
```jsonc
// after a payment (once per invoice)
{ "event": "invoice.created", "to": "ann@example.com", "name": "Ann Peeters", "invoiceNumber": "2026-0007",
  "description": "Yearly subscription", "total": 180.29,
  "invoiceUrl": "https://…/Invoice?number=2026-0007",
  "setPasswordUrl": "https://…/Identity/Account/ResetPassword?code=…" }   // null if the customer has a password
// #96: Support answered a ticket in Admin › Tickets
{ "event": "ticket.replied", "to": "ann@example.com", "name": "Ann Peeters", "reference": "T-12", "subject": "Team seats",
  "message": "Open My courses › Your team.", "myUrl": "https://…/My#tickets", "contactUrl": "https://…/Contact" }
```
(Until #27 there was also an `email` event for the login e-mails. They now go out from the site:
`Services/LoginEmailSender.cs`. Test it with n8n stopped: `docker compose stop n8n`, "Forgot password?", look in Mailpit.)
Invoice e-mail text (in the workflow, loopcasts-ui §6): "Hi Ann, Thanks for your order. Your invoice 2026-0007 for
Yearly subscription is ready: €180.29 incl. VAT, already paid." + "View or print your invoice" (+ "Your login is ready too.
Choose your password first; the link works for 24 hours." for a new customer).

## 3b. Workflow "Staff changes" (`lcStaffFlow00001`, #95)
Started by "LoopCasts e-mails" for `{ "event": "staff.offboarded" | "staff.onboarded", "id": 7, "email", "name" }`.
Leaver: **Find n8n user** (n8n API `GET /users/{email}`) → found and `LOOPCASTS_N8N_TRANSFER_PROJECT` set? **Remove n8n user** (`DELETE /users/{id}?transferId=…`: their
workflows and credentials move to that project first; without `transferId` n8n would delete them, so without the
setting their user stays and the report says ⚠️ manual);
joiner: **Invite n8n user** (`POST /users`, role member). A Code node turns the API's answer into one line, and
**Report to the site** posts it to `/api/automation/staff-changes/{id}/steps` (`{ system: "n8n", status:
"done" | "manual" | "failed", detail }`, header `X-LoopCasts-Secret`). The report in Admin › People shows it.

The n8n API key lives on the n8n side, never in the site: n8n › Settings › n8n API → create a key → put it in `.env`
as `LOOPCASTS_N8N_API_KEY=…` → `docker compose up -d n8n`. Without it, the report says ⚠️ manual with what to do.
#143: the event names the site that sent it (`site` = `App:BaseUrl`), and **Report to the site** posts back there:
the laptop's site (`http://localhost:5180` → `http://host.docker.internal:5180`) or a known address (`LOOPCASTS_SITE_URL`,
`LOOPCASTS_PUBLIC_URL`); anything else goes to `LOOPCASTS_SITE_URL` (compared without case or a trailing `/`: live's `App__BaseUrl` must be one of
those two). So one n8n serves both sites. A line n8n never
reports turns ❌ failed after a minute on the site (`StaffChanges.ReportWithin`), with what to do by hand.

## 4. Workflow "Renewal reminder" (`lcRenewalFlow001`)
`Every day at 08:00` (Ghent time; or **Run now (test)** in the editor)
→ `GET {LOOPCASTS_SITE_URL}/api/automation/expiring?days=14` → one **Reminder e-mail** per account
→ `POST {LOOPCASTS_SITE_URL}/api/automation/reminded` `{"accountId":5,"endsOn":"2026-10-20"}`.

The site's API (`Api/AutomationApi.cs`, `Services/RenewalReminders.cs`):
- Both endpoints need the header `X-LoopCasts-Secret` with the site's `N8n:Secret` → otherwise **401**. No secret set = always 401.
- `expiring`: active accounts ending between today and today + days (1–60), not reminded for that end date yet.
  Team colleagues are left out (only the buyer can renew); lifetime accounts never end.
  Each item: `accountId, email, name, plan, endsOn, endsOnText, renewUrl`.
- `reminded`: stores the end date in `Account.RemindedFor` → the same reminder is never sent twice. After a renewal the
  end date changes, so the next period gets its own reminder.

Test it now instead of waiting for 08:00:
```bash
docker compose exec -e N8N_RUNNERS_BROKER_PORT=5690 n8n n8n execute --id lcRenewalFlow001
```
(the extra port: the running n8n already uses the default one). Run it twice: the second run sends nothing.

## 5. Workflow "LoopCasts assistant" (`lcAssistant00001`): the chat on the site
`Chat on the website` (Chat Trigger, public, embedded, only http://localhost:5180 and the live site may embed it)
→ **Get the FAQ** (HTTP GET `/api/public/faq` = `n8n/knowledge/faq.md` + the answers Marieke approved; on an error the
chat goes on without it) → **LoopCasts assistant** (AI Agent, rules in `n8n/knowledge/system-prompt.md`, which ends
with that FAQ: #186, the answer never depends on the model choosing a tool; the question comes from the trigger)
with **Model (swap here)** (Groq `openai/gpt-oss-120b`, temperature 0.2, max 2000 tokens, retry 3× on failure,
credential "Groq"), **Chat memory (per session)** (last 10 messages of that chat, key = the trigger's session id) and
two tools that call the site's read-only public API: `courses` → `/api/public/courses`, `plans` → `/api/public/plans`.
→ **Check answer** (Code node, #29), the safety net after the AI:
- no answer (the model call failed: bad key, quota, timeout; the agent is set to *continue on error*) → "Sorry, the
  assistant isn't available right now. See courses or prices, or mail support@…";
- JSON or a code block → "Sorry, I couldn't answer that properly. See courses or prices, or mail support@…";
- a bare `/Pricing`, `/Order?plan=…`, `/Identity/…` path, a relative link or a link to another host → a markdown link
  on `LOOPCASTS_PUBLIC_URL`;
- a card or bank number in the visitor's question (#76) → the answer always starts with "Never share card or bank
  details in a chat…" plus the Pricing link (unless the model already warned), and any such number in the answer
  becomes `[hidden]`. The model refused the card but skipped the warning in 2 of 3 eval runs; a prompt can't promise it.
- the assistant can't help (it points to support@, or the model failed) → **Ask a person** (#96): a link to
  `/Contact?from=chat&q=<the question>` (card/bank numbers hidden). The visitor types their e-mail in the site's form,
  never in the chat; sending it makes a ticket marked *chat* in Admin › Tickets. No extra API or secret.

The Chat Trigger answers with the output of the **last node** (Respond: *When Last Node Finishes*), so the visitor
gets the checked text, not the agent's raw answer. Every URL the site's API gives is already full (`App:BaseUrl`):
`url`, `pricingUrl`, `orderUrl`, and the paths in the FAQ. Test the node without n8n: `node n8n/eval/check-answer.test.mjs`
(also runs in CI).

The site shows the n8n chat widget bottom-right (`Pages/Shared/_Chat.cshtml`) only when `Chat:Url` is set, with
"Answers by an AI assistant" under the input. Another site address? Change *Allowed origins* in the Chat Trigger
(n8n doesn't accept an expression there). Changed the prompt? Edit `system-prompt.md` **and** the agent's system message
(a unit test checks they are equal). Test questions and results: `docs/ai-evaluation.md`.

### When the model says "busy" (503) or "quota exceeded" (429)
- **503 high demand**: Google is overloaded for a moment. Node *Model (swap here)* → Settings → **Retry On Fail** on,
  Max Tries 3, Wait Between Tries 5000 ms. Then the visitor gets an answer instead of an error.
- **429 quota exceeded**: the free daily limit is used up (Gemini free: 20 requests/day per model; one chat answer =
  2–3 requests). Retrying doesn't help; switch to a model with a bigger free limit (below).
- Changed the model in the editor? **Save is not enough: click Publish.** The chat on the site runs the *published*
  version; Save only changes the draft. (From the repo: `import:workflow` → `publish:workflow` → `restart`, as in §1.)
- Imported a workflow from the command line? **Reload the editor tab** (Cmd+R) before you touch it. An open tab keeps
  the old version, and Save there overwrites the import without a warning. (n8n keeps every saved version, so nothing is lost: it can be restored from the workflow history.)

### Why Groq (since 12/10/2026; before: Google Gemini)
Gemini's free tier allowed 20 requests a day per model and was often "busy" (503): the first evaluation got only 3 of
15 answers. Groq's free plan: `openai/gpt-oss-120b` with 30 requests/min and 1 000/day, fast, supports tool calling,
doesn't train on API data. No credit card.
Max tokens is 2000, not 700: gpt-oss is a reasoning model and its hidden reasoning counts toward the limit; 2000 is a
ceiling, a short answer costs the same.

### Swapping the model (any provider)
1. Make a credential for the provider (n8n → Credentials → Add → e.g. **Groq**, **Google Gemini(PaLM) Api**, **Azure OpenAI**).
2. In the workflow: delete *Model (swap here)*, add the provider's **Chat Model** node, pick the model, Options →
   temperature 0.2; connect it to the agent's *Chat Model* input; name it *Model (swap here)*; Settings → Retry On Fail.
   **Save, then Publish.**
3. Export it to the repo (§2): keep the credential reference pointing to the key-less placeholder in
   `n8n/credentials/` (every n8n has its own credential ids). Run `node n8n/eval/run-eval.mjs <chat URL>` again.
Watch the free limit of 8 000 tokens per minute: each answer uses roughly 2 000–4 000 tokens (prompt ~500 + FAQ ~1 000, always since #186, + chat history), so a fast burst of
questions can hit it. For the evaluation that is fine (7 s between questions); for a busy site, use a paid plan or Azure.

A local model (Ollama) is free and private, but this laptop (M1, 8 GB) only runs small models that follow the rules and
call tools poorly; not recommended for the demo.

### Switching the model to Azure AI Foundry later
The model is one node, so nothing else changes:
1. Azure portal → **Azure AI Foundry** → create a project (region West Europe or Sweden Central) → *Models + endpoints*
   → deploy e.g. `gpt-4.1-mini`. Note the resource name, the deployment name and a key.
2. n8n → Credentials → **Azure OpenAI** (`azureOpenAiApi`): resource name, API key, API version (as shown in Foundry).
3. In the workflow: delete *Model (swap here)*, add **Azure OpenAI Chat Model**, model = your deployment name,
   temperature 0.2, connect it to the agent's *Chat Model* input, save and publish.
4. Run `node n8n/eval/run-eval.mjs <chat URL>` again and compare with the Groq results.
Why: with Azure the prompts are not used to train models and stay in the EU region you choose (see docs/ai-evaluation.md).

## 6. The live site uses the n8n on the Hermes VM (#158, ADR 0009)
Production n8n + Mailpit run in Docker on Koze's Azure VM `hermes-vm` (resource group `RG-HERMES`), from this repo
(`/opt/loopcasts`, a clone) with `docker-compose.vm.yml` on top: restart on reboot, and **Caddy** in front with a free
HTTPS certificate for the VM's Azure DNS name (`<label>.belgiumcentral.cloudapp.azure.com`). Only `/webhook/*` is
public (the e-mail webhook and the chat); the editor and Mailpit stay on the VM's 127.0.0.1. The laptop compose (§1)
is for development only. Until 09/12 the live site used the laptop through Tailscale Funnel (ADR 0005, superseded).

| Mail | Goes to | Why |
|---|---|---|
| Invoice, reminder, ticket reply (n8n) | **the VM's Mailpit** (through the SSH tunnel below) | no quota, nothing reaches a real inbox |
| Login e-mails (site) | **Mailtrap** sandbox (#64) | must work even when the VM is down |

**Run a command on the VM** (always works with your Azure login, no SSH needed):
```bash
az vm run-command invoke -g RG-HERMES -n hermes-vm --command-id RunShellScript \
  --scripts 'cd /opt/loopcasts && docker compose -f docker-compose.yml -f docker-compose.vm.yml ps'
```
**Editor and Mailpit** = an SSH tunnel, then http://localhost:5678 and http://localhost:8025 on your laptop:
```bash
ssh -N -L 5678:127.0.0.1:5678 -L 8025:127.0.0.1:8025 azureuser@loopcasts-n8n.belgiumcentral.cloudapp.azure.com
```
SSH only works from the address in the NSG rule `default-allow-ssh`, with a key the VM knows. New address (other
network) or a new key:
```bash
az network nsg rule update -g RG-HERMES --nsg-name hermes-vmNSG -n default-allow-ssh \
  --source-address-prefixes "$(curl -s https://api.ipify.org)/32"
```
A new key: append your **public** key to `/home/azureuser/.ssh/authorized_keys` (e.g. with `az vm run-command`, `>>`
so the other keys stay). Only Koze adds keys: it is a lasting way in.
The first time in the editor: create the n8n owner login, then Credentials → **Groq** → paste the API key → Save.

**First time on the VM** (done 09/12/2026; to rebuild): Docker (`apt install docker.io docker-compose-v2`), then as
root (`az vm run-command`, so the clone belongs to root and `git pull` works the same way later):
`git clone https://github.com/massirr/loopcasts-web.git /opt/loopcasts`; write `/opt/loopcasts/.env` with `umask 077`
(the four values below, the secret from `openssl rand -hex 24` on the VM); `docker compose -f docker-compose.yml -f
docker-compose.vm.yml up -d`; the `import:credentials` (per file, §1), `import:workflow`, `publish:workflow` and
`restart` lines of §1 with `-T` and the same `-f` files. Azure: DNS name on the public IP (`az network public-ip update
--dns-name <label>`), NSG rule for 80/443. Copy the secret to `N8n__Secret` without printing it.

**Update the workflows** after a change in `n8n/workflows` is on `main`:
```bash
az vm run-command invoke -g RG-HERMES -n hermes-vm --command-id RunShellScript --scripts 'cd /opt/loopcasts && \
  git pull -q && C="docker compose -f docker-compose.yml -f docker-compose.vm.yml" && \
  $C exec -T n8n n8n import:workflow --separate --input=/loopcasts/workflows && \
  for id in lcEmailsFlow0001 lcRenewalFlow001 lcAssistant00001 lcStaffFlow00001; do $C exec -T n8n n8n publish:workflow --id=$id; done && \
  $C restart n8n'
```
**Mail stays** (#191): on the VM Mailpit keeps its mail in the volume `mailpit_data` (`MP_DATABASE`), so the nightly
shutdown loses nothing; it keeps the newest 500 messages (Mailpit's default). The laptop's Mailpit still starts empty.
**The VM's `.env`** (`/opt/loopcasts/.env`, chmod 600, never in git): `LOOPCASTS_SECRET` (= the live `N8n__Secret`;
made on the VM with `openssl rand -hex 24`), `LOOPCASTS_SITE_URL` + `LOOPCASTS_PUBLIC_URL` (the live site),
`LOOPCASTS_N8N_HOST` (the DNS name), `LOOPCASTS_N8N_TRANSFER_PROJECT` (#184: the n8n owner's personal project, from
n8n's `project` table) and `LOOPCASTS_N8N_API_KEY` (n8n › Settings › n8n API, made in the editor by the owner; none
since the 12/12 owner reset: until then a leaver's n8n line says "manual"). After a change: `$C up -d n8n`. Live App Service settings: `N8n__WebhookUrl` = `https://<host>/webhook/loopcasts`,
`Chat__Url` = `https://<host>/webhook/6f0d3c1e-2b7a-4c8e-9a51-1c2d3e4f5a60/chat`, `N8n__Secret`. The VM's IP address is not
in the repo (the DNS name is, in the SSH line above: Koze's choice, 13/12).
**Every published workflow with a Webhook or Chat Trigger is public**: give each new one its own secret check.
`LOOPCASTS_SECRET` also opens the live `/api/automation/*` (customer e-mails): leaked → new value in `.env` and Azure.
Check from outside: `curl -s -o /dev/null -w '%{http_code}\n' -X POST https://<host>/webhook/loopcasts` → 200;
`https://<host>/` → 404 (editor not public).

Optional: an *HTML → PDF* node (e.g. Gotenberg) on `invoiceUrl` to attach a PDF. The link is enough for the prototype.

## 7. Pitfalls (learned the hard way)
- Docker Desktop + external disk: a stopped container with a bind mount on /Volumes may refuse to start again
  ("file exists"). Restart Docker Desktop.
- Changed a workflow in the editor? Export it to the repo (§2), or the repo and n8n drift apart.
- Credential ids differ per n8n install: the repo JSON points to the key-less placeholders in `n8n/credentials/`;
  never import those placeholders over a credential that already has a key.
- Free-tier limits change often: check the provider's page before blaming the workflow.
- Save vs Publish, reloading the editor tab, Groq's tokens/minute: §5. The two site addresses: the table at the top.
