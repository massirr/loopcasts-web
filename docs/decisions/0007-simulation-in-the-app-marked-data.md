# 0007: The simulation runs in the app; what it makes is marked by its address and invoice number

Date: 09/12/2026 · Status: accepted (by default, Koze to confirm) · Issues: #147

## Context
In a demo the agents and Admin › Office only move when someone clicks. Koze wants an Admin-only simulation that plays
customers (orders with a test payment, returning members, contact tickets, some angry, logins) at a chosen pace for
a set time, and removes everything in one click. It runs on the live site too (when an Admin starts it), which has
real books (invoices, VAT, the accountant's CSV), a real invoice number sequence, Stripe reconciliation and a mail
sandbox with 50 mails a month (Mailtrap). F1 has 60 CPU minutes a day.

## Options
| Option | Marks the data | Cost | Notes |
|---|---|---|---|
| n8n workflow that calls the site | n/a | free | creates real orders through public pages: no mark, no clean-up, no tests (ADR 0001: data = code) |
| A `Simulated` column on every table | explicit flag | a migration on ~6 tables | every query must remember it; more code than the rule needs |
| **In-app runner; simulated people use one reserved address domain, their invoices one number prefix** | `@simulated.invalid`, `SIM-2026-0001` | no migration | one rule (`Simulation.IsSimulated`, `Simulation.Real`), visible in every list |

## Decision
1. **A background service in the app** (`Services/Simulation.cs`), started and stopped on Admin › Simulation (Admin
   only). It goes through the site's own services (the mock payment of `/Pay` = `PaymentService.MarkPaidAsync`,
   `Tickets.OpenAsync`, the agents' `TicketNew` event), so the board and the agents react as they do for real people.
   It is **off by default**, lives in memory (a restart stops it) and **stops by itself** after the chosen time
   (max 30 minutes). Start, stop and clean-up are audited. A simulated "login" stores the `last_login` claim, like a
   staff login does (customers have no other trace of a login).
2. **The mark is the address**: every simulated person has an address at `simulated.invalid` (a reserved top-level
   domain that can never be delivered). Their **invoices get their own sequence** (`SIM-<year>-0001`), never a number
   from the real one. The Order page refuses that domain, so a real customer can never end up outside the books.
3. **Money stays real**: Finance (income, VAT, week summary, accountant CSV), the Dashboard income and members tiles,
   the MCP `income_summary` and the Invoices page totals leave simulated data out (`Simulation.Real`). A simulated
   payment has no Stripe session, so it never becomes a Stripe mismatch. Activity (orders, tickets, Office, agents)
   does show it: that is what a demo wants to see.
4. **Mail and AI**: the site's own SMTP (Mailtrap on live) never sends to a simulated address unless it is the local
   Mailpit. n8n sends through Mailpit only (`docs/n8n.md`). The Customer service agent drafts a simulated ticket
   without the optional AI polish (no paid call for a made-up question).
5. **Remove** deletes every simulated order, invoice, account, ticket, login and the proposals about them, in one
   transaction (the simulation never subscribes anyone to the newsletter). The audit log keeps its lines (append-only).

## Consequences
- No migration; a new kind of simulated record must use the address or the `SIM-` prefix. No form accepts the
  domain (`Input.IsEmail`, the e-mail change), so only the simulation can make such a record.
- The n8n mails of simulated customers (invoice, set password, ticket reply) are safe because n8n sends through
  Mailpit only: if n8n ever gets a real mail service, it must skip `simulated.invalid` first. When n8n is off, a paid
  step waits for the notifier's timeout (waiting, not CPU).
- A restart (deploy, F1 recycle) ends a run without a `simulation.stopped` line; the data stays until Remove.
- The address shows in every list (Orders, Customers, Tickets), so nobody mistakes a simulated customer for a real one.
