# Prices incl. VAT from the start  (#67)
Status: done · Area: orders · Tests: full suite

## Goal
A customer sees the price they will pay from the first page, so the VAT at checkout is no surprise, and consumer
prices follow Belgian law (shown incl. VAT). Prices stay stored excl. VAT; only what the pages show changes.
As a customer, I want to see prices including VAT from the start, so that the total at checkout is no surprise.

## Acceptance criteria
1. [x] Given I open Pricing, Courses or Order, then the main price is incl. 21% Belgian VAT (monthly €15 → €18.15).
2. [x] Given I look at a price, then the excl.-VAT amount is shown under it in small text "for companies".
3. [x] Given my order gets another VAT result (company with valid EU VAT number, outside EU), then Pay shows the exact total from `VatCalculator` with a short line why it differs.
4. [x] The shown incl.-VAT price comes from `VatCalculator` (one formula), not a second calculation in a view.
5. [x] Prices stay stored excl. VAT (`Plans`, orders, invoices unchanged); no migration.
6. [x] Tests: shown price = `VatCalculator` result for Belgium, private customer.

## Affected code
- `Services/VatCalculator.cs`: `ConsumerPrice` (Belgian private customer total, same `Calculate`)
- `Pages/Pricing.cshtml`, `Pages/Courses.cshtml`, `Pages/Shared/_CourseCard.cshtml`, `Pages/Order.cshtml`: incl. VAT big, excl. VAT small
- `Pages/Pay.cshtml`: "No VAT: outside the EU" line; "Incl. VAT" line only when VAT was added
- `Pages/_ViewImports.cshtml`: `@using LoopCastsWeb.Services`; `n8n/knowledge/faq.md`: site incl. VAT, tool excl. VAT
- Migration: none
- Security: display only; the amount charged still comes from `Plans` + `VatCalculator` server-side

## Out of scope
- Prices per course level (#68). Public API stays excl. VAT on purpose (#29).
- Changing the price amounts themselves.

## Reviews
- Reviewer (business, security, UX): criteria 1, 4–6 met, Pay branches correct for every VAT case, charged amount stays server-side. Fixed: "VAT number in another EU country" (Belgian companies pay 21%), excl. VAT on Courses + "incl. VAT" on the course card, "Incl. VAT" line hidden at 0% VAT, FAQ sentence. Left: n8n system prompt still says "prices are excl. VAT" (true for the tool; change with the next n8n assistant update); "21%" also written in the Pricing intro; Pay lines covered by manual check, not a test.

## Notes
- Decisions by Koze: main price = Belgian private customer incl. VAT; excl. VAT shown small for companies.
- Tests: `VatCalculatorTests.ConsumerPrice_EqualsBelgianPrivateCheckoutTotal` (3 cases), suite 239 green. Pages rendered locally (curl): Pricing €18.15 / €15.00, Courses €47.19.
- Manual check: Pay for a company with a valid EU VAT number / outside the EU not clicked through by Claude; Koze checks it in the combined review.

## Manual check
- `http://localhost:5180/Pricing` → monthly shows €18.15 big, "€15 excl. VAT for companies" small.
- `http://localhost:5180/Order?plan=monthly` → same; company with a valid VAT number → Pay shows €15.00 and why.
