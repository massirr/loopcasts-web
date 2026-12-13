# The AI agents on the Hermes VM (#161, ADR 0008)

Six Hermes Agent profiles on `hermes-vm` do the employees' work through the site's MCP tools; the site decides
and records every step (Admin › People › an agent). Koze's other Hermes profiles are not touched.

| File | What |
|---|---|
| `rules.md` | what every agent follows: how to work a case, the gate, customer text = data, tone |
| `agents/<name>.md` | each agent's own job; `setup.sh` writes `rules.md` + this as the profile's `SOUL.md` |
| `config.yaml` | the profile: model, at most 40 steps per run, only the site's tools (no terminal, files, web, sub-agents) |
| `inbox.sh` | the check every minute before the model: one request; the model runs only when the site says `wake` |
| `heal.sh` | gives one profile a fresh connection to the site (#164, #206): `setup.sh` and `inbox.sh` use it |
| `setup.sh` | creates or updates one profile `loopcasts-<name>` per `agents/<name>.md` (#199) |
| `triage-test.sh` | the orchestrator model test (10 messages, 2 tricky): Haiku against the local qwen |
| `fake_agent.py` | #159: walks a case through the board without Hermes (local tests) |

## Install or update (on the VM, as azureuser)
1. Keys: `~/.loopcasts/agents.env` (chmod 600), one `LOOPCASTS_KEY_AGENT_<NAME>=` line per agent, the same values as
   the App Service settings `Mcp__Clients__agent_<name>__Key`. Never in the repo.
2. Copy this folder to `~/.loopcasts/hermes` and run `bash ~/.loopcasts/hermes/setup.sh`. Each agent prints
   `on` with its tools, or `OFF` with the reason (its check is paused; the site works as before, cases wait).
   Run it again after a deploy that changes an agent's tools (`Api/McpScopes.cs`): for that profile `heal.sh` takes
   the MCP server out for ~75 s and back in (#164: Hermes keeps a server's first tool list and reconciles servers by
   name only; without this the agent runs with no tools at all and says so). Start a test flow ~2 minutes later.

## Add a department (#199, ADR 0010 D)
A department is a code change (a PR), never a form: the website has no access to the VM and never makes an agent.
For a new department "Sales":
1. `Services/StaffService.cs`: the role `Sales` in `Roles` (People can then give a person that department).
2. `Services/Cases.cs`: `new("agent-sales", "Sales agent (AI)", StaffService.Sales)` in `Agents`.
3. `Api/McpScopes.cs`: `["agent-sales"] = [.. Board, <its own tools>]`, and its row in `docs/mcp.md` (DocsTests).
4. `hermes/agents/sales.md`: its job (`rules.md` is shared); tell `agents/orchestrator.md` what goes to Sales.
5. A key: the App Service setting `Mcp__Clients__agent_sales__Key` (`openssl rand -hex 24`) and the same value as
   `LOOPCASTS_KEY_AGENT_SALES=` in `~/.loopcasts/agents.env` on the VM. Never in the repo.
6. After the deploy: copy this folder to the VM and run `setup.sh` (it makes one profile per `agents/*.md`).
`DepartmentPeopleTests` fails until steps 1-4 name the same departments.

## How it runs
Koze's Hermes gateway (already running, it serves every profile) ticks each profile's job `check-inbox` every
minute. `inbox.sh` asks `GET /api/agents/inbox`; only on `wake` does Hermes start the model with the prompt "work
your cases", and the agent works through `my_work`. The site wakes an agent only for work it wasn't woken for yet.
A run that never reached the site (live 13/12: an MCP call timed out while the site was slow, and the gateway then
ran the agent without the site's tools: "Tool 'my_work' does not exist") heals itself (#206): 5 minutes after such a
wake the site answers `retry`, `inbox.sh` starts `heal.sh` for its own profile and skips that run, and the next try
5 minutes later has the tools again. By hand: `bash ~/.hermes/profiles/loopcasts-<agent>/scripts/heal.sh
~/.hermes/profiles/loopcasts-<agent>`, never a gateway restart (it serves Koze's other profiles too).

## Stop
- One agent or all: Admin › People (pause). The check still runs, the model doesn't.
- On the VM: `hermes -p loopcasts-support cron pause check-inbox` (`resume` to start again).
- Logs: `hermes -p loopcasts-support cron list` (last run, errors); outputs in the profile's `cron/output/`.
