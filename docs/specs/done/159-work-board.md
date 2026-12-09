# The site becomes the shared work board: cases, hand-offs, the gate  (#159)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Teacher (09/12): the agents must work like a real workflow and Marieke must see every stage. Every piece of work
becomes a case on the site; Hermes agents pick cases up, hand them on and close them through the site's MCP tools; the
site's C# rules decide and record every step. Agents act alone except refunds, discounts/credits and promises to a
customer, which wait for Marieke. ADR 0008 replaces ADR 0006.
As Marieke, I want every piece of work as a case that agents move through stages, so that I see who does what and
decide only refunds and promises.

## Acceptance criteria
1. [x] A case has a title, department, stage (New → With a department → Working → Waiting for Marieke → Done), who
   has it, since when, and what it is about (ticket, order, course, newsletter, signal).
2. [x] Sources open a case once per subject: a new ticket (contact form, chat "Ask a person", simulation), a Stripe
   mismatch, a course without lessons, the monthly newsletter, a security signal. The in-app C# agents stop proposing
   (each one: case source or retired, see Notes).
3. [x] The site records the timeline of every case: created, triaged, taken, handed to X with a note, each action and
   its result, waiting for Marieke, approved/rejected, closed.
4. [x] MCP, one key + scope per agent (orchestrator, support, content, finance, marketing, it): `my_work`, `take`,
   `hand_off(case, department, note)`, the department's own actions (ticket reply, lessons, publish course, mark
   paid, newsletter, ...), `ask_marieke(case, what, why)`, `close`. Every action passes the existing C# checks; a
   tool outside the agent's scope is refused.
5. [x] The gate: a refund, discount/credit or promise runs only after Marieke approves (Admin › Approvals shows only
   these). An outgoing customer message that mentions money back, a discount, an amount or a deadline and is not
   covered by an approved request is held for Marieke (false alarms fine, misses not).
6. [x] One agent or all can be paused (`Cases.SetPausedAsync`, audited; Marieke's switch is on the agent pages, #160);
   a paused key gets a clear refusal and its cases wait. A daily action limit per agent refuses more actions that day.
7. [x] `GET` "anything for me?" per agent key answers only a count (one cheap query) and records the check-in.
8. [x] The whole loop is tested with a fake agent: xUnit through the real app + a script that calls `/mcp`.

## Affected code
- `Models/Case.cs` (new) + migration `AddCases`; timeline = `CaseEvent` (own table, see Decisions)
- `Services/Cases.cs` (new), `Services/Approvals.cs` (gate), `Services/Agents/*` (sources), `Services/Tickets.cs`
- `Api/McpTools.cs`, `Api/McpScopes.cs`, `Program.cs` (check-in endpoint), `docs/mcp.md`
- Security: least privilege per key; customer text = data in tool results; refunds only via the gate

## Out of scope
- The agent pages (#160), the Office redesign (#162), the Hermes profiles (#161).

## Reviews
- Reviewer (business): criteria 4 and 8 met; 1, 2, 3, 6 met in code but not visible (no pause/timeline UI) and no
  backfill of old tickets. Left: the board and pause UI to #160 if Koze confirms; the refund credit note as a follow-up.
- Reviewer (security): the gate is sound for refunds (one-time run, idempotency). Findings 1-6 open: audit-log leak,
  Erase gaps, guard coverage/bypasses, department check, unverified e-mail, injection marking. Left: guard false
  negatives beyond the widened list (ADR accepts a word list).
- Reviewer (UX): no pages added; errors visible as tool refusals; gaps: the misleading accept_suggestion hint, "Held"
  on a duplicate, no Marieke-side case view. Left: case and pause pages to #160/#162.
- Fixed after review: (1) promise/refund texts and notes stay out of the audit log (`AuditText`, also on approve);
  (2) Erase clears held replies, promises, refund reasons and the customer's order cases, expires waiting requests,
  closes ticket cases (`Cases.ClearAsync`); (3) wider word list (EN/NL), links always held, an approval covers only
  money words (never an amount, a deadline or a link); (4) `accept_suggestion` only in the suggestion's department;
  (6) titles, timeline notes and Marieke's notes inside `<data>`, every `<`/`>` of others' text neutralised;
  (8) old New tickets get a case at start-up (once); (11) a duplicate request is refused, not reported as held;
  (12) a Marieke-only suggestion says so. Tests: `Erase_ClearsHeldTextPromisesAndOrderCases`,
  `CustomerText_IsData_OldTicketsBackfilled`, the guard theory, the department check, the audit check.
- Left: (5) the ticket's e-mail is not verified, but a reply only goes to that address and a refund only back to the
  paying card, after Marieke: no data reaches the sender. (7) UI in #160/#162. (9) no credit note: the invoice stays
  and income still counts a refunded order until an accountant asks. (10) take/reply races: one agent per department.

## Notes
- Decisions by default (Koze to confirm):
  - The timeline is its own table (`CaseEvent`), not the audit log: a hand-off note can quote a customer and the audit
    log is append-only; Erase clears a ticket case's title and steps. Every MCP call is still in the audit log.
  - A ticket opens a case at **New** (the orchestrator triages); a site check that knows its department (Stripe
    mismatch → Finance, empty course → Content, newsletter → Marketing, security/GitHub → IT) opens it there at once.
  - The in-app agents are case sources; their draft is kept as the case's **suggestion** (`accept_suggestion` runs it
    with the same checks), so the outline writer (#138), the newsletter draft and the GitHub steps stay usable. The
    customer-service drafter is retired (a ticket is a case). Content opens at most 2 lesson cases at once.
  - The gate's types are `order.refund`, `case.promise` and the held reply/newsletter; only an Admin decides. A refund
    ends the order's access and refunds at Stripe after the save (idempotency key per order); a simulated order has no
    Stripe payment, so it is only marked refunded. No credit note yet (add one when an accountant asks).
  - The guard holds any agent-written customer text with money words, a currency, a % or ANY digit, or a deadline
    word (English + Dutch). A refund or promise approved on the same case covers later messages.
  - A reply is signed "<first name> (AI agent)": customers know they talk to an AI.
  - Daily limit 300 MCP calls per agent (`Agents:DailyActions`); a Working case comes back in the inbox after 10
    quiet minutes; the check-in time is kept in memory (lost on restart until the next minute).
  - ADR 0006's waiting proposals are retired once at start-up (audited `proposal.expired`, "ADR 0008 …").
  - `staff.offboard` and every Admin-department action are refused for an agent (only Marieke, in People).
  - The pause switch on a page comes with #160 (the agent pages); the rule, the refusal and the tests are here.
- Tests: `WorkBoardTests` (fake agent = JSON-RPC to /mcp of the real app: refund flow end to end, pause one/all,
  daily limit, scope, inbox, erase, suggestion, the guard, retire); agent tests now assert cases; 623 green.
  `python3 hermes/fake_agent.py` run locally: ticket → triaged → Support → refund reply held (screenshot sent).

## Manual check
- Done 09/12: `python3 hermes/fake_agent.py` against `http://localhost:5180/mcp`: a /Contact ticket → orchestrator
  triages to Support → Support's refund reply is held (request in Admin › Approvals, screenshot); `case_details` shows
  each step. Approve/reject → back to the department → done: `RefundFlow_…` through the real app.
