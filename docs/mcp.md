# MCP server: outside AI clients work with the business (#84, #93)

The site has an MCP server at `/mcp` (tools: `Api/McpTools.cs`, who may call what: `Api/McpScopes.cs`). An AI client
(Claude Code, Claude Desktop, n8n's *MCP Client Tool*) works with the **same rules as the admin pages and the in-app
agents** (#104): the tools call the same code (`CourseCatalogue`, `CustomerData`, `Dashboard`, `Approvals`).
Reading is direct; a change beyond a draft course is a **proposal** that a person of the right department approves
in Admin › Approvals (ADR 0006).

## Clients and their tools
Each client has its own key and sees only its own tools. Another tool answers "Forbidden" and lands in the audit log
(`mcp.refused`); every call is in the audit log too (`mcp.call`: client, tool, arguments, ok/error). The answer
itself is never logged (`list_members` returns e-mails); the arguments are, so never put a secret in one. Tools whose
arguments may name a customer (`list_members`, `propose_disable_customer`, `propose_ticket_reply`) log only the argument names (#94).

| Client | Tools |
|---|---|
| `customer-service` | `list_courses`, `list_members`, `propose_disable_customer`, `propose_ticket_reply` |
| `finance` | `list_courses`, `income_summary` |
| `content` | `list_courses`, `courses_without_lessons`, `propose_publish_course`, `add_course`, `add_video` |
| `marketing` | `list_courses`, `propose_newsletter`, `newsletter_stats` |
| `security` | `list_courses`, `propose_offboard_staff` |
| `coder` | `list_courses` |

| Tool | Does |
|---|---|
| `list_courses` | all courses: id, title, level, status, lessons, next free position |
| `list_members` | customer accounts (e-mail, start, end, access on/off); filter `active`, `ending` (30 days), `ended`; search; max 50 |
| `income_summary` | income excl. VAT per Brussels month, last 6 months (same numbers as the dashboard) |
| `courses_without_lessons` | live and draft courses with no lesson yet (same list as the dashboard tile) |
| `propose_publish_course` | asks Content to publish a draft; nothing changes until someone of Content approves |
| `propose_disable_customer` | asks Support to disable a customer (by e-mail); nothing changes until someone of Support approves. Erasing is never an MCP action (#94) |
| `propose_ticket_reply` | asks Support to send a reply to ticket T-n (`asksCustomer` = it waits for them); nothing is sent until someone of Support approves or edits it on the ticket (#98) |
| `propose_offboard_staff` | asks an Admin to offboard an employee who left (by work e-mail); nothing changes until an Admin approves (#95) |
| `propose_newsletter` | drafts this month's newsletter like the Marketing agent (new courses, a lesson, real prices); nothing is sent until someone of Marketing approves or edits it (#102). One a month, any day (the agent's draft of that month is then this one) |
| `newsletter_stats` | the last 12 newsletters: date, subject, sent, unsubscribes in the week after; no addresses (#102) |
| `add_course` | new course with a level, **always a draft** |
| `add_video` | a lesson: duration `05:30`, optional chapters (`00:00 Intro` per line), position (default: at the end), "being generated" |

More tools come with the issue that adds their data: tickets (#96/#98), reconciliation (#97/#99), security findings
(#101), lessons for empty courses (#100), newsletter (#87/#102).

## Keys (one per client)
Header `X-LoopCasts-Mcp-Key`. The key decides the client on the server; no key or a wrong key = 401. A client whose
key isn't set is off. The old `Mcp:Key` (#84) still works as the `content` key. Azure allows no `-` in a setting
name, so `customer-service` uses `Mcp:Clients:customer_service:Key` (Azure `Mcp__Clients__customer_service__Key`).
```bash
dotnet user-secrets set "Mcp:Clients:finance:Key" "$(openssl rand -hex 24)"   # local; Azure: Mcp__Clients__finance__Key
dotnet user-secrets list | grep -c "Mcp:Clients"                              # how many are set (never print the values)
```
Rotate = set a new value (user-secrets or App Service setting) and give it to the client. No code change.

**Someone leaves (#95):** Offboard in Admin › People refuses the keys their departments' clients use (`McpScopes.Department`:
customer-service = Support, finance = Finance, content = Content, marketing = Marketing, security + coder = IT; an
Admin knew all). The site can't change settings, so it stores the key's SHA-256 fingerprint (never the key) in
`RevokedMcpKeys` and answers 401 to it. Rotate the key (new value) to switch the client on again.

## Connect Claude Code (local)
```bash
claude mcp add --transport http loopcasts-content http://localhost:5180/mcp --header "X-LoopCasts-Mcp-Key: <content key>"
```
Then ask: *"Which courses have no lessons yet? Propose publishing course 12, it has 3 lessons now."*
Check: http://localhost:5180/Admin/Approvals shows the proposal, proposed by `mcp: content`.
Live: same command with `https://loopcasts-koze.azurewebsites.net/mcp` and the Azure key.

## Connect Claude Desktop
Claude Desktop only starts local programs, so `mcp-remote` is the bridge: it forwards to `/mcp` and adds the header.
In `~/Library/Application Support/Claude/claude_desktop_config.json` (on the laptop, never in the repo; `chmod 600`):
```json
"mcpServers": {
  "loopcasts-local": {
    "command": "/usr/local/bin/npx",
    "args": ["-y", "mcp-remote", "http://localhost:5180/mcp", "--header", "X-LoopCasts-Mcp-Key:${LOOPCASTS_MCP_KEY}"],
    "env": { "LOOPCASTS_MCP_KEY": "<local content key>", "PATH": "/usr/local/bin:/usr/bin:/bin" }
  }
}
```
`loopcasts-live` is the same with `https://loopcasts-koze.azurewebsites.net/mcp` and the Azure key (a different key per
side). `PATH`: an app started from the Dock has no `/usr/local/bin`, and `npx` needs `node`. Start `dotnet watch`
before Claude Desktop; after a config change quit it with ⌘Q. Ask: *"Using loopcasts-local, add a draft course
'n8n for beginners', level Beginner."* → Admin › Office, Content row. A new App Service setting restarts the site:
expect 401 for about a minute.

## Connect n8n (MCP Client Tool)
In an AI Agent node: add the tool **MCP Client Tool** → Endpoint `https://loopcasts-koze.azurewebsites.net/mcp`
(or the local URL through Tailscale, docs/n8n.md), Server Transport **HTTP Streamable**, Authentication **Header
Auth** with name `X-LoopCasts-Mcp-Key` and the client's key as value (an n8n credential, never in the workflow).
Tools to include: **All** (the server only offers this client's tools anyway).

## Test without a client
```bash
curl -s -X POST http://localhost:5180/mcp -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -H "X-LoopCasts-Mcp-Key: <a key>" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}'
```
Without the header: 401.

## Why so
- Same rules in one place: pages, agents and tools call the same code, so the AI can't do what the site would refuse.
- A key per client, not an admin login (OAuth): simple to demo, each client only its own tools, rotate one key
  without touching the others. Decision by Koze, 29/11/2026 (#84); scopes per client: #93.
- Stateless HTTP: every call stands alone (no sessions), fits the free F1 plan.
