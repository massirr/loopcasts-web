# Decide in one place: a decision bar on Approvals cards and the case page  (#189)
Status: done · Area: admin (the gate) · Tests: unit + full suite

## Goal
Findings 1 and 13 of the 12/12 test: an Approvals card is one long stack where Approve, Reject and Edit are not grouped,
and the case page says "waiting for you" without an Approve button. As Marieke, I want one decision bar in the same
place everywhere, so that deciding is one glance and one click.

## Acceptance criteria
1. [x] Every Approvals card ends with one decision bar: Approve · Reject (with a note) · Edit the text (when the
   action has an edit page), aligned across a row (shared card pattern of #144/#152).
2. [x] The case page shows the same bar (one partial) for the request the case waits on.
3. [x] Approve/Reject from the case page run the same checks as Approvals (`Approvals.ApproveAsync` / `RejectAsync`,
   `MayDecide`) and come back to the case page with the outcome.
4. [x] Phone width: the bar wraps, nothing overflows; keyboard: every control reachable with a visible focus.
5. [x] Tests: a non-Admin can't decide from the case page; deciding from the case moves the case on.

## Affected code
- `Pages/Admin/_RequestCard.cshtml(.css)` (the card + bar, shared; `RequestCard` record in `Approvals.cshtml.cs`),
  `Pages/Admin/Approvals.cshtml(.cs)`, `Pages/Admin/Case.cshtml(.cs)`, `wwwroot/css/site.css` (`.decision-bar`)
- Migration: none · Security: server checks via `Approvals` (never a hidden link)

## Out of scope
- Grouping near-duplicate requests (finding 7: explained in the retest doc).

## Reviews
- reviewer 13/12 (Business): criteria met; a request of another case could be decided from this case's URL, and the
  case page didn't expire old requests: both fixed (+ test). Date format kept as on Approvals (dd/MM/yyyy).
- reviewer (Security): nothing found (Admin-only folder, antiforgery, int route redirect, Approvals checks again).
- reviewer (UX): keyboard/focus/labels fine. Left: when one bar wraps and its neighbour doesn't, their dividers don't
  line up; opening Reject needs one Tab to reach the note; small buttons are 34px (as everywhere in admin).

## Notes
- Decisions by Koze (defaults, prompt 13/12): Reject asks for its note in the bar (a small field that opens on click).
- Decision (default): the whole Approvals card is the shared partial (not only the bar), so the case shows exactly
  what Approvals shows; Reject opens its note in a native `<details>` (no JS); "Edit first" when the action has an edit page.
- Tests: `DecisionBarTests` (bar on both pages; approve on the case → back to the case, case leaves Waiting for
  Marieke; reject needs a note; another case's request refused; Approvals still works; Support can't decide);
  DocsTests card-foot now checks `_RequestCard`. Suite 725 green.

## Manual check
- Local: Approvals with 3+ cards → bars line up; Case/<id> waiting → Approve → case moves back to its department.
