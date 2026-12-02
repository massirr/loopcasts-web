# Support tickets from the contact form and chat hand-off  (#96)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Questions from a contact form and from the chat assistant land as tickets in one list, so none get lost and Lotte
(support) works from Admin › Tickets instead of a mailbox. Replies go out by e-mail and the customer also sees them on /My.
As a customer with a question, and as Lotte, I want questions to land as tickets in one place, so that no question
gets lost, and Lotte works from one list instead of a mailbox.

## Acceptance criteria
1. [x] `/Contact`: name, e-mail (pre-filled when logged in), subject, message → a ticket + its reference number.
   Server-side validation, rate limit, card/bank numbers masked before storing (same pattern as #76). Works with n8n down.
2. [x] Chat hand-off: when the assistant can't answer, it offers "Ask a person"; that opens `/Contact` with the chat
   question filled in, and sending it creates a ticket marked "chat".
3. [x] Admin › Tickets (Support + Admin): columns New, Waiting for customer, Answered, Closed; filters; oldest
   unanswered first. A ticket shows the customer's plans and orders beside it.
4. [x] Reply from the ticket page: the e-mail goes out through n8n (ADR 0001) and is stored on the ticket, then the
   status changes. n8n down = the reply is stored and the page says the mail didn't go.
5. [x] The customer sees their tickets and our replies on /My, and can answer there (the ticket goes back to New).
6. [x] Dashboard (#92): tile "open tickets" and the attention item "unanswered > 24 h".
7. [x] Personal data: Erase (#94) deletes the customer's tickets; an e-mail change moves them; the audit log has
   ticket ids and statuses, never customer text.
8. [x] Tests for each criterion; docs (`docs/n8n.md`, architecture) updated.

## Affected code
- `Models/Ticket.cs` (+ `TicketMessage`), `Services/Tickets.cs`, `Pages/Contact`, `Pages/Admin/Tickets` + `Ticket`, `Pages/My`
- `Services/StaffService.cs` (PageDepartments + Navigation: Support), `Services/Dashboard.cs`, `Program.cs` (rate limiter)
- `Services/N8nNotifier.cs` (`ticket.replied`), n8n "LoopCasts e-mails" + the assistant's "Check answer" node
- `Services/CustomerRemoval.cs` (erase), `CustomerData.MoveToEmailAsync` (e-mail change), `Pages/Privacy`
- Migration: `20261202163929_Tickets`
- Security: the contact form is public (validation, rate limit per IP, antiforgery, masking); /My shows only the
  logged-in e-mail's tickets; customer text never goes into the audit log.

## Out of scope
- Inbound e-mail (the Mailtrap sandbox can't receive); attachments; an agent drafting replies (later, #100).

## Reviews
Reviewer (Business): criteria 1-8 hold. Fixed: chat prefill page test, privacy sentence. Left: no retention rule for tickets (kept until Erase).
Reviewer (Security): authz, ownership, antiforgery, validation, masking, audit without text, erase and move correct. Fixed: logged in = the login's e-mail; name/subject on one line (mail header). Left: a logged-out visitor's e-mail is unverified (like any contact form); the IP limit needs `ASPNETCORE_FORWARDEDHEADERS_ENABLED` (set on Azure) and is in memory, one instance.
Reviewer (UX): follows loopcasts-ui. Fixed: /My thanks visible (no #tickets jump), no pre-selected "Answered". Left: the 429 page is plain text.

## Notes
- Decisions by Koze (#96, #103): chat hand-off + contact form (the form works when n8n is down). Inbound e-mail out of scope.
- Autonomous, to confirm (comment in #96): the issue said "through a site API with its own secret". The AI may never
  ask for an e-mail (prompt rule 4), so a person has to type it in a site form anyway. So "Ask a person" is a link to
  `/Contact` with the question filled in: no extra API or secret, and it still works when n8n stops after the answer.
- The #76 IBAN pattern ate the word after an IBAN (case-insensitive groups): tightened in both places (C# + n8n).
- Tests: `TicketsTests` (9: open + mask + audit, rate limit, board, reply + n8n down, customer answer, dashboard,
  e-mail move + pages, contact page prefill + login e-mail, mask), `CustomerRemovalTests` (erase), `DashboardTests`;
  `n8n/eval/check-answer.test.mjs` (Ask a person). Suite 408 green.

## Manual check
- `http://localhost:5180/Contact` (logged out) → send → reference shown → Admin › Tickets as Lotte: in New, oldest
  first, plans/orders beside it → reply "waiting for customer" → mail in Mailpit (http://localhost:8025) → as the
  customer on /My: the reply, answer it → back in New → dashboard tile + "> 24 h" item. Chat: ask something personal
  → "Ask a person" → form filled in.
