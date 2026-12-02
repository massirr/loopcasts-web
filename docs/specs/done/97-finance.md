# Finance: Stripe income sync, reconciliation, comparisons over time  (#97)
Status: done · Area: invoices · Tests: unit + full suite

## Goal
Marieke stops adding up payments by hand: the site pulls Stripe payments and refunds in every day, checks them
against our invoices, and shows income over time in Admin › Finance, with the mismatches she must look at.
As Marieke (finance), I want Stripe income pulled in automatically and checked against our invoices, with
comparisons over time, so that I stop adding up payments by hand and see straight away when a payment has no
invoice (or the other way round).

## Acceptance criteria
1. [x] A daily job in the site (like `AccountExpiry`, ADR 0001 rule 1) fetches Stripe payments and refunds (test
   mode) and stores them; running it twice stores nothing twice. No Stripe key = the job does nothing and Finance says so.
2. [x] Reconciliation: each Stripe payment ↔ exactly one invoice with the same amount and currency. Mismatches
   (payment without invoice, invoice without payment, amount differs, refund without credit note) show in
   Admin › Finance and as a dashboard attention item. Invoices that never went through Stripe (old site, bank transfer) don't count.
3. [x] Admin › Finance (Finance + Admin): income per month (incl. and excl. VAT, VAT due); this month vs last month
   (income, new customers, cancellations); this year vs the old site (orders/invoices imported in #7), as inline SVG charts.
4. [x] CSV export of one month for the accountant (one line per invoice, totals that match the page).
5. [x] Amounts always come from Stripe and the invoices, never typed. All money math in code, with unit tests
   (VAT, refunds, rounding, cents ↔ euro).
6. [x] Tests for each criterion; docs (architecture) updated.

## Affected code
- `Services/StripeService.cs` (`TransactionsAsync`), `Services/Finance.cs` (+ `FinanceSyncService`), `Program.cs`
- `Models/StripeTransaction.cs` (payments and refunds, `Kind`), migration `StripeTransactions`
- `Pages/Admin/Finance` (+ CSV handler), `Services/StaffService.cs`, `Services/Dashboard.cs`
- Security: Finance + Admin only; nothing from the browser decides an amount; no card data stored (Stripe ids only)

## Out of scope
- Credit notes (not modelled yet: a refund is always listed as "without credit note"); live mode; bank feeds.

## Reviews
- Reviewer (business): criteria met; "this year so far" and "ended" edge cases → fixed (Brussels month; only
  accounts that really ended). Left: the refund mismatch stays on the dashboard until credit notes exist (out of scope).
- Reviewer (security): no blocking holes. Fixed: host + port compare, page cap = failed sync, unique-index race,
  CSV month range. Left: the CSV export (names, VAT numbers) is not audited.
- Reviewer (UX): plain copy, tables mirror the charts. Fixed: plain problem labels. Left: axis text ~8px at 360px
  (tables hold the same numbers).
- Blocking: none. Left: payments made in the Stripe dashboard (no `success_url`) aren't counted; an order paid
  during a sync shows "invoice without payment" until the next sync.

## Notes
- Decision by Koze (02/12/2026): all three comparisons (Stripe vs invoices, this year vs old site, month vs month).
  Stripe stays in test mode. No paid Azure.
- Autonomous decision: the laptop and the live site share one Stripe test account, so the sync keeps only sessions
  whose `success_url` points at this site (`App:BaseUrl`) and refunds of those payments. Otherwise each database
  lists the other's payments as "without invoice".
- Criterion 3 "cancellations" = "Ended without renewing" (accounts that ended with nothing running on after them).
- Tests: `FinanceTests` (money, reconcile, sync once + other site skipped, Stripe down + page cap, per month, new /
  ended, CSV + formula guard, dashboard item + roles); full suite 417 green. Manual check done locally (Marieke).

## Manual check
- `http://localhost:5180/Admin/Finance` as Marieke (Stripe test key set) → "Run now" → payments listed, a test
  payment matches its invoice → charts per month → this year vs old site → mismatches list → CSV of this month
  opens in a spreadsheet with the same totals → dashboard attention item for a mismatch.
