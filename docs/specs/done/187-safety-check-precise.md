# The safety check lets harmless replies through  (#187)
Status: done · Area: admin (the gate) · Tests: unit (table-driven)

## Goal
Finding 8 of the 12/12 test: the safety net on agent replies held any digit and any link, so "this course has
8 lessons" and "see /Pricing" waited for Marieke. It must hold what can cost money or break a promise, and let
course facts and our own links through. As Marieke, I want only risky replies held, so that the gate stays meaningful.

## Acceptance criteria
1. [x] Held: money (€, $, %, amounts, "euro", "EUR"), refund/discount/credit/free-month words, dates and deadlines
   ("within 3 days", "by Friday", "tomorrow", a date), outside links, phone numbers.
2. [x] Passed: counts of course content (lessons, videos, minutes/hours OF video, modules, chapters; not "courses"),
   the site's own links (/Pricing, /Courses, the site's own domain), "n8n".
3. [x] An approved refund or promise on the case still covers only the money WORDS, never an amount, deadline or link.
4. [x] A table-driven test of must-hold and must-pass sentences, with the live 12/12 examples; when in doubt, hold.
5. [x] The same rule for every text the net checks (ticket replies, held newsletters, Marieke's own decision text).

## Affected code
- `Services/Cases.cs` `NeedsMarieke` (+ `CourseContent`, `OwnPath`, `FeelFree`); `Api/McpTools.cs` passes `N8nNotifier.BaseUrl` (`App:BaseUrl`)
- `tests/LoopCastsWeb.Tests/WorkBoardTests.cs`
- Migration: none · Security: a miss on money or a deadline is the risk: hold on doubt

## Out of scope
- Understanding meaning (no model in the check); credit notes.

## Reviews
- Reviewer (Security): text glued to a site link (query, path) hid coupons/outside URLs; look-alike hosts
  (`evil-<site>`), `<site>:443@evil.xyz`, long numbers as "Lesson 0471234567", USD/dollars, "courses" as a gift,
  "2 hours long", "feel free month" → all fixed: path segments only, host boundaries, 1-2 digit counts, currency words,
  more TLDs, "of video" required; 20 must-hold rows + covered-case theory. Left: spelled-out numbers ("twenty") without
  a currency word pass (pre-existing).
- Reviewer (Business): criteria 1-4 met; criterion 5: only McpTools calls the net (replies, newsletter openings);
  Marieke's decision text reaches a customer only through those. Left: none.
- Reviewer (UX): no UI change. Left: none.

## Notes
- Decisions by Koze (defaults, prompt 13/12): plain numbers without a unit stay held ("3"), only content units pass.
- Root cause (bugs): `Specifics()` matched any digit (`\d`) and every `https:` link, the site's own included.
- Tests: `WorkBoardTests` Guard_HoldsMoneyAmountsDeadlinesLinks (24), Guard_LetsCourseFactsAndOwnLinksThrough (45),
  Guard_Covered_NumbersStillHeld (3), ReplyToTicket_CourseFactsAndOwnLinkSent_OutsideLinkHeld (through MCP).

## Manual check
- Through the MCP tool in the in-memory app (`ReplyToTicket_CourseFactsAndOwnLinkSent_OutsideLinkHeld`): own link +
  "8 lessons" → sent; an outside link → held. Live: in the retest (a Support reply with lesson counts goes out).
