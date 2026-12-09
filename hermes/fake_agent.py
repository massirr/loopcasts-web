#!/usr/bin/env python3
"""#159: a fake agent. It calls /mcp exactly like a Hermes profile does, to try the work board without Hermes.

    python3 hermes/fake_agent.py [base-url]          (default http://localhost:5180)

Keys: the environment (LOOPCASTS_KEY_AGENT_ORCHESTRATOR, LOOPCASTS_KEY_AGENT_SUPPORT), or locally the user-secrets
Mcp:Clients:agent_orchestrator:Key and Mcp:Clients:agent_support:Key. A key is never printed.

What it does: asks "anything for me?", the orchestrator triages the oldest New case to Support, Support reads it and
replies. A reply about money is held for Marieke (Admin > Approvals): that is the gate (ADR 0008).
"""
import json
import os
import subprocess
import sys
import urllib.request

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5180").rstrip("/")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
_secrets = None


def key(scope):
    name = "LOOPCASTS_KEY_" + scope.upper().replace("-", "_")
    if os.environ.get(name):
        return os.environ[name]
    global _secrets
    if _secrets is None:   # locally: the same user-secrets the site reads
        out = subprocess.run(["dotnet", "user-secrets", "list", "--json"], cwd=ROOT, capture_output=True, text=True).stdout
        _secrets = json.loads(out[out.index("{"):out.rindex("}") + 1]) if "{" in out else {}
    value = _secrets.get(f"Mcp:Clients:{scope.replace('-', '_')}:Key")
    if not value:
        sys.exit(f"No key for {scope}: set {name} or the user-secret Mcp:Clients:{scope.replace('-', '_')}:Key.")
    return value


def call(scope, tool, **args):
    body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": tool, "arguments": args}}).encode()
    request = urllib.request.Request(BASE + "/mcp", body, {"Content-Type": "application/json",
                                                           "Accept": "application/json, text/event-stream",
                                                           "X-LoopCasts-Mcp-Key": key(scope)})
    text = urllib.request.urlopen(request).read().decode()
    data = next((line[6:] for line in text.splitlines() if line.startswith("data: ")), text)   # SSE or plain JSON
    result = json.loads(data)["result"]
    answer = "".join(c.get("text", "") for c in result["content"])
    print(f"[{scope}] {tool}({', '.join(f'{k}={v!r}' for k, v in args.items())})\n  -> {answer}\n")
    return answer


def inbox(scope):
    request = urllib.request.Request(BASE + "/api/agents/inbox", headers={"X-LoopCasts-Mcp-Key": key(scope)})
    answer = json.loads(urllib.request.urlopen(request).read())
    print(f"[{scope}] anything for me? -> {answer}")
    return answer


if inbox("agent-orchestrator")["count"] == 0:
    sys.exit("No New case: ask a question on /Contact first.")
work = call("agent-orchestrator", "my_work")
case_id = int(work.split("(caseId ")[1].split(")")[0])   # the oldest New case
call("agent-orchestrator", "case_details", caseId=case_id)
call("agent-orchestrator", "hand_off", caseId=case_id, department="Support", note="A customer question: Support answers it.")
inbox("agent-support")
call("agent-support", "case_details", caseId=case_id)
answer = call("agent-support", "reply_to_ticket", caseId=case_id, asksCustomer=False,
              reply="Thanks for your message. About a refund: Finance looks at it and comes back to you.")
if answer.startswith("Held"):
    print("The reply mentions a refund, so it waits for Marieke: Admin > Approvals.")
else:
    call("agent-support", "close", caseId=case_id, note="Answered the customer.")
