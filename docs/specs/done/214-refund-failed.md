# A refund that failed at Stripe says so, and Finance can retry it  (#214)
Status: done · Area: orders · Tests: full suite

## Goal
After Marieke approves a refund the order says "Refunded" even when Stripe refused it (#188 Left); the only trace is
an audit line, so a customer can wait for money that never left. After this the order says "Refund failed" until
Finance retries it at Stripe or confirms it was done in the Stripe dashboard.
As Finance, I want a failed refund to say so with a retry, so that no customer waits for money that never left.

## Acceptance criteria
1. [x] Given an approved refund that Stripe refuses (or the call fails), then the order shows "Refund failed" (not
   "Refunded") wherever an admin page shows an order status; access still ends as approved.
2. [x] Admin › Orders has a "Refund failed" filter and says how many there are.
3. [x] "Try again at Stripe" retries the same refund (Stripe's idempotency key: no double refund); success →
   "Refunded", failure → stays "Refund failed" with a message. Audited.
4. [x] "Refunded in the Stripe dashboard" closes it by hand → "Refunded". Audited with who did it.
5. [x] The customer never sees "Refunded" on an invoice while the money hasn't gone back.
6. [x] Tests cover criteria 1–5.

## Affected code
- `Models/Order.cs` (`RefundFailedAt`, `State` "Refund failed"), migration `OrderRefundFailedAt` (one nullable column)
- `Services/Approvals.cs` `AfterRefundAsync` sets/clears it after the Stripe call
- `Pages/Admin/Orders.cshtml(.cs)`: filter, banner, `RetryRefund` + `RefundDone` (Finance/Admin only, audited)
- Also say "refund failed" (review): `_OrderStatus`, `CustomerData.RefundsAsync` (invoice labels), `Api/McpTools.cs`
  `customer_account`, `Services/Finance.cs` site refunds, `Pages/Admin/Customer.cshtml` order count
- Security: handlers check the role (Support gets 403), only the order id from the form, order must be a failed refund

## Out of scope
- Credit notes (#159/#188 Left); Finance totals (already from Stripe's refund transactions).

## Reviews
- Reviewer (business): MCP `customer_account`, Finance totals and Admin › Customer still said "refunded" → fixed +
  tested. Retry/done race → a retry re-checks the order after Stripe answers (a hand close wins). Latest attempt time
  kept. Left: Stripe replays its first answer to the same idempotency key for ~24 h, so a retry right after fixing
  it in the dashboard can still fail; the message says to refund in the dashboard and mark it refunded.
- Reviewer (security): authz, antiforgery, server-side order check, audit actor fine; migration adds one nullable
  column. Left: none.
- Reviewer (UX): flashes and labels fine; Support now sees "Finance retries it". Left: none.

## Notes
- Decisions by Koze: act autonomously (16/12). Defaults chosen: access stays off after a failed refund (Marieke's
  decision stands); the customer sees no refund label until it really happened.
- Tests: `RefundFailedTests` (9); the `RefundedEverywhereTests` refusal case now expects "Refund failed";
  `FakeApi` got a settable answer.

## Manual check
- Done 16/12 locally (Playwright, scratch DB, Stripe off): banner + filter + "Refund failed" badge; retry says
  Stripe isn't connected here; "Refunded in Stripe dashboard" makes it Refunded.
- Approve a refund with Stripe off/refusing → Admin › Orders shows "Refund failed", filter lists it.
- "Refunded in the Stripe dashboard" → "Refunded", audit line with my name.
