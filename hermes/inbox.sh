#!/usr/bin/env bash
# #161: runs every minute before the agent (Hermes cron pre-run script). One cheap request: "anything for me?"
# The site answers wake=true only for work the agent wasn't woken for yet (AgentWakes); otherwise the last line
# tells Hermes to skip the model, so a quiet board costs no tokens. A failed check exits 1: `hermes cron list` shows it.
# The key goes in on stdin (-H @-), so it never shows in the process list.
r=$(printf 'X-LoopCasts-Mcp-Key: %s\n' "${LOOPCASTS_MCP_KEY:?not set}" | curl -fsS -m 30 -H @- "__SITE__/api/agents/inbox") \
  || { echo "inbox check failed"; exit 1; }
case "$r" in
  *'"wake":true'*) echo "Cases wait for you ($(printf '%s' "$r" | grep -o '"count":[0-9]*' | cut -d: -f2))."
                   echo '{"wakeAgent": true}' ;;
  *) echo '{"wakeAgent": false}' ;;
esac
