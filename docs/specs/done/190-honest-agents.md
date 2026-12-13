# Honest agents: own names, an AI label, no promises without a tool  (#190)
Status: done · Area: agents (work board, MCP, Hermes) · Tests: unit + full suite

## Goal
Findings 11 and 9 of the 12/12 test: the AI agents act under the handbook people's names ("Lotte") without an AI
label, and they promised things nobody did (T-72 "we are sending the invoice", T-75 "money is on its way" with no
refund step). As a customer and as Marieke, I want every agent under its own name with an AI label, and no promise
the agent has no tool for, so that customers know when they talk to an AI (EU AI Act transparency) and every promise
is kept.

## Acceptance criteria
1. [x] The agents are "Orchestrator", "Support agent", "Finance agent", "Content agent", "Marketing agent", "IT agent";
   the handbook people (Lotte, Pieter, Yasmine, Tom) keep their names for their own logins. No name is both.
2. [x] Wherever an agent acts it shows as AI ("Support agent (AI)"): Office cards and 3D labels, timelines, the case
   page, agent pages, People, mails and ticket replies. The chat says it is an AI at the start and offers "Ask a person".
3. [x] `hermes/rules.md` + `agents/*.md`: an agent only states what it did through a tool on this case, never promises
   an action it has no tool for; anything else goes to Marieke (`ask_marieke`, later `ask_question`, #9).
4. [x] A reply saying a refund is done or on its way is held unless a refund on that case actually ran (the order is
   refunded), not only requested.
5. [x] `resend_invoice(order)` for Support only if the existing invoice mail can be sent again (same number, the
   existing n8n path); otherwise left out and written under Decisions.
6. [x] Tests for 1, 2 (server-rendered labels), 4 and 5. (The VM steps after the deploy: see Notes.)

## Affected code
- `Services/Cases.cs` (`Agents`: names with "(AI)"; `Cover` + `RefundWords` in `NeedsMarieke`; `CoverAsync`)
- `Pages/Admin/People`, `Agent`; `Pages/Admin/Office.cshtml.css` (the 3D name wraps); Office/timelines via `Agent.Name`
- `Api/McpTools.cs` (`reply_to_ticket` signs `me.Name`; `resend_invoice`), `Api/McpScopes.cs`, `docs/mcp.md`
- `Services/N8nNotifier.cs` (`ticket.replied` + `from`), `n8n/workflows/loopcasts-emails.json` (signature)
- `hermes/rules.md` ("Say only what you did"), `hermes/agents/*.md` · The chat already said it is an AI (#164)
- Migration: none expected · Security: the new tool only for agent-support, same checks as the admin page

## Out of scope
- `ask_question` and New task (#9, decision A); department logins (decision C, item 11).

## Reviews
- reviewer 13/12 (Business): the guard missed "paid you back", "transferred", "credited", "uitbetaald",
  "overgemaakt", and held "thanks for your payment, we'll get back to you": all fixed with tests. Left: a refund whose
  Stripe call failed still counts as Refund (Marieke approved it; the audit says to refund at Stripe); a word list
  has a ceiling (ADR 0008: a false alarm is one click).
- reviewer (Security): no leak, Support only, audited. Fixed: resend at most once a day per invoice. Left: a
  ticket's e-mail isn't verified, so a reply can confirm an address is a customer (as `customer_account` already can).
- reviewer (UX): the old site-run agents (Admin › Agents, Approvals, audit) still say "Finance agent" etc. without
  "(AI)": #196 (next) turns them into "Automatic checks". Left: old ticket replies keep their stored "Lotte (AI agent)".

## Notes
- Decisions by Koze (defaults, prompt 13/12): label = "<Department> agent (AI)"; the orchestrator is "Orchestrator (AI)";
  a ticket reply signs "Support agent (AI), LoopCasts"; old timeline rows keep their stored actor (scope), so they
  show the new name too.
- Decisions (default): "(AI)" is part of the agent's name (one place: every page, mail and timeline shows it); a
  person "Watches" their department's agent (by role); `Cover` = what Marieke approved on the case (None / Promise /
  Refund): only a refund that ran covers money going back; resend_invoice reuses the `invoice.created` mail (same
  number, no password link). Old stored authors stay as they were.
- After the deploy: copy `hermes/` to the VM and `bash setup.sh` (new tool + SOULs); import the e-mails workflow.
  Recorded in `docs/analysis/e2e-retest.md` (Live checks).
- Tests: `HonestAgentsTests` (names, resend once a day + only this customer's invoice, "money on its way" held with
  a promise), `WorkBoardTests` guard rows (+19) and the MCP reply signed "Support agent (AI)", `TicketsTests` (mail
  `from`), People/Office tests updated. Suite 746 green.

## Manual check
- Local: Office, Admin › Agent/agent-support, a case timeline and a ticket reply say "Support agent (AI)"; People shows
  Lotte as a person, not an agent. MCP reply "your money is on its way" without a refund → held.
