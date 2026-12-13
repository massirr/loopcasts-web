#!/usr/bin/env bash
# #164/#206: give one profile a fresh connection to the site. Hermes keeps an MCP server's tool list from its first
# connect, and an MCP call that timed out (a slow site) can leave the server without tools in the runs (live 13/12:
# "Tool 'my_work' does not exist") until it reconnects. Hermes reconciles servers by NAME every 30 s, so: take the
# server out of this profile's config for two ticks, then put it back (= a new connect, with the site's tools of now).
#   bash heal.sh ~/.hermes/profiles/loopcasts-<agent>     (setup.sh when tools change; inbox.sh on the site's "retry")
set -u
h=${1:?profile home}; c=$h/config.yaml
grep -q '^mcp_servers:' "$c" || { echo "$h: no mcp_servers block, nothing to re-add" >&2; exit 0; }
[ -e "$c.full" ] && exit 0   # a heal runs already
umask 077
cp "$c" "$c.full" || { rm -f "$c.full"; exit 1; }   # a failed copy (disk full) changes nothing
trap 'mv -f "$c.full" "$c"' EXIT INT TERM   # at the end, or interrupted: the full config comes back
sed '/^mcp_servers:/,$d' "$c.full" > "$c"
rm -f "$h/cache/mcp_schema_cache.json"
sleep 75   # two reconcile ticks: the server is dropped; the next tick adds it again
