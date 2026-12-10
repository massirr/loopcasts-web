# The chat's "Ask a person" feeds the board  (#164)
Status: in progress · Area: admin, ui · Tests: unit + full suite + live run

## Goal
A visitor who can't get an answer from the chat asks a person; that request lands on the work board as a case, the
Support agent answers it, and Marieke sees it in the Office. A question that keeps coming back becomes an FAQ entry
the chat can use, but only after Marieke said yes.
As a LoopCasts visitor, I want my "Ask a person" request from the chat to reach Support and get handled, so that the
chat hands off to the agents' workflow.

## Acceptance criteria
1. [ ] Given the chat offers "Ask a person", when the visitor sends the prefilled contact form, then a ticket and a
   case (New, for the orchestrator) exist, and the case says it came from the chat, with the visitor's question.
2. [ ] When the chat can't answer at all (n8n or its model down), the widget still offers "Ask a person".
3. [ ] The Support agent picks such a case up and answers it (Mailpit), like any ticket; the Office shows each step.
4. [ ] The Support agent can propose an FAQ entry (question + answer) based on 2+ tickets from different people; the
   site checks those tickets exist, and the entry waits for Marieke (the gate). Approved: stored in the database and
   served by `/api/public/faq` next to the existing entries. Rejected: nothing changes.
5. [ ] Marieke can remove an approved FAQ entry again; an entry never holds an e-mail address or a ticket's text.
6. [ ] Tests cover the chat source, the FAQ proposal rules, the gate and the API; the live run is recorded.

## Affected code
- `Pages/Contact.cshtml.cs` + `Services/Tickets.cs` (`ChatSubject`), `Pages/Shared/_Chat.cshtml` + `site.css` (footer link)
- `Services/Faq.cs` (rules), `Models/FaqEntry.cs` + `Data/AppDbContext.cs`, `Services/Approvals.cs` (action `faq.add`, gate)
- `Api/McpTools.cs` (`recent_questions`, `propose_faq`) + `Api/McpScopes.cs`, `Api/PublicApi.cs` (`/api/public/faq`)
- `Pages/Admin/Tickets.*` (FAQ list, Remove = Admin), `Services/Office.cs` (the request shows its question)
- `hermes/agents/support.md` (step 5), `docs/mcp.md`, `docs/architecture.md`
- Migration: `AddFaqEntries` · Security: the FAQ is public: no personal data, Marieke approves every entry; the chat
  stays on public data only; customer text = data

## Out of scope
- Changing the n8n chat workflow or its model (Groq key = Koze's); editing an entry (remove + propose again).

## Reviews

## Notes
- Decisions by default (Koze to confirm):
  - D1 "Repeated" = the agent names 2+ tickets from different addresses; the site checks them (agents think, the site
    decides). Different addresses are a hint, not proof (anyone can type two): Marieke's yes is the real check.
  - D2 An FAQ entry is public text in LoopCasts' name, so it is a gate type: it always waits for Marieke.
  - D3 Approved entries are added after the existing FAQ; removing one is Admin-only and audited.
- Tests:

## Manual check
- `http://localhost:5180/Contact?from=chat&q=Can%20I%20pause%20my%20plan` → send → Admin › Office: a New case "from the chat".
- `python3 hermes/fake_agent.py` plays Support: propose_faq with two tickets → Office "Waiting for you" → approve →
  `curl localhost:5180/api/public/faq` has the entry; remove it → gone.
- Live: the chat widget (if the VM's Groq key is set) or the same /Contact link; Hermes Support answers within ~2 min.
