# Finance agent: weekly summary and mismatch fixes for Marieke  (#99)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Marieke reads one summary on Monday instead of checking Stripe and the invoices herself. The agent explains every
reconciliation mismatch in plain words and proposes the fix where the site has one; she approves.
As Marieke, I want a finance agent that sends me a weekly summary and explains every reconciliation mismatch, so that
I read one message on Monday instead of checking Stripe and the invoices myself.

## Acceptance criteria
1. [x] On Monday 08:00 (Brussels; the first run after a week ended, so a sleeping site sends it when it wakes) the
   Finance agent writes a summary of last week: income incl./excl. VAT, VAT due, refunds, new and ended customers,
   compared with the week before and the same week a year earlier (old site's invoices included). Same numbers as
   Admin › Finance (#97).
2. [x] The summary is a report (no approval): shown on Admin › Finance (computed live, same rows) and in the agent's
   run, and mailed to Finance via n8n when n8n is set up. Text = template + optional polish.
3. [x] For each mismatch: a likely cause in plain words. Where the site has a fix, a proposal (Finance approves), e.g.
   a paid Stripe payment without an invoice whose order is still unpaid → "mark order X paid" (the normal
   invoice + account rules run). No fix = the explanation only. Never a refund or a money move.
4. [x] Unusual things are highlighted: more refunds than usual, a payment from a country outside our list, invoices
   with a VAT number that wasn't verified.
5. [x] Visible in Admin › Agents (owner Marieke, Dry run) and the 3D office (Finance room).
6. [x] Tests: week numbers (incl. a year earlier), causes per mismatch kind, the one fix proposal and its re-check,
   highlights, nothing proposed twice.

## Affected code
- New `Services/Agents/FinanceAgent.cs`; `Services/Finance.cs` (`WeekAsync`, `Sum`, `WeekRows`/`Lines`, `Highlights`,
  `CauseAsync`, `StripeProblemAsync`; `Mismatch.StripeId`); `Pages/Admin/Finance.cshtml` ("Last week" table)
- `Services/Approvals.cs` (`order.markpaid`; After = `PaymentService.MarkPaidAsync`)
- `Services/Agents/Agent.cs` (`AgentContext.ReportAsync`/`ReportedAsync`, `AskedAsync` moved from ContentAgent),
  `AgentRunner.All`; `Services/N8nNotifier.cs` (`agent.report`) + `n8n/workflows/loopcasts-emails.json`. No migration.
- Security: reads + proposes only (ADR 0006); amounts, invoice/order numbers and counts only, no customer names in logs

## Out of scope
- Credit notes (not modelled), refunds, changing Stripe; a Finance agent answering questions.

## Reviews
- Blocking (small), fixed: approving `order.markpaid` refused a refunded payment only by chance → `StripeProblemAsync`
  refuses it (test); a failed `MarkPaidAsync` after approval → audit `proposal.failed`.
- Should fix, fixed: a refused proposal says why in the mail line; the agent only proposes what the check accepts (no
  daily `proposal.refused`).
- Reviewer (Business): criteria 1-6 met after the fixes. Left: daily run with a once-per-week mail; the page computes
  the week live; invoice dates are UTC while refunds/orders use Brussels (as the months, #97).
- Reviewer (Security): no secrets or personal data in logs, audit or mail; authorization and re-check fine.
  Left: `ReportAsync` has no allowlist (recipients = Admin + the agent's department, access on).
- Reviewer (UX): table and highlights accessible. Left: the approval card has no link to the order (the edit link is
  written for tickets); an old n8n workflow drops `agent.report` (documented).

## Notes
- Decisions by Koze (02/12/2026, #103/#99): agents in the app as code, draft only, a human approves, templates +
  optional AI text.
- Autonomous decisions: daily 08:00 run (mismatch fixes quickly), the summary mailed once per week (audit
  `agent.report`), to Admin + Finance (Marieke is Admin); "same week a year earlier" = 52 weeks back (a Monday too);
  refund spike = 2+ and over twice the 12-week average; country `XX` ("Other country") or unknown = outside our list;
  the polish only rewrites the opening sentence, never numbers.
- Tests: `FinanceTests.Week_LastWeekAndAYearEarlier`, `Highlights_UnusualThings`; `FinanceAgentTests`
  (`Run_ExplainsProposesAndMailsOnce`, `Approve_MarksPaid_ChecksAgain` incl. amount + refund, `DryRun_ProposesAndMailsNothing`);
  `OfficeTests` (finance room). Full suite 447 green.

## Manual check
- `http://localhost:5180/Admin/Agents` as Marieke → Finance agent → Dry run → its log lists the summary and what it
  would propose → Run now → Admin › Finance shows this week's summary; a payment without invoice → proposal in
  Approvals → Approve → the order is paid, invoice made, mismatch gone.
- Done 02/12 locally: Admin › Finance "Last week" (23/11 to 29/11/2026) renders, no sideways scroll at 360px; dry run
  log shows the week; the scheduled run mailed via n8n; `agent.report` branch tested into Mailpit. No local Stripe
  key, so the mark-paid path is covered by the tests only.
