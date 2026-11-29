# Each course has its own price by level  (#68)
Status: done · Area: orders · Tests: full suite

## Goal
A single course costs more when it is more advanced, instead of one fixed €39 for every course. The price follows
the course's level (stored on the course), set in one place in code next to the plans.
As a customer, I want a single course to cost more when it is more advanced, so that the price matches the content.

## Acceptance criteria
1. [x] Given I buy a single course, then the order (and so Stripe and the invoice) uses the price of its level, stored excl. VAT.
2. [x] The price is read server-side from the course's level; a price sent by the browser is overwritten (hard rule 6).
3. [x] Level prices: beginner €29, intermediate €39, advanced €49 (excl. VAT).
4. [x] Courses page, course cards and the Order course list show each course's price incl. VAT (#67); Pricing says "from".
5. [x] Existing orders keep their snapshotted price.
6. [x] Tests: each level gets its price; a tampered form price is ignored; subscriptions keep the plan price.

## Affected code
- `Models/Plan.cs`: `Plans.SingleCoursePrice(level)`; the "single" plan price 29 = the "from" price
- `Pages/Order.cshtml.cs`: loads the live course, `Order.Price` from its level; options show level + price
- `Pages/Order.cshtml`, `Pages/Pricing.cshtml`, `Pages/Courses.cshtml`, `Pages/Shared/_CourseCard.cshtml`
- `Services/OldDataImport.cs`: old single-course prices 29/39/49 no longer warn
- Migration: none
- Security: price from the database course's level, never from the form

## Out of scope
- Admin screen to edit prices (#63). Discounts, bundles, subscription prices.

## Reviews
- Reviewer (business, security, UX): level price applied server-side and snapshotted, so Pay, invoice and Stripe are correct; tampered price overwritten (tested). Fixed: old-import warning for 39/49, level amounts in the plan text (chatbot `plans` tool sees them), "incl. VAT" in the course list. Left: the Order summary keeps "from €35.09" above the chosen course line (the exact price is in that line); `Course.Price` (CSV `single_price`) is imported but unused.

## Notes
- Decisions (Claude, while Koze was away; Koze reviews): price by **level in code**, not the catalogue's `single_price` column: that column is inconsistent (beginner courses at €49, advanced at €39), which is the problem the reviewer reported. So the original "course without a price" criterion fell away (every course has a level). `Course.Price` is kept for #63 (Admin → Courses), where a per-course override could come back.
- Tests: `CheckoutPagesTests.SingleCourse_PriceFollowsLevel_NotTheForm` (3 cases), `Subscription_KeepsThePlanPrice`; suite green. Pages checked locally with curl.
- Manual check: an advanced-course order through Pay not clicked by Claude; Koze checks it in the combined review.

## Manual check
- `http://localhost:5180/Courses` → beginner cards €35.09, intermediate €47.19, advanced €59.29 (incl. VAT).
- Order an advanced course → Pay shows €59.29 (€49.00 excl. VAT).
