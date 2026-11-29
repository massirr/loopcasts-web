# MCP server: add courses and lessons by asking an AI assistant (#84)

The site has an MCP server at `/mcp` (code: `Api/McpTools.cs`). An AI client (Claude Code, Claude Desktop, n8n's
*MCP Client Tool*) can then add courses and lessons with the **same rules as Admin → Courses** (`CourseCatalogue`).

| Tool | Does |
|---|---|
| `list_courses` | all courses: id, title, level, status, lessons, next free position |
| `add_course` | new course with a level, **always a draft**: publishing stays a human step in Admin → Course |
| `add_video` | a lesson: duration `05:30`, optional chapters (`00:00 Intro` per line), position (default: at the end), "being generated" |

## Key
Only with header `X-LoopCasts-Mcp-Key` = setting `Mcp:Key`. No key set = every call gets 401.
```bash
dotnet user-secrets set "Mcp:Key" "$(openssl rand -hex 24)"      # local; on Azure: App Service setting Mcp__Key
dotnet user-secrets list | grep -c Mcp:Key                         # 1 = set (don't print the value in class)
```

## Connect Claude Code (local)
```bash
claude mcp add --transport http loopcasts http://localhost:5180/mcp --header "X-LoopCasts-Mcp-Key: <the key>"
```
Then ask: *"Add a beginner course 'Webhooks 101' with a lesson 'Intro', 05:30, chapters 00:00 Hello and 02:10 Setup."*
Check: http://localhost:5180/Admin/Courses shows the draft with 1 lesson.
Live: same command with `https://loopcasts-koze.azurewebsites.net/mcp` and the Azure key.

## Test without a client
```bash
curl -s -X POST http://localhost:5180/mcp -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
  -H "X-LoopCasts-Mcp-Key: <the key>" -d '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}'
```
Without the header: 401.

## Why so
- Same rules in one place: the admin page and the tools both call `CourseCatalogue`, so the AI can't add what the form would refuse.
- A key, not an admin login (OAuth): one staff tool, easy to demo; rotate the key if it leaks. Decision by Koze, 29/11/2026.
- Stateless HTTP: every call stands alone (no sessions), fits the free F1 plan.
