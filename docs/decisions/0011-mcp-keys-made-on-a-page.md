# 0011: MCP keys are made and revoked on Admin › Connections

Date: 13/12/2026 · Status: accepted (Koze approved the design in the brief of 13/12) · Issue: #198
Builds on [ADR 0009](0009-n8n-and-agents-on-the-hermes-vm.md) (the agents' keys) and #93 (a key per client).

## Context
Every MCP client (Marieke's Claude Desktop, the six Hermes agents, n8n) has its own key with a fixed list of tools
(`Api/McpScopes.cs`). Until now a key was an Azure App Service setting: a new client meant an Azure change and a
restart, and revoking a leaked key meant the same, or the revoked-fingerprint list. The demo of 16/12 should show
Marieke connecting Claude Desktop herself.

## Options
| Option | Notes |
|---|---|
| Azure settings only (as now) | needs Azure access and a restart for every client; nothing for Marieke to click |
| **Keys made on an Admin page, stored as a SHA-256** | one minute to connect; revoke works at once; the database never holds a usable key |
| OAuth for MCP clients | the "right" long-term answer for many users; much more code (authorization server, consent, refresh) for one company |

## Decision
- Admin › Connections (Admin only): a name + ONE existing scope makes a key. The key is shown once, with what to paste
  for a Claude Desktop custom connector, Claude Code and n8n Header Auth. The page never shows it again.
- Only the SHA-256 of a key is stored (a random 32-byte key: a hash without salt is enough, nobody can guess it).
- The list: name, scope, made by/at, last used, Revoke (at once). Keys from Azure settings keep working and show
  read-only (the agents on the VM use them).
- The server accepts `Authorization: Bearer <key>` (Claude Desktop's custom connector "Request headers", a beta, and n8n
  Header Auth) as well as `X-LoopCasts-Mcp-Key`. Without Request headers, Claude Desktop uses the `mcp-remote` bridge.
- A page key is checked like a setting key: the scope's tools, its pause and daily limit, the audit log (with the key's
  name), offboarding (a department's keys are revoked) and the Security check's key age.
- A new scope or tool is still a code change (ADR 0010 D): the page only picks one that exists.

## Consequences
- Connecting a client no longer needs Azure or a restart; a leaked key stops on its next call.
- A database leak gives no usable key. A lost key can't be shown again: make a new one, revoke the old.
- One more table (migration) and one more place keys come from; `McpScopes` stays the one place that turns a key into
  a scope.
