# Five-minute oral demo

## Before the oral

- Start the Hermes VM in Azure if demonstrating agents, n8n, chat or Mailpit; allow services time to start. Confirm the site and Office load, the profiles are awake and the webhook works. Prepare a fallback screenshot or recorded timeline if they do not.
- Sign in as Marieke in a separate tab. Do not send test login mail to Mailtrap without checking its quota. Use simulated data and Stripe test mode; do not enter real card data.
- The 13 December test found the course flow can finish without a newsletter if one was already sent that month. Do not promise a newsletter will be sent.

## Walkthrough

| Time | Show | Say |
|---|---|---|
| 0:00–0:45 | Public homepage → Courses → a course | A customer finds a course and sees its lessons, price and VAT. On live, “Claude Code for n8n builders” is course 62 and lists four lessons (checked 15 December). |
| 0:45–1:20 | Buy → order form; optionally show My courses → Your team | Explain plan, invoice details, Stripe test payment and login. The team controls are below Lessons. Point out that the Buy button can still appear for an accessible course. |
| 1:20–2:10 | Admin → Office / People | The site is the shared case board; Hermes profiles check for work and use scoped MCP tools. Point to a case's timeline. |
| 2:10–3:20 | Existing refund case and Approvals | Finance asks; Marieke approves or rejects. Show the decision and hand-off. A failed Stripe refund still needs manual follow-up. |
| 3:20–4:10 | Agent page → New task, or existing question and answer | A person can create work and answer an agent. The site can wake the appropriate agent on a subsequent inbox check. Avoid waiting for a full run if time is short. |
| 4:10–5:00 | Architecture or network slide | Explain App Service + SQLite, Hermes and n8n on the VM, Caddy for webhooks, and the difference between the current prototype and production. |

Use the 13 December retest as evidence: 7.3 minutes **after** the orchestrator's tools were repaired, not the total time from the original ticket. Full chronology: `docs/analysis/e2e-retest.md`.

## New customer and the lesson presenter

The live public path was checked on 15 December: homepage → “Claude Code for n8n builders” → four listed lessons → Buy → preselected course, €35.09 including VAT → order form. That automated check did not submit an order. Koze later reported buying a course and team licence, seeing Buy remain visible and finding the Your team card below Lessons. The code review indicates a duplicate single-course order is possible; the team controls already exist. For the presenter, sign in with an entitled account or an Admin/Content account and open `/Lesson/62/1`; access and current lesson status still need a live check. Course IDs differ between the live and local databases. The SVG presenter is shared by the lesson page; a playable preview needs a live lesson, and members need access to the course.
