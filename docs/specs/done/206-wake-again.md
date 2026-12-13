# Wake an agent again when its run failed to start  (#206)
Status: done · Area: work board, agents, Hermes VM · Tests: unit + HTTP + a script check on the VM

## Goal
Found in the live retest of 13/12: an MCP call of the orchestrator timed out at 06:52 UTC (the site was slow during
a deploy). From then on Hermes ran it without the site's tools ("Tool 'my_work' does not exist"), and the site had
counted each run as woken, so a refund case waited (5 hours unnoticed, then until a note and a manual re-add on the
VM). As Marieke, I want an agent whose run never reached the site to be tried again within minutes, with its
connection repaired, so that a slow moment of the site doesn't leave cases untouched.

## Acceptance criteria
1. [x] Woken, and no MCP call by that agent since the wake → woken again 5 minutes later (not after an hour).
2. [x] Woken, and it called the site since (it worked) → woken again for the same cases only after an hour (as now).
3. [x] Paused or over its daily limit → never woken (as now).
4. [x] Such a second try carries `retry`; the VM then re-adds that profile's MCP server (`hermes/heal.sh`) and skips
   the run, and the try after it runs with the tools. A heal cut off by the nightly power-off is undone.
5. [x] Tests cover 1-4 (the scripts on the VM in a throwaway folder); `docs/analysis/e2e-retest.md` notes the finding.

## Affected code
- `Services/Cases.cs` (`AgentWakes.ShouldWake` with the last call, `AgentWakes.Unanswered`, `Cases.LastCallAsync`),
  `Api/McpScopes.cs` (inbox answer `retry`), `hermes/heal.sh` (new: setup.sh's re-add, moved), `hermes/inbox.sh`,
  `hermes/setup.sh`, `hermes/README.md`, tests in `WorkBoardTests`, `TalkToAgentsTests`.

## Out of scope
- Restarting the Hermes gateway (it serves Koze's other profiles) or changing the VM's crontab.
- Showing "woken but no call" on Admin › People (the heal fixes it within ~10 minutes; add when it recurs).

## Reviews
- Reviewer (business): the 5-minute retry and the 1-hour rule match criteria 1-3; fixed: setup.sh removes an old
  heal's `config.yaml.full` before it writes the config (a running or cut-off heal could put the old one back),
  `heal.sh` stops if its copy fails, the architecture row. Left: a run silent for 5+ minutes after a new wake could
  be healed mid-run (a run calls `my_work` within seconds).
- Reviewer (security): no secret printed or stored, the key stays on stdin and in `.env`, modes stay 600, no gateway
  restart, no crontab change. Left: none.
- Reviewer (UX): no pages changed; "woken but no call" on People stays out of scope. Left: none.
- Reviewer (tests): added the over-limit `retry` and `LastCallAsync` tests; also no audit query when nothing waits.
  Left: the shell logic is tested on the VM only (manual check).

## Notes
- Decisions made by default: 5 minutes (a run calls `my_work` within seconds); `retry` only for a wake 5+ minutes
  after an unanswered one (a run calls `my_work` within seconds, so a working run is not cut off; a run silent for
  5 minutes after a new wake could be: accepted, review Left); at most one heal per 9
  minutes (else every try would heal and none would run); heal in the background (the pre-run script returns at once).
- Tests: `WorkBoardTests.AgentWakes_NoCallSinceTheWake_TriedAgainAfter5Minutes`, `Inbox_Retry_WhenTheLastWakeGotNoCall`
  (also: `inbox.sh` looks for the exact text the site sends), `LastCall_OwnCallsAndRefusals_Only`, the inbox answer
  shape + over-limit in `Scope_And_Inbox`; the old wake tests pass the last call. 759 green.

## Manual check
- On the VM: `inbox.sh` + `heal.sh` in a throwaway folder: quiet, wake, retry (heals, skips, 0 s), retry again
  within 9 min (runs), a cut-off heal undone, a heal again after 9 min. Live after the deploy + `setup.sh`: the
  agents keep working (a task to one agent is taken within ~2 minutes).
