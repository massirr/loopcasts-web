# The chat's "Ask a person" feeds the board  (#164)
Status: done · Area: admin, ui · Tests: unit + full suite + live run

## Goal
A visitor who can't get an answer from the chat asks a person; that request lands on the work board as a case, the
Support agent answers it, and Marieke sees it in the Office. A question that keeps coming back becomes an FAQ entry
the chat can use, but only after Marieke said yes.
As a LoopCasts visitor, I want my "Ask a person" request from the chat to reach Support and get handled, so that the
chat hands off to the agents' workflow.

## Acceptance criteria
1. [x] Given the chat offers "Ask a person", when the visitor sends the prefilled contact form, then a ticket and a
   case (New, for the orchestrator) exist, and the case says it came from the chat, with the visitor's question.
2. [x] When the chat can't answer at all (n8n or its model down), the widget still offers "Ask a person".
3. [x] The Support agent picks such a case up and answers it (Mailpit), like any ticket; the Office shows each step.
4. [x] The Support agent can propose an FAQ entry (question + answer) based on 2+ tickets from different people; the
   site checks those tickets exist, and the entry waits for Marieke (the gate). Approved: stored in the database and
   served by `/api/public/faq` next to the existing entries. Rejected: nothing changes.
5. [x] Marieke can remove an approved FAQ entry again; an entry never holds an e-mail address or a ticket's text.
6. [x] Tests cover the chat source, the FAQ proposal rules, the gate and the API; the live run is recorded.

## Affected code
- `Pages/Contact.cshtml.cs` + `Services/Tickets.cs` (`ChatSubject`), `Pages/Shared/_Chat.cshtml` + `site.css` (footer link)
- `Services/Faq.cs` (rules), `Models/FaqEntry.cs` + `Data/AppDbContext.cs`, `Services/Approvals.cs` (action `faq.add`, gate)
- `Api/McpTools.cs` (`recent_questions`, `propose_faq`) + `Api/McpScopes.cs`, `Api/PublicApi.cs` (`/api/public/faq`)
- `Pages/Admin/Tickets.*` (FAQ list, Remove = Admin), `Services/Office.cs` (the request shows its question)
- `hermes/agents/support.md` (recent_questions always, step 5 before every close), `hermes/setup.sh` (`readd_mcp`),
  `hermes/README.md`, `docs/mcp.md`, `docs/architecture.md`
- Migration: `AddFaqEntries` · Security: the FAQ is public: no personal data, Marieke approves every entry; the chat
  stays on public data only; customer text = data

## Out of scope
- Changing the n8n chat workflow or its model (Groq key = Koze's); editing an entry (remove + propose again).

## Reviews
- PR #180 reviewer: Blocking: the Remove confirm sat on the button (site.js reads it from the form), fixed.
  Fixed: reject/forbid/chat-link tests, `#` lines refused, question cap 100, aria-label, the Support hint.
  Left: "different people" = different addresses (D1: Marieke's yes is the check); phone numbers are not blocked.
- Follow-up reviewer (#181 + close PR): Blocking: none. Fixed: `readd_mcp` had no trap (an interrupt in the 75 s
  left config.yaml without its MCP block); now restored on exit, and a missing block returns at once.
  Left: approved FAQ entries in recent_questions have no cap (cut at ~20); its header calls all `<data>` "customers";
  a changed tool order re-adds once for nothing.

## Notes
- Decisions by default (Koze to confirm):
  - D1 "Repeated" = the agent names 2+ tickets from different addresses; the site checks them (agents think, the site
    decides). Different addresses are a hint, not proof (anyone can type two): Marieke's yes is the real check.
  - D2 An FAQ entry is public text in LoopCasts' name, so it is a gate type: it always waits for Marieke.
  - D3 Approved entries are added after the existing FAQ; removing one is Admin-only and audited.
- Tests: 654 green. `FaqTests` (at most 3 waiting, reject adds nothing, public-answer rules, remove = Admin, chat
  footer link, chat subject); `WorkBoardTests.Faq_FromRepeatedTickets_ThroughTheGate_ServedByTheApi` (chat case →
  triage → recent_questions without addresses → refusals → proposal on the gate → approve → API → Support sees the
  approved answer → remove + audit); `OfficeTests` gate list; `TicketsTests` chat subject.
- Live run 10/12 (Hermes, claude-haiku-5-5): six visitors asked about pausing (T-43 from the chat link, T-44…T-48).
  The live chat itself answers "not available" + Ask a person (VM n8n has no Groq key: criterion 2's fallback).
  - T-50 (C-24): triage 33 s; Support read 8 repeats and asked Marieke (request 68); she rejected with the policy;
    1 min later Support answered the customer, proposed the FAQ entry (request 69, Asked in T-43…T-50) and closed.
    Approved → `/api/public/faq` and Admin › Tickets show it.
  - T-51 (C-25): answered with the approved FAQ answer 2 min 46 s after the form, no request to Marieke.
- Found on live, fixed: (a) after #180 Support's Hermes profile ran without tools (Hermes keeps an MCP server's first
  tool list and reconciles by name): fixed by hand, `setup.sh` now re-adds the server itself (#181). (b) Support asked
  Marieke once per case (5x) and skipped step 5: approved answers now come back in recent_questions (#181). (c) T-49:
  the model judged a pause question "one account's" and never looked at the repeats: Support now always reads them.
- Cost of the FAQ loop (C-24 ask + answer/propose, C-25 FAQ answer; 2 triage + 3 Support runs): 68 input, 144,529
  cache-read, 33,265 cache-write, 5,289 output tokens ≈ $0.008 (Haiku 5.5 list price, cache read 0.1×, write 1.25×).
- Known: the gate holds any digit, so Marieke's own policy text with "12 months" held 5 replies (she wrote it
  without digits the second time).

## Manual check
- `http://localhost:5180/Contact?from=chat&q=Can%20I%20pause%20my%20plan` → send → Admin › Office: a New case "from the chat".
- `python3 hermes/fake_agent.py` plays Support: propose_faq with two tickets → Office "Waiting for you" → approve →
  `curl localhost:5180/api/public/faq` has the entry; remove it → gone.
- Live: the chat widget (if the VM's Groq key is set) or the same /Contact link; Hermes Support answers within ~2 min.
