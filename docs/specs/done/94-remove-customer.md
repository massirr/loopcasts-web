# Remove a customer: disable now, erase on request  (#94)
Status: done · Area: accounts · Tests: unit + full suite

## Goal
Support and Marieke remove a customer in one action instead of editing logins, accounts and orders by hand.
Disable stops everything at once and can be undone; Erase (GDPR request) removes the personal data for good, while
the invoices stay as the law asks.
As Marieke or Lotte (support), I want to remove a customer with one action, and erase their personal data when they
ask, so that cancellations and GDPR requests no longer mean editing several places by hand.

## Acceptance criteria
1. [x] Admin › Customers (Admin + Support): find a customer by e-mail or name; one page per customer with the
   login, orders, accounts, team seats they bought and the status. Staff logins are not managed here (People, #90).
2. [x] **Disable**: login blocked and open sessions end within a minute; every account of theirs off (access and
   renewal reminders stop). Team seats they bought: flagged "buyer disabled", teammates keep what was paid
   (decision in #94). Newsletter: #87 skips disabled customers.
3. [x] **Re-enable** after Disable: login works again, accounts that haven't ended are on again. Not after Erase.
4. [x] **Erase** (GDPR): only after typing the customer's e-mail to confirm. Login deleted; name, e-mail, company,
   VAT number and address on their orders and accounts anonymised; invoices unchanged (kept 7 years); the Stripe
   customer deleted through the API where one exists. Cannot be undone.
5. [x] Audit-logged (`customer.disable`, `customer.enable`, `customer.erase`) without personal data in the entry
   (the audit log is append-only, so an erased e-mail must never be in it).
6. [x] Disable also works as a proposal (`customer.disable`, Support approves; MCP `propose_disable_customer` for
   customer-service). Erase is never an agent action.
7. [x] The customer gets a short confirmation e-mail via n8n after Disable or Erase (event to the webhook; the site
   decides, the mail only informs, ADR 0001). n8n down = the action still happens.
8. [x] Tests for each criterion; `docs/architecture.md` known limit "no anonymising" replaced.

## Affected code
- New `Pages/Admin/Customers` + `Customer`, `Services/CustomerRemoval.cs` (search, find, disable, enable, erase)
- `Services/Approvals.cs` (catalogue `customer.disable` + optional `After` step; customer text kept out of the audit),
  `Services/Audit.cs` (e-mail addresses masked), `Services/PaymentService.cs` (no payment after an erase),
  `Services/StripeService.cs` (`DeleteCustomersAsync`), `Services/N8nNotifier.cs` (two events),
  `Api/McpTools.cs` + `McpScopes.cs` (`propose_disable_customer`; `-` → `_` in key settings), `StaffService` (pages + nav)
- `n8n/workflows/loopcasts-emails.json`: events `customer.disabled`, `customer.erased`
- Migration: none (the disabled mark is an Identity claim `customer_disabled`)
- Security: Admin + Support only; never a staff login; erase confirmed by the e-mail; POSTs validated server-side

## Out of scope
- Newsletter unsubscribe (#87). Releasing team seats (seats are flagged). Customer self-service erase.

## Reviews
Reviewer (Business): criteria 1-8 met in code and tests. Fixed after review: teammates listed on the customer page
(criterion 1/2), an erased unpaid order paid later is refused (no login or mail for the dead address).
Left: a disabled buyer's new paid order gets an active account (login stays locked; staff click Enable); a team seat
removed during Disable comes back on Enable (rare).
Reviewer (Security): authz, server-side validation, Erase confirmation, no PII in logs, Erase never an agent action: fine.
Fixed after review: reasons/reject notes of `customer.*` proposals and arguments of personal MCP tools stay out of the
append-only audit (pointer only, Erase clears the proposal text); Stripe queried for every e-mail spelling.
Reviewer (UX): nothing blocking. Fixed: "As agreed" removed from the Disable mail. Left: no confirm step before
Disable (it can be undone).
Blocking: none.

## Notes
- Decisions by Koze: disable now, erase on request; invoices kept (#94). Autonomous, to confirm (comment in #94):
  team seats flagged, not released; erase never by an agent.
- Tests: `CustomerRemovalTests` (disable/enable/erase, staff refused, search, proposal via MCP + approve, n8n down,
  audit masking, payment after erase), `McpScopesTests` (support key via `customer_service`, names-only arguments),
  `DashboardTests` (nav). Full suite 389 green. Manual check done locally (both mails in Mailpit via n8n).
- Criterion 2's newsletter part belongs to #87: skip logins with the claim `customer_disabled`.
- Found while testing: Azure Linux setting names allow no `-`, so the #93 `customer-service` key could never be set
  live; the key setting is now `Mcp:Clients:customer_service:Key`.

## Manual check
- `http://localhost:5180/Admin/Customers` as Lotte → find a test customer → Disable → their login fails, /My closed,
  Mailpit shows the mail (n8n up) → Re-enable → works again → Erase with the e-mail typed → orders show "erased",
  invoice unchanged, Admin › Audit has the three entries without the e-mail.
