# Cards in one row line up on Agents and Approvals  (#144)
Status: done · Area: ui · Tests: unit

## Goal
On Admin › Agents and Admin › Approvals the instructions box, "Save instructions" and the Run now / Dry run / Pause
buttons of cards in one row sit at different heights. The pricing cards had the same problem and were fixed in #18;
that fix becomes one shared rule for every card grid.
As a LoopCasts admin, I want cards in one row to line up, so that Admin › Agents and Admin › Approvals look tidy in
the demo.

## Acceptance criteria
1. [x] Given Admin › Agents on desktop, then the instructions box, "Save instructions" and the run buttons of the
   cards in one row sit at the same height.
2. [x] Given Admin › Approvals on desktop, then the buttons of the cards in one row sit at the same height.
3. [x] The fix is one shared CSS rule (the #18 pricing pattern: the card is a column, its foot sits at the bottom),
   used by Pricing, Agents and Approvals, not a rule per page.
4. [x] At 360px and 720px the cards stack cleanly; the body never scrolls sideways.
5. [x] A test checks the pages use the shared rule (no per-page copy).

## Affected code
- `wwwroot/css/site.css` (shared `.card-foot`), `Pages/Pricing.cshtml(.css)`, `Pages/Admin/Agents.cshtml`,
  `Pages/Admin/Approvals.cshtml`; also the other card grids with actions: `Pages/My.cshtml`,
  `Pages/Admin/People.cshtml(.css)`, `Pages/Admin/Customer.cshtml`
- Migration: none

## Out of scope
- Redesigning the cards' content.

## Reviews
- Reviewer (Business): all 5 criteria met; only one line of copy added ("You can't offboard yourself."), needed for the
  even row. Fixed: the test now matches a real `class="…card-foot"` attribute and the rule by pattern.
- Reviewer (Security): no change to handlers, routes, validation, prices or authorization. Left: none.
- Reviewer (UX): one shared rule, no overflow, aria-labels kept; wrapped markup re-indented. Left: browsers without
  `:has()` (Safari < 15.4, Firefox < 121) show the old unaligned cards (noted in `site.css`).

## Notes
- Decisions (by default, Koze to confirm): the pricing fix (`Pricing.cshtml.css`, #18 commit 16bf1d9: `.plan` flex
  column + `margin-top: auto` on the button) becomes `.card-foot` in `site.css`; Pricing moves to it too.
  "Every card grid": My, People and Customer use it as well; Finance's stat tiles have no actions, so they stay.
  People: your own card shows "You can't offboard yourself." where the others have Offboard, so the row stays even;
  a closed `<details>` with `display: grid` kept an 8px gap for its hidden content (gap 0 while closed).
- Measured locally (Playwright, 1320px): Agents run rows 935/935/935 and 1721×3 (were 935, 836, 861, 1547, 1721,
  1522); Approvals Approve 812/812; Pricing 511×4; People Save 537×3. 720px: two per row, equal; 360px: one column,
  no sideways scroll on any of them.
- Tests: `DocsTests.CardGrid_ActionsUseTheSharedCardFoot` (6 pages use `card-foot`, the rule is in `site.css`, no
  page-level `margin-top: auto` copy).

## Manual check
- `http://localhost:5180/Admin/Agents` and `/Admin/Approvals` at 1320px: buttons in one row at one height; 720px and
  360px: stacked, no sideways scroll. `/Pricing` unchanged.
