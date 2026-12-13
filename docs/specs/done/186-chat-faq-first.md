# The chat always answers from the approved FAQ  (#186)
Status: done · Area: ui (chat, n8n) · Tests: unit + live eval

## Goal
Finding 15 of the 12/12 test: "Can I pause?" got "contact support" while `/api/public/faq` held Marieke's approved
answer, because the faq tool was optional and the Groq model didn't call it. The chat must always have the FAQ.
As a customer, I want the chat to give the approved answer, so that I don't open a ticket for a known question.

## Acceptance criteria
1. [x] The chat workflow fetches the FAQ (approved entries included) before the agent runs and puts it in the agent's
   context, so the answer never depends on the model choosing a tool.
2. [x] A question that matches an approved FAQ entry gets that entry's answer (in the customer's words, same facts).
3. [x] The FAQ being down or empty doesn't break the chat (the agent answers as before).
4. [x] `n8n/knowledge/system-prompt.md` and the agent's system message stay equal (unit test).
5. [x] The eval questions (`n8n/eval`, docs/ai-evaluation.md) include every approved FAQ question.
6. [x] Applied on the VM's n8n the documented way (docs/n8n.md §6); on live each approved FAQ question gets its approved
   answer 3 times out of 3.

## Affected code
- `n8n/workflows/loopcasts-assistant.json`: node Get the FAQ before the agent, the FAQ at the end of the system message
- `n8n/knowledge/system-prompt.md`, `n8n/eval/questions.json` + `run-eval.mjs` (ONLY/REPEAT), docs/ai-evaluation.md, docs/n8n.md §5
- `Api/PublicApi.cs` (newest 30 approved entries), `Services/Faq.cs` (no < or > in an entry)
- `tests/LoopCastsWeb.Tests/PublicApiTests.cs`, `FaqTests.cs`
- Migration: none · Security: the FAQ is public data; customer text stays data

## Out of scope
- A new model or provider; rate limiting the public chat webhook (ADR 0009).

## Reviews
- Reviewer (Business): criteria 1, 2, 4 met; 3 half-tested → fallback text asserted; spec said "keep the faq tool" →
  Notes updated (removed); 5: live entries can't be checked in CI → the live list was compared by hand (1 entry, 2 questions).
  Left: none.
- Reviewer (Security): FAQ text in the system message with no tag filter → an entry may not contain < or >. Left: the
  public chat webhook has no rate limit (ADR 0009).
- Reviewer (UX): no page changes; a growing FAQ could hit Groq's tokens/minute → the public FAQ carries the newest 30
  approved entries. Left: none.

## Notes
- Decisions by Koze (defaults, prompt 13/12): fetch the FAQ in the workflow (not a tool); the faq tool is removed (the
  FAQ is always there; FAQ down = the agent says so and points to support, as before a tool call failed). The public
  FAQ carries the newest 30 approved entries (tokens per minute); an entry may not contain < or > (the <faq> tags).
- Root cause (bugs): an optional tool + a small model = the tool is skipped (n8n execution 97, 1.8 s).
- Tests: `PublicApiTests.AssistantWorkflow_UsesTheDocumentedPrompt_AndOnlyPublicTools` (order of nodes, fallback, 2 tools),
  `FaqTests.Check_PublicAnswerRules` (+ the `</faq>` case); eval 18/20 then 1-2 again 2/2; live 6/6 (e2e-retest.md).

## Manual check
- Local n8n (docker compose) chat → "Can I pause?" → the approved answer (done 13/12); live 3/3 per language (done, VM).
