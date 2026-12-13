# MCP server: the AI agents and Marieke's assistant work with the business (#84, #93, #159)

The site has an MCP server at `/mcp` (tools: `Api/McpTools.cs`, who may call what: `Api/McpScopes.cs`). Since #159
(ADR 0008) it is the **work board** of the AI agents (Hermes profiles on the VM, `hermes/`): each agent has its own key,
sees only its own tools, works only on its department's cases (`Services/Cases.cs`), and every action runs through the
same C# checks as the admin pages (`Approvals.RunNowAsync`). Only **the gate** waits for Marieke: a refund, a discount
or credit, a promise to a customer, and a customer message that mentions money or a deadline (held). `content` is
Marieke's own assistant (Claude Desktop): she is the human, so she publishes herself.

## Clients and their tools
Each client has its own key and sees only its own tools. Another tool answers "Forbidden" and lands in the audit log
(`mcp.refused`); every call is in the audit log too (`mcp.call`: client, tool, arguments, ok/error). The answer
itself is never logged; the arguments are, so never put a secret in one. Tools whose arguments may quote a customer
(`reply_to_ticket`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `propose_faq`) log only the argument names (#94). An agent key is refused
while Marieke paused it (or all agents) and after its daily limit (`Agents:DailyActions`, default 300 calls).

| Client | Tools |
|---|---|
| `content` | `list_courses`, `courses_without_lessons`, `add_course`, `add_video`, `publish_course` |
| `agent-orchestrator` | `my_work`, `case_details`, `hand_off` |
| `agent-support` | `my_work`, `case_details`, `take`, `accept_suggestion`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `customer_account`, `reply_to_ticket`, `recent_questions`, `propose_faq`, `resend_invoice` |
| `agent-finance` | `my_work`, `case_details`, `take`, `accept_suggestion`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `customer_account`, `mark_order_paid`, `income_summary` |
| `agent-content` | `my_work`, `case_details`, `take`, `accept_suggestion`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `list_courses`, `courses_without_lessons`, `add_video`, `publish_course` |
| `agent-marketing` | `my_work`, `case_details`, `take`, `accept_suggestion`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `list_courses`, `newsletter_stats`, `send_newsletter` |
| `agent-it` | `my_work`, `case_details`, `take`, `accept_suggestion`, `hand_off`, `ask_marieke`, `ask_question`, `close`, `security_signals` |

| Tool | Does |
|---|---|
| `my_work` | the agent's cases: New ones for the orchestrator; its department's and its own Working ones for the others |
| `case_details` | one case: its subject (a ticket's messages, marked as data), the site's suggestion, the timeline, Marieke's decisions |
| `take` | the case becomes the agent's Working case (every action on a case takes it too) |
| `accept_suggestion` | does what the site suggested on the case (an outline for an empty course, publish, mark paid, the newsletter draft, a GitHub change), with the site's checks |
| `hand_off` | to Support, Finance, Content, Marketing or IT with a note (the orchestrator triages New cases this way) |
| `ask_marieke` | the gate: a refund (with the order id) or a promise; the case waits for her and comes back when she decides |
| `ask_question` | #197: a question for Marieke or a person of the case's department (which customer, what they mean); the case waits, the first answer (case page, linked from the Office) comes back as a step and wakes the agent. Not for the gate |
| `close` | done, with a note of what happened |
| `customer_account` | orders, invoices and plans of the case's customer (no names, no e-mail addresses) |
| `reply_to_ticket` | the reply on the case's ticket, signed "Support agent (AI)" (on /My and in the mail, #190); a discount without an approved request, money going back without a refund that ran on the case, an amount, a deadline or an outside link = held for Marieke |
| `resend_invoice` | #190: the existing invoice mail again (same number and link, no password link) for an order of the case's customer; audit `invoice.resent` + a step on the case |
| `recent_questions` | #164: the last 30 tickets' subject and first lines (as data, without who asked) + what the chat's FAQ covers |
| `propose_faq` | #164: an FAQ entry for the chat from tickets of 2+ different people; always waits for Marieke (`faq.add`), the case goes on |
| `mark_order_paid` | the case's order, when Stripe has the payment (the site checks Stripe); never a refund |
| `publish_course` | a draft goes live when the go-live check passes (#148) |
| `send_newsletter` | this month's newsletter: the agent writes the opening, the site the rest; an offer in the opening is held |
| `security_signals` | what the daily security check finds now (#101) |
| `list_courses`, `courses_without_lessons`, `add_course`, `add_video` | the catalogue, as before (#84): a new course is always a draft |
| `income_summary`, `newsletter_stats` | the dashboard's income per month; the last 12 newsletters, no addresses |

`GET /api/agents/inbox` with the same key header answers `{"count": n, "paused": false, "wake": true}`: "anything for
me?", for the agents' check every minute (`hermes/inbox.sh`, #161). It notes the check-in (#160 shows it). `wake` =
start the model now (`AgentWakes`): only for work the agent wasn't woken for yet (a new case, or a step on one by
someone else; its own steps don't count), once more after an hour, never when paused or over the daily limit. So an
agent that was refused or left a case as it was isn't woken every minute.

## Keys (one per client)
Header `X-LoopCasts-Mcp-Key`. The key decides the client on the server; no key or a wrong key = 401. A client whose
key isn't set is off. The old `Mcp:Key` (#84) still works as the `content` key. Azure allows no `-` in a setting
name, so `agent-support` uses `Mcp:Clients:agent_support:Key` (Azure `Mcp__Clients__agent_support__Key`).
```bash
dotnet user-secrets set "Mcp:Clients:agent_finance:Key" "$(openssl rand -hex 24)"   # local; Azure: Mcp__Clients__agent_finance__Key
dotnet user-secrets list | grep -c "Mcp:Clients"                              # how many are set (never print the values)
```
Rotate = set a new value (user-secrets or App Service setting) and give it to the client. No code change.

**Someone leaves (#95):** Offboard in Admin › People refuses the keys their departments' clients use (`McpScopes.Department`:
each agent key = its agent's department, the orchestrator's = Admin, content = Content; an Admin knew all). The site can't change settings, so it stores the key's SHA-256 fingerprint (never the key) in
`RevokedMcpKeys` and answers 401 to it. Rotate the key (new value) to switch the client on again.

## Connect Claude Code (local)
```bash
claude mcp add --transport http loopcasts-content http://localhost:5180/mcp --header "X-LoopCasts-Mcp-Key: <content key>"
```
Then ask: *"Which courses have no lessons yet? Publish course 12, it has 3 lessons now."*
Check: the course is live (or the answer says why not); Admin › Audit shows `mcp.call` by `mcp: content`.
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
(or a local URL through a tunnel), Server Transport **HTTP Streamable**, Authentication **Header
Auth** with name `X-LoopCasts-Mcp-Key` and the client's key as value (an n8n credential, never in the workflow).
Tools to include: **All** (the server only offers this client's tools anyway).

## Test without a client
```bash
curl -s -X POST http://localhost:5180/mcp -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -H "X-LoopCasts-Mcp-Key: <a key>" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}'
```
Without the header: 401. A fake agent that walks a case through the board: `python3 hermes/fake_agent.py` (#159).

## Why so
- Same rules in one place: pages, agents and tools call the same code, so the AI can't do what the site would refuse.
- A key per client, not an admin login (OAuth): simple to demo, each client only its own tools, rotate one key
  without touching the others. Decision by Koze, 29/11/2026 (#84); scopes per client: #93.
- Stateless HTTP: every call stands alone (no sessions), fits the free F1 plan.
