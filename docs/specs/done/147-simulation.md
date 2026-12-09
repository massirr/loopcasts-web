# Admin can run a simulation of visitors and customers  (#147)
Status: done · Area: admin · Tests: unit

## Goal
In a demo, Koze has to click everything himself to make the agents and the Office move. An Admin-only Simulation
plays visitors and customers at a chosen pace for a set time, so the board fills and the agents react on their own;
afterwards one click removes everything it made.
As a LoopCasts admin giving a demo, I want an Admin-only Simulation that behaves like real visitors at a chosen pace,
so that the agents and the Office react on their own without me clicking everything.

## Acceptance criteria
1. [x] Given Simulation is on, then at the chosen pace it creates new customers buying a plan (test payment), returning
   members, contact tickets (some angry) and logins.
2. [x] Every record it makes is marked simulated; one click removes all of them (and only them).
3. [x] Simulated people never get real mail (Mailpit only, never the live mail service), never take a number from the
   real invoice sequence, and never show as Stripe mismatches in Admin › Finance.
4. [x] Off by default; it stops by itself after the chosen time (F1 CPU quota).
5. [x] Only an Admin can switch it on (page and handler); on live only when an Admin does; every start, stop and
   clean-up is audited.
6. [x] Tests cover each rule.

## Affected code
- New `Services/Simulation.cs` (BackgroundService, singleton) + `Pages/Admin/Simulation` (Admin only, nav Overview)
- The mark = the address `@simulated.invalid` + invoices `SIM-<year>-0001` (`PaymentService`); `Simulation.Real` in
  `Finance.cs`, `Dashboard.cs`, `Pages/Admin/Invoices`; mail guard in `LoginEmailSender`; `Input.IsEmail` and
  `ConfirmEmailChange` refuse the domain; `CustomerServiceAgent` skips the AI polish for it
- Migration: none (ADR 0007)
- Security: Admin-only page + handlers; prices from `Plans`; no real mail

## Out of scope
- Simulating Stripe itself; load testing.

## Reviews
- Reviewer (Business): all six criteria met. Fixed: Remove during a busy step (one gate, `StopAndRemoveAsync`, test
  with a held n8n call), the domain refused by every form (`Input.IsEmail`) and the e-mail change, Start stops when its
  audit fails. Left: a restart ends a run without a `simulation.stopped` line (ADR 0007).
- Reviewer (Security): Admin-only page and handlers, prices and plans from the server, no secrets or personal data, no
  simulated address reaches Mailtrap or Stripe. Left: n8n mail safety rests on n8n using Mailpit only (ADR 0007
  consequence; a code guard on the site's SMTP would also stop the Mailpit mails on live).
- Reviewer (UX): follows loopcasts-ui. Fixed: a failed Remove shows a message, the Remove message says it stopped the
  run. Left: no auto-refresh while running (watch Office; a refresh would move focus).

## Notes
- Decisions (by default, Koze to confirm): ADR 0007 (in-app, marked by address and `SIM-` prefix, no migration; money
  views real only, activity shows it; max 30 min, in memory). Paces Calm 60 s / Lively 20 s / Busy 8 s; mix 35 % new
  order, 15 % returning, 30 % ticket (a third angry), 20 % login (= the `last_login` claim); 1 in 10 orders unpaid.
  Simulated tickets get no AI polish. Remove keeps the agent runs and audit lines.
- Tests: `SimulationTests` (domain, Mailpit rule, SIM sequence, money views + no mismatch, start/next/auto-end, steps
  make only marked data with `Plans` prices, Remove only simulated, Remove waits for a busy step, page audits, Admin
  only), `LoginEmailSenderTests` (Mailpit yes, live service never tried), `CheckoutPagesTests` (Order refuses it).
  Locally with Playwright: Busy 5 min, stopped by itself, Remove left real counts unchanged, Finance no SIM, Mailpit
  got the invoice mails via n8n, 360/720 px fit.

## Manual check
- `http://localhost:5180/Admin/Simulation` → pace + 10 min → Start → Office fills, agents run, Mailpit only;
  Finance shows no mismatch; Remove simulated data → all gone, real data untouched; after 10 min it stops by itself.
