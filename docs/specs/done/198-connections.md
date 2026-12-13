# Admin › Connections: MCP keys made and revoked on a page  (#198)
Status: done · Area: MCP, security · Tests: unit + full suite

## Goal
Today an MCP key is an Azure App Service setting: connecting Claude Desktop, Claude Code or n8n means an Azure change
and a restart. As Marieke (Admin), I want to make and revoke keys on an Admin › Connections page, so that connecting a
client takes one minute, a leaked key stops at once, and the site still checks every call the same way (ADR 0011).

## Acceptance criteria
1. [x] Admin › Connections is Admin only (403 for anyone else). Make a key: a name + ONE existing scope, with that
   scope's tools shown. The key is shown ONCE, with what to paste for: a Claude Desktop custom connector (URL
   `https://loopcasts-koze.azurewebsites.net/mcp`, Request headers `authorization: Bearer <key>`), Claude Code
   (`claude mcp add --transport http …`) and n8n Header Auth.
2. [x] Only the SHA-256 of a key is stored. The list shows name, scope, made by/at, last used and Revoke; a revoked key
   gets 401 on its next call (no restart). Keys from Azure settings keep working and show read-only.
3. [x] The server accepts `Authorization: Bearer <key>` as well as `X-LoopCasts-Mcp-Key` (MCP and the agents' inbox).
4. [x] The audit log names the key (not its value); a scope's pause and daily limit count for page keys too;
   offboarding a department revokes its page keys; the key-age check (Security check) includes page keys.
5. [x] Tests: both headers; revoked → 401 at once; the database holds no key value; a non-Admin gets 403.
6. [x] `docs/mcp.md` "Connect Claude Desktop" rewritten for the page; ADR 0011. The live key check: see Manual check
   (it needs the deploy).

## Affected code
- `Api/McpScopes.cs` (`SentKey`, `CallerAsync`, `MakeKeyAsync`, `RevokeKeyAsync`, key name in the audit result)
- `Models/StaffChange.cs` (`McpKey`, next to `RevokedMcpKey`), `Data/AppDbContext.cs`, migration `McpKeys`
- `Pages/Admin/Connections.cshtml(.cs)` (new), `Services/StaffService.cs` (navigation; Admin only = not in `PageDepartments`)
- `Services/Agents/SecurityAgent.cs` (key age), offboarding in `Services/StaffChanges.cs`, `wwwroot/js/site.js`
  (`data-copy-show`), `wwwroot/css/site.css` (`.check-list`)
- `docs/mcp.md`, `docs/decisions/0011-mcp-keys-made-on-a-page.md`, `docs/architecture.md`
- Security: Admin only, SHA-256 only, the key never in TempData, the database, the audit log or a cache

## Out of scope
- New scopes or tools from the page (a new department is a PR, ADR 0010 D); department logins (#199).

## Reviews
- Reviewer (Business): all six criteria met by the diff or tests, except the live check (after the deploy) and the real
  Claude Desktop behaviour. Fixed: the Claude Desktop text now follows Anthropic's docs (Add custom connector, Request
  headers `authorization`, a beta) with `mcp-remote` as the fallback. Left: offboarding revokes every page key of the
  leaver's scopes (the chosen default; an Admin leaving revokes all).
- Reviewer (Security): Admin only, SHA-256 only, no key in TempData, the database, the audit log or logs; revoke works at
  once, both headers, pause and daily limit still count under `mcp: <scope>`, offboarding and key age include page keys.
  Fixed: last used written at most once a minute; control characters stripped from key names. Left: one DB query per
  wrong key (fine on F1; making keys needs an Admin login, and a hash lookup leaks no timing).
- Reviewer (UX): labels, fieldset + legend, alert/status flashes, Copy buttons with a no-JS fallback, a confirm on
  Revoke, errors keep the typed values. Fixed: focus moves to the new key. Left: a refresh after Make resends the form
  (a second key, listed and revocable).

## Notes
- Decisions by Koze (prompt 13/12): Admin only; one existing scope per key; show once; store the SHA-256 only;
  Azure-setting keys stay and show read-only; Bearer accepted. Minimum: make, show once, revoke, Bearer.
- Decisions made by default (Koze to confirm):
  - Show once = the Make POST returns the page itself (no redirect) with `Cache-Control: no-store`: the key never sits in
    a TempData cookie. A browser refresh asks to resend the form and would make a second key (listed, revocable).
  - The key: `lcmcp_` + 32 random bytes in hex. A page key is found by its SHA-256 (no salt needed: nobody can guess
    32 random bytes, so the lookup leaks nothing); a settings key keeps its constant-time compare.
  - The audit actor stays `mcp: <scope>` (the daily limit counts by actor, so page keys share their scope's limit and
    pause); the key's name is added to the result: `… → ok (key "Marieke's Claude Desktop")`.
  - Last used is written at most once a minute per key (one small UPDATE; review #198).
  - Offboarding revokes the page keys of every scope the leaver's departments use, as for settings keys, although only
    the Admin who made a page key saw it.
  - The brief said "API key" for Claude Desktop; Anthropic's docs call it **Request headers** in Add custom connector
    (a beta, not on every account; the call then comes from Anthropic's servers, so live only). The page and
    `docs/mcp.md` say so; without it, the `mcp-remote` config (now with Bearer). Koze to check his Claude Desktop.
- Tests: `ConnectionsTests` (3: the page makes a key, shows it once with no-store, only the SHA-256 in the database
  and none in the audit log, both headers, a settings key with Bearer, wrong/no-"Bearer " = 401, a tool call audited
  with the key's name, last used, Revoke = 401 at once; only an Admin opens the page or makes a key, bad name/scope
  makes nothing, control characters stripped; a paused agent's page key is refused on /mcp and the inbox takes Bearer);
  `StaffChangesTests.Offboard_RevokesTheDepartmentsPageKeys`; `SecurityAgentTests` key age of page keys;
  `DashboardTests` nav count. Full suite 753 green.

## Manual check
- Local (done 13/12): http://localhost:5180/Admin/Connections as Marieke → "Marieke's Claude Desktop", scope `content` →
  the key shows once with the paste blocks (screenshots, keys masked); curl tools/list with `Authorization: Bearer`
  and with `X-LoopCasts-Mcp-Key` (key from a 600 file, never echoed) → HTTP 200, the five content tools; Revoke → 401.
  360px: no sideways scroll. Lotte → 403 (test).
- Live (right after the deploy): the same with a script on https://loopcasts-koze.azurewebsites.net, then Revoke;
  the result goes in `docs/analysis/e2e-retest.md` Live checks.
