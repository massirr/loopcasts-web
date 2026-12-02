# Customer service agent drafts ticket replies for Lotte to approve  (#98)
Status: done · Area: admin · Tests: unit + full suite

## Goal
New support tickets (#96) get a drafted answer within minutes, from our public info and the customer's own plans and
invoices; Lotte only checks and clicks Send. Unclear or angry tickets go to a person instead of getting a draft.
As Lotte (customer service), I want an agent that reads each new ticket and drafts an answer, so that I only check and
click Send instead of writing every reply.

## Acceptance criteria
1. [x] A ticket that becomes New (created, or the customer answered) → within a minute or two the Customer service agent
   proposes a reply (`ticket.reply`, Support approves; MCP `propose_ticket_reply` for the customer-service client)
   with a category (billing, access, content, other) and a confidence, both shown on the approval card.
2. [x] Billing: the draft names the customer's relevant invoice number. Access: the draft states the plan status (active
   until …, ended on …, none found → asks which address). Content: names the course and the Courses page. Text =
   template + optional polish (never for refund wording).
3. [x] Refunds: the draft never promises one ("our finance team will look at it") and the ticket is flagged for Finance.
4. [x] Low confidence or angry tone → no draft; the ticket page says the agent left it to a person, and why.
5. [x] Lotte approves (the reply is stored and mailed like a reply she typed, ticket Answered), edits then sends (card
   link → ticket page with the draft in the reply box; sending there closes the proposal), or rejects (ticket stays New).
6. [x] One open proposal per ticket; a ticket answered by hand in the meantime makes the approval refuse.
7. [x] Visible in Admin › Agents (owner Lotte, Dry run) and in the 3D office (Support room).
8. [x] Tests: category/confidence/tone rules, invoice and plan status in the draft, refund flag, needs-a-person, one
   proposal per ticket, approve/edit/reject outcomes, re-check on approve.

## Affected code
- New `Services/Agents/CustomerServiceAgent.cs` (`Assess` rules + templates); `AgentRunner` (registered, rerun after a
  busy event); `Services/Approvals.cs` (`ticket.reply`, `Preview`/`EditPage`, `SettleAsync`); `Services/Tickets.cs`
  (`Draft`, `AddReply`, settle on reply/answer, erase drafts); `Pages/Contact` + `Pages/My` (raise `TicketNew`)
- `Pages/Admin/Approvals` (draft preview, edit link), `Pages/Admin/Ticket` (draft in the reply box, notes),
  `Services/Dashboard.cs` (refund lines), `Services/Office.cs` (data room), `Api/McpTools.cs` + `McpScopes` + `docs/mcp.md`
- Migration: none (the assessment is computed from the ticket, nothing stored)
- Security: draft only (ADR 0006); no customer text in the audit or run log; polish never gets e-mail addresses

## Out of scope
- AI deciding the category or tone (rules in code decide); auto-sending; refunds themselves (Finance, #99).

## Reviews
Reviewer (02/12/2026): Blocking: none by the tests, but 1 and 2 break criterion 6 and #94 (Erase) in a normal flow.
Fix: 1 (settle the pending draft in AnswerAsync), 2 (erase the ticket.reply payload and reason), 3 (guard the polish
against a refund promise), 4 (refund sentence in every category), missing tests (reject, stale draft, MCP tool).
Left: 5 (Finance-only login sees no refund line), 6 ("needs a person" not in the ticket list), 8 (culture formatting,
same as the rest of the site). All Fix items done, with tests.

## Notes
- Decisions by Koze (02/12/2026, #103/#98): agents in the app as code, draft only, a human approves, templates +
  optional AI text.
- Decisions (autonomous, to report): event-triggered on New tickets (+ daily 08:30); edit = the ticket page's own
  reply box; rules by keywords (EN/NL/FR); "needs a person" and the refund flag are computed, not stored (no
  migration, the agent stays read-only); refund lines on the dashboard for Admin (Marieke = finance).
- Tests: `CustomerServiceAgentTests` (rules theory, drafts with facts, approve/edit/reject/stale/closed, refund
  wording and the polish guard, MCP + erase, dashboard); 442 green. Manual: Contact → draft in seconds, edit + send
  and approve both mailed (Mailpit), angry refund ticket = notes + dashboard line.

## Manual check
- Logged out: `http://localhost:5180/Contact` → "I can't open my courses" with a customer's e-mail → as Lotte, within a
  minute `/Admin/Approvals` shows the reply card (access, plan status) → Approve → ticket Answered, mail in Mailpit.
- `/Contact` → "This is ridiculous, I want my money back!!!" → no card; ticket shows Needs a person + Finance flag.
- Another ticket → card → "Edit on the ticket" → change the text → Send → proposal gone, ticket Answered.
