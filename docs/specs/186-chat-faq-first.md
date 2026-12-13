# The chat always answers from the approved FAQ  (#186)
Status: in progress · Area: ui (chat, n8n) · Tests: unit + live eval

## Goal
Finding 15 of the 12/12 test: "Can I pause?" got "contact support" while `/api/public/faq` held Marieke's approved
answer, because the faq tool was optional and the Groq model didn't call it. The chat must always have the FAQ.
As a customer, I want the chat to give the approved answer, so that I don't open a ticket for a known question.

## Acceptance criteria
1. [ ] The chat workflow fetches the FAQ (approved entries included) before the agent runs and puts it in the agent's
   context, so the answer never depends on the model choosing a tool.
2. [ ] A question that matches an approved FAQ entry gets that entry's answer (in the customer's words, same facts).
3. [ ] The FAQ being down or empty doesn't break the chat (the agent answers as before).
4. [ ] `n8n/knowledge/system-prompt.md` and the agent's system message stay equal (unit test).
5. [ ] The eval questions (`n8n/eval`, docs/ai-evaluation.md) include every approved FAQ question.
6. [ ] Applied on the VM's n8n the documented way (docs/n8n.md §6); on live each approved FAQ question gets its approved
   answer 3 times out of 3.

## Affected code
- `n8n/workflows/*assistant*.json` (to confirm): an HTTP node before the agent, the FAQ in the system message
- `n8n/knowledge/system-prompt.md`, `n8n/eval/` (to confirm), docs/ai-evaluation.md, docs/n8n.md §5
- `tests/LoopCastsWeb.Tests` (to confirm: the test that compares prompt and workflow)
- Migration: none · Security: the FAQ is public data; customer text stays data

## Out of scope
- A new model or provider; rate limiting the public chat webhook (ADR 0009).

## Reviews

## Notes
- Decisions by Koze (defaults, prompt 13/12): fetch the FAQ in the workflow (not a tool); keep the faq tool as a backup.
- Root cause (bugs): an optional tool + a small model = the tool is skipped (n8n execution 97, 1.8 s).
- Tests:

## Manual check
- Local n8n (docker compose) chat → "Can I pause?" → the approved answer; then live 3/3 per approved entry.
