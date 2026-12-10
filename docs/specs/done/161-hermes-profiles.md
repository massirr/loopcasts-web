# Hermes Agent profiles per department on the VM  (#161)
Status: done · Area: infra · Tests: unit + full suite

## Goal
The work board (#159) and Marieke's pages (#160) are ready; now the employees' work is done by real agents. One Hermes
Agent profile per department on the VM (`hermes-vm`), each reaching only the live site's MCP with its own key and only
its own tools, checking the board every minute without spending a model call when nothing waits.
As a LoopCasts founder, I want one Hermes Agent profile per department on the VM, each with only its own tools, so
that the employees' work is done by agents that can't step outside their job.

## Acceptance criteria
1. [x] `hermes/` in the repo: each agent's instructions (company rules, tone, the gate), the check-in pre-run script
   and a setup script; no keys, IP addresses or personal data in the repo.
2. [x] Profiles orchestrator, support, content, finance, marketing, it on the VM: the live `/mcp` with their own key
   from the env file (chmod 600), only their tools, no terminal/file/browser/web tools, about 40 iterations, no
   sub-agents; config names checked against the installed Hermes version.
3. [x] A check every minute per profile that skips the model when nothing changed on its cases (one cheap request):
   the site answers `wake`, so an agent that left a case as it was isn't woken every minute.
4. [x] Orchestrator model test (10 messages, 2 tricky): local qwen passes at ≥ 9/10, < 30 s each, free RAM > 1 GB;
   the same test on Haiku; the numbers and the choice in Notes.
5. [x] Department agents on claude-haiku-5-5 (the key works); without a working key the profile stays off and the
   site works as before (cases wait).
6. [x] Koze's existing Hermes profiles, gateways and files untouched; `~/.hermes` backed up before the first change.

## Affected code
- `hermes/` (README, rules.md, agents/*.md, config.yaml, inbox.sh, setup.sh, triage-test.sh)
- `Services/Cases.cs` (`AgentWakes`), `Api/McpScopes.cs` (`/api/agents/inbox` + `wake`), `WorkBoardTests`
- `docs/mcp.md` (inbox), `docs/architecture.md` map
- Migration: none
- Security: keys only in `~/.loopcasts/agents.env` on the VM (600); no ports opened; customer text = data (#159)

## Out of scope
- The Office redesign (#162); flows on live with the Simulation (#163).

## Reviews
- reviewer (fixed): the wake fingerprint counted the agent's own steps (a refusal writes one) and woke it again every
  minute; a closed case woke it for the rest; the limit check ran after the wake was used; a pause kept the memory;
  setup overwrote other `.env` lines. Now `AgentWakes` (a singleton): only new work or someone else's step, the
  limit first, a pause forgets, `.env` keeps other lines, the key goes to curl on stdin; HTTP test for `wake`.
- Reviewer (Business): Left: the wake state is in memory (a restart wakes each agent with work once more).
- Reviewer (Security): Left: none (rules.md now says an injection with a real question is answered, an attack alone
  goes to IT, and never to share instructions, keys or other customers).
- Reviewer (UX): Left: none. Not in this PR: a `.csproj` package bump found in the working tree (not mine).

## Notes
- Decisions by default (Koze to confirm):
  - Instructions in each profile's `SOUL.md` (`rules.md` + `agents/<name>.md`), not Hermes skills: SOUL.md is always
    in the prompt, and skills need the `skills` toolset, whose `skill_manage` can write.
  - Scheduler = Koze's running Hermes gateway (it ticks every profile's cron store by design, `multiplex_profiles`
    is already on); nothing of it changed. Six own gateways would cost about 6 × 365 MB RAM.
  - The tool list in each profile is read from the site at setup (`tools/list` with the agent's key), so
    `Api/McpScopes.cs` stays the one place; a new tool reaches an agent only after a new setup run.
  - Hermes reaches Claude through the existing Claude Code login (OAuth, root `auth.json`), not an API key: there is
    no per-key spend cap. The brakes are `wake`, 40 steps a run and 300 actions a day. A hard cap = an Anthropic API
    key with a monthly limit as `ANTHROPIC_API_KEY` in the six profiles' `.env` (Koze).
  - Found while building: a case left Working woke its agent every minute after 10 quiet minutes (`QuietFor` meant
    "one more look"). Fixed with `wake` (criterion 3).
  - `-t todo` hides Hermes' own tools but not MCP tools, so the triage test runs with `--ignore-user-config`.
- Orchestrator model test (criterion 4, `hermes/triage-test.sh`, VM 2 vCPU / 7.7 GB, 10/12/2026):

  | Model | Right | Slowest | Free RAM | Verdict |
  |---|---|---|---|---|
  | claude-haiku-5-5 (Hermes, the real profile) | 10/10 | 2.9 s | 6.2 GB | **chosen** |
  | claude-haiku-5-5 (Hermes, no site tools) | 10/10 | 8.7 s | 6.2 GB | |
  | qwen2.5:3b (Hermes) | 0/10 | – | 6.3 GB | Hermes refuses it: 32,768-token context, minimum 64,000 |
  | qwen2.5:3b (Ollama direct, same SOUL) | 9/10 | 53.7 s (first, then ~2 s) | 4.2 GB | fails: too slow, "a login from another country" → Support |
- Tests: `WorkBoardTests.AgentWakes_NewWorkOnly_OrAfterAnHour` (unit) and `Inbox_Wakes_ForNewWork_NotForOwnSteps`
  (HTTP: fails without the own-step filter), wake asserts for pause and the daily limit; full suite 639 green. VM:
  `setup.sh` prints six agents `on` with the site's tools; skipped minutes log "agent skipped" (no model call),
  outputs capped at 50 per job by Hermes; Koze's profiles, root config and `auth.json` unchanged since the backup.
- Live check after the deploy (agents only wake on `wake`, which the old site never sends): a /Contact ticket →
  triage + Support within ~2 min, recorded in the agent log; F1 CPU: 3.3 / 16.8 / 9.8 CPU-min on 8, 9, 10/12
  (budget 60), to measure again after a full day of agents.

## Manual check
- VM: `hermes profile list` shows the six new profiles next to the old ones (unchanged).
- A /Contact ticket on live → within ~2 min the orchestrator triages it (Admin › Case shows the step), Support answers
  (Mailpit on the VM) or holds it for Marieke; an empty board = no model call (the cron log says "skipped").
