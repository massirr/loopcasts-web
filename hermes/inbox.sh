#!/usr/bin/env bash
# #161: runs every minute before the agent (Hermes cron pre-run script). One cheap request: "anything for me?"
# The site answers wake=true only for work the agent wasn't woken for yet (AgentWakes); otherwise the last line
# tells Hermes to skip the model, so a quiet board costs no tokens. A failed check exits 1: `hermes cron list` shows it.
# The key goes in on stdin (-H @-), so it never shows in the process list.
H=__HOME__   # this agent's Hermes profile (setup.sh fills it in)
# #206: a heal cut off by a hard stop (the VM powers off at night) left the full config aside: put it back
[ -n "$(find "$H/config.yaml.full" -mmin +3 2>/dev/null)" ] && mv -f "$H/config.yaml.full" "$H/config.yaml"
r=$(printf 'X-LoopCasts-Mcp-Key: %s\n' "${LOOPCASTS_MCP_KEY:?not set}" | curl -fsS -m 30 -H @- "__SITE__/api/agents/inbox") \
  || { echo "inbox check failed"; exit 1; }
case "$r" in
  *'"wake":true'*) ;;
  *) echo '{"wakeAgent": false}'; exit 0 ;;
esac
# #206: "retry" = woken 5 min ago and the run never called the site (no tools): re-add them first, in the background
# (heal.sh, ~2 min); the site tries again in 5 min. At most once per 9 min, so the try after a heal runs.
if [[ "$r" == *'"retry":true'* ]] && [ -z "$(find "$H/cache/healed" -mmin -9 2>/dev/null)" ]; then
  mkdir -p "$H/cache" && touch "$H/cache/healed"
  setsid nohup bash "$H/scripts/heal.sh" "$H" >/dev/null 2>&1 </dev/null &
  echo "The last run never reached the site: its tools are re-added now; the site tries again in 5 minutes."
  echo '{"wakeAgent": false}'; exit 0
fi
echo "Cases wait for you ($(printf '%s' "$r" | grep -o '"count":[0-9]*' | cut -d: -f2))."
echo '{"wakeAgent": true}'
