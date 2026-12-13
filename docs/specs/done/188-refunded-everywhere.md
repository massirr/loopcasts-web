# A refunded order shows Refunded everywhere  (#188)
Status: done · Area: orders · Tests: unit + full suite

## Goal
Finding 14 of the 12/12 test: after the T-75 refund the ticket sidebar still showed the order as "Paid, €149.00 excl.
VAT". First prove the refund ran (Stripe test refund for Stripe orders; test-payment and simulated orders marked
refunded and audited), then show one status everywhere. As Marieke, I want "Refunded" wherever the order shows, so
that nobody tells a customer it is still paid.

## Acceptance criteria
1. [x] An approved refund of a Stripe order runs a Stripe (test mode) refund; a test-payment or simulated order is
   marked refunded without Stripe; both audited. A Stripe refund that fails is audited with what to do (see Decisions).
2. [x] A refunded order shows "Refunded" on the ticket sidebar, the customer page, Orders, Invoices and Finance.
3. [x] Every amount says excl. VAT or incl. VAT, in the same words everywhere.
4. [x] Live T-75 checked: what really ran (Stripe refund id or audit line) is written in docs/analysis/e2e-retest.md.
5. [x] Tests cover the status in each place and both kinds of refund.

## Affected code
- `Models/Order.cs` (`State`, get-only), `Pages/Shared/_OrderStatus.cshtml` (the one label)
- `Pages/Admin/Ticket.cshtml` (sidebar: a list, not a table), `Customer`, `Orders(.cs)` (Refunded filter), `Invoices(.cs)`,
  `Finance.cshtml`; customer side `Pages/My(.cs)`, `Pages/Invoice(.cs)`
- `Services/CustomerData.cs` (`RefundsAsync`), `Services/Finance.cs` (`SiteRefundsAsync`), `Services/TeamSeats.cs`
- No migration: `Order.RefundedAt` already existed · Security: Admin decides refunds (the gate), unchanged

## Out of scope
- Credit notes (a real business needs one per refund: noted for #166); partial refunds.

## Reviews
- reviewer 13/12 (Business): criterion 1 as first written (a failed refund leaves the order Paid) is not what the code
  does; the invoice said "the money went back" even when Stripe refused; Finance missed a hand-paid order with an
  abandoned checkout session; refunded team licences still listed. All fixed or decided (see Decisions/Tests).
  Left: the date under the Orders status is unlabelled (the badge above it says which date it is).
- reviewer (Security): nothing found. Left: none.
- reviewer (UX): `Ticks` trick → `TryGetValue`; the partial now reads `Order.State`. Left: Refunded stays grey
  (`status-off`): a refund is finished business, not something to act on.

## Notes
- Decisions by Koze (defaults, prompt 13/12): one status label helper for every page; an invoice stays (number kept),
  marked refunded.
- Decision (default, 13/12): the refund decision is saved first, then Stripe is called (existing design: one approver
  gets there, the idempotency key stops a double refund). So a Stripe failure leaves the order Refunded with an audit
  line "refund it in the Stripe dashboard"; the invoice only says "Refunded on <date>", never "the money went back".
- Decision (default): Finance counts a site refund when Stripe has no payment for the order (not "no PaymentId"), so a
  refund is counted once: from Stripe's list or from the site.
- Root cause (bugs): every page wrote its own `IsPaid ? "Paid" : "Waiting"`; `RefundedAt` was set but never shown.
  T-75 on live = order #138 (simulated, €180.29), approved 12/12 15:13: refunded, no Stripe payment.
- Tests: `RefundedEverywhereTests` (state; Stripe OK / Stripe refuses / no Stripe; every admin page, /My and the
  invoice as the customer; Finance counts once, 3 cases), `TeamSeatsTests.NoLicence_WhenRefunded`. Suite 719 green.

## Manual check
- Local: Simulation refund → approve → ticket sidebar, Customer, Orders, Invoices, Finance all say Refunded.
