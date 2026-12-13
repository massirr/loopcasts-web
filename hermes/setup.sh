#!/usr/bin/env bash
# #161: creates or updates the LoopCasts agent profiles on the Hermes VM, one per agents/<name>.md (#199). Safe to run again.
#   bash hermes/setup.sh        (as azureuser on hermes-vm, from a copy of this folder)
# Touches only the loopcasts-* profiles. Keys: ~/.loopcasts/agents.env (chmod 600, one LOOPCASTS_KEY_AGENT_<NAME>=...
# per agent); a key is copied into its own profile's .env (chmod 600) and never printed. An agent whose site key or
# model doesn't work gets its check paused ("OFF"): the site works as before and its cases wait.
set -uo pipefail
cd "$(dirname "$0")"
export PATH="$HOME/.local/bin:$PATH"   # #196: hermes lives here; an ssh command doesn't read .bashrc
SITE=https://loopcasts-koze.azurewebsites.net
KEYS=$HOME/.loopcasts/agents.env
ORCH_MODEL=${ORCH_MODEL:-claude-haiku-5-5}   # the triage test decides (docs/specs/done/161-hermes-profiles.md)
PROMPT="Work your LoopCasts cases now: call my_work and follow your instructions for each case. When nothing is left that you can do, reply with one line: what you did."

tools_for() {   # the tools the site gives this key: Api/McpScopes.cs stays the one place they are listed
  printf 'X-LoopCasts-Mcp-Key: %s\n' "$1" | curl -fsS -m 60 -X POST "$SITE/mcp" -H @- -H 'Content-Type: application/json' \
    -H 'Accept: application/json, text/event-stream' -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' |
  python3 -c 'import json, sys
body = sys.stdin.read(); data = [l[6:] for l in body.splitlines() if l.startswith("data: ")]
print(", ".join(t["name"] for t in json.loads(data[0] if data else body)["result"]["tools"]))'
}

has_job() {
  python3 - "$1/cron/jobs.json" <<'PY'
import json, sys
try: d = json.load(open(sys.argv[1]))
except Exception: sys.exit(1)
jobs = d.get("jobs", []) if isinstance(d, dict) else d
sys.exit(0 if any(j.get("name") == "check-inbox" for j in jobs) else 1)
PY
}

# #164: Hermes keeps an MCP server's tool list from its first connect (cache without expiry) and reconciles servers by
# NAME every 30 s: a changed tool list only arrives when the server leaves the config for a tick and comes back.
readd_mcp() {
  grep -q '^mcp_servers:' "$1/config.yaml" || { echo "$1: no mcp_servers block, nothing to re-add" >&2; return; }
  cp "$1/config.yaml" "$1/config.yaml.full"
  trap "mv -f '$1/config.yaml.full' '$1/config.yaml'" EXIT INT TERM   # interrupted: the full config comes back
  sed '/^mcp_servers:/,$d' "$1/config.yaml.full" > "$1/config.yaml"
  rm -f "$1/cache/mcp_schema_cache.json"
  sleep 75   # two reconcile ticks: the server is dropped
  mv "$1/config.yaml.full" "$1/config.yaml"   # ...and on the next tick added again, with the site's tools of now
  trap - EXIT INT TERM
}

umask 077
for f in agents/*.md; do   # #199: a new department = a new agents/<dept>.md (README "Add a department")
  agent=$(basename "$f" .md)
  p=loopcasts-$agent; home=$HOME/.hermes/profiles/$p; off=""
  key=$(grep "^LOOPCASTS_KEY_AGENT_${agent^^}=" "$KEYS" | cut -d= -f2-)
  [ -d "$home" ] || hermes profile create "$p" --no-skills --no-alias --description "LoopCasts $agent agent (#161)" \
    >/dev/null || { echo "$p: create failed"; continue; }
  model=claude-haiku-5-5; provider=anthropic; base=""
  if [ "$agent" = orchestrator ] && [ "$ORCH_MODEL" != claude-haiku-5-5 ]; then
    model=$ORCH_MODEL; provider=custom; base="  base_url: http://127.0.0.1:11434/v1"   # Ollama, localhost only
  fi
  tools=$(tools_for "$key" 2>/dev/null) && [ -n "$tools" ] || off="the site refused its key"
  before=$(grep -o 'include: \[[^]]*\]' "$home/config.yaml" 2>/dev/null)

  touch "$home/.env"   # only our line changes: another key Koze adds there (ANTHROPIC_API_KEY) stays
  { grep -v '^LOOPCASTS_MCP_KEY=' "$home/.env"; printf 'LOOPCASTS_MCP_KEY=%s\n' "$key"; } > "$home/.env.new" \
    && mv "$home/.env.new" "$home/.env"
  sed -e "s|__MODEL__|$model|" -e "s|__PROVIDER__|$provider|" -e "s|__BASE_URL__|$base|" -e "s|__SITE__|$SITE|" \
    -e "s|__TOOLS__|$tools|" config.yaml > "$home/config.yaml"
  cat rules.md "agents/$agent.md" > "$home/SOUL.md"
  chmod 600 "$home/.env" "$home/config.yaml" "$home/SOUL.md"
  if [ -n "$before" ] && [ "$before" != "$(grep -o 'include: \[[^]]*\]' "$home/config.yaml")" ]; then
    readd_mcp "$home"; echo "$p: its tools changed: MCP server re-added"
  fi
  mkdir -p "$home/scripts" && sed "s|__SITE__|$SITE|" inbox.sh > "$home/scripts/inbox.sh" && chmod 700 "$home/scripts/inbox.sh"

  [ -n "$off" ] || hermes -p "$p" chat -Q --oneshot -t todo -q "Reply with the one word: ready" 2>/dev/null |
    grep -qi ready || off="${off:-the model did not answer}"

  if has_job "$home"; then
    hermes -p "$p" cron edit check-inbox --schedule "every 1m" --prompt "$PROMPT" --script inbox.sh --deliver local >/dev/null
  else
    hermes -p "$p" cron create "every 1m" "$PROMPT" --name check-inbox --script inbox.sh --deliver local >/dev/null
  fi
  if [ -n "$off" ]; then hermes -p "$p" cron pause check-inbox >/dev/null; echo "$p: OFF ($off)"
  else hermes -p "$p" cron resume check-inbox >/dev/null 2>&1; echo "$p: on, $model, tools: $tools"; fi
done
