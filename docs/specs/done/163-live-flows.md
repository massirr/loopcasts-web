# Two flows end to end on live: a refund and a new course  (#163)
Status: done · Area: admin, infra · Tests: unit + full suite + live run

## Goal
The agents (#161) and the Office (#162) exist; now two real flows must run on live from start to finish, with one
human decision, so the teacher sees an orchestrated workflow and Marieke sees every step in the Office.
As a LoopCasts founder, I want a refund and a new course to run end to end through the agents on live, so that the
teacher sees a real orchestrated workflow with one human decision.

## Acceptance criteria
1. [x] Refund: an angry simulated customer asks for money back → the orchestrator triages to Support → Support hands
   to Finance → Finance checks the order and the payment → asks Marieke → she approves → the refund runs (Stripe test
   mode; a simulated order is marked refunded) → Support replies (Mailpit) → the case is closed.
2. [x] Course: a course without lessons → Content writes its lessons → publishes it when the go-live rule passes →
   Marketing announces it in the newsletter → done.
3. [x] Every step shows in the Office (#162) and on the case timeline within about a minute.
4. [x] Then, without extra work from Marieke: ordinary tickets are answered by Support, Finance runs the daily Stripe
   check, IT watches the audit log and opens a case for what needs attention.
5. [x] Measured and written down: F1 CPU minutes for a full day with the agents, the model cost per case, VM RAM.
6. [x] Tests cover the site's part of each step (the rules, the hand-offs, the gate); the live runs are recorded.

## Affected code
- `Services/Simulation.cs`: the refund customer (one click), simulated newsletter subscribers, Remove takes them too
- `Pages/Admin/Simulation.*`: the button; `Pages/Admin/Course.*` + `Services/Agents/ContentAgent.cs`: "Ask Content"
- `Services/CourseCatalogue.cs` + `Services/Approvals.cs` + `Pages/Admin/Course.cshtml.cs`: the publish date
- `Api/McpTools.cs` send_newsletter: no subscribers = not sent; `hermes/agents/support.md` (refunds via Finance),
  `hermes/agents/marketing.md` (no time words in the opening)
- After the live run (#177, #178): `Services/Cases.cs` (`NeedsMarieke`: "n8n" is our topic, not an amount),
  `Services/Agents/Agent.cs` (`OpenNoteCaseAsync`), `Services/Agents/SecurityAgent.cs` (daily `security.check` case
  for IT; a #141 merge into a login settles an older offboarding)
- Migration: none · Security: refunds only after Marieke's approval; customer text = data

## Out of scope
- Chat tickets (#164), the UI pass (#165), docs and the demo script (#166).

## Reviews
- PR #176 (reviewer agent), all blocking findings fixed:
  - Reviewer (Business): the criteria are met by code and tests for the site's part. The live runs (1-5) are manual. Left: finding 3 (guard or document the Mailpit assumption), finding 2 (catch `DbUpdateException`), finding 7 (spec housekeeping). → all three done (D6, the catch, this spec).
  - Reviewer (Security): no secrets, prices or ownership are trusted from the browser, and the new handlers are authorized. Refunds still go only through Marieke's gate. Left: none.
  - Reviewer (UX): Content staff see an unreachable Case link and Office hint (finding 1). The refund button has no error path (finding 5). Left: copy tweak in finding 8. → all fixed.
- PR #177 (reviewer agent):
  - Reviewer (Business): the criterion 4 case is met. The daily repeat of persistent findings is accepted noise unless it is deduped. Left: finding 2.
  - Reviewer (Security): the stripping opens an unheld link bypass, and the case text holds no customer data. Left: none once finding 1 is fixed. → fixed ("n8n" becomes "x", so `n8n.com` stays a link).
  - Reviewer (UX): not applicable, since there are no page changes.
  - Left: a finding that stays true opens a new IT case each day (dedupe on the text if it gets noisy); "n8n.cloud"/".app" are not in the link list.
- PR #178: one-line fix found on live, test first; no reviewer run (trivial).

## Notes
- Decisions by default (Koze to confirm):
  - D1 The refund starts with one click (Admin › Simulation, "A customer wants a refund"): a made-up customer orders
    the monthly plan, pays with the test payment and asks for the money back. The rest is the agents'.
  - D2 A refund always goes through Finance (it checks the order and payment, then asks Marieke). Support hands a
    refund to Finance; after her decision Finance hands back to Support, who tells the customer and closes.
  - D3 A simulated order has no Stripe payment: the approved refund is marked (access ends today), nothing goes back
    at Stripe. A real Stripe test payment is refunded in test mode (unchanged).
  - D4 The course starts with Marieke's choice: "Ask Content to write the lessons" on a course without lessons opens
    its outline case now (the agent's own order stays live courses first, five a day).
  - D5 Bug: a course published through the site never got a publish date, so the newsletter never saw it. The step to
    live now sets it to today (both ways: the course page and the publish action).
  - D6 Live has no subscribers: half the simulated new customers also subscribe (confirmed at once, they can't click
    a mail). Their newsletter lands in the VM's Mailpit; Remove deletes them. send_newsletter refuses when nobody is
    subscribed, instead of saying it sent. Safe only while n8n's SMTP is Mailpit (local and the VM, docs/n8n.md);
    a `.invalid` address can never reach a person. Until Remove they also count in the newsletter numbers.
- Live runs (10/12/2026, UTC, real Hermes agents on claude-haiku-5-5):
  - Refund C-7 (T-36): created 17:48:40, triaged to Finance 17:48:54, Finance asked Marieke 17:50:59 (order 94,
    €35.09), approved 17:51:33 (marked refunded, access ended), Finance → Support 17:52:58, Lotte replied and closed
    17:54:57. 6 min 17 s; the reply is in the VM's Mailpit. The orchestrator sends a refund to Finance straight away (D2).
  - Course 62 "Claude Code for n8n builders": Ask Content (C-8) 17:56:11, outline 17:58, publish case C-14 18:00:47,
    published + to Marketing 18:01:58, opening held 18:03:58 ("This month", "n8n": fixed in #177), approved 18:07:15,
    3 mails in Mailpit 18:07:26, closed 18:07:58.
  - Criterion 3: a step is in the Office as soon as it is stored; an agent picks up its case within 1–2 minutes
    (each checks every minute, a run takes about a minute).
  - Criterion 4: Support answered ordinary simulated tickets (T-38, T-39, T-41 in Mailpit); Finance's daily Stripe
    check ran (nothing to do); IT's daily check case C-16 was taken and closed by Tom's agent within a minute.
    It also showed a false High (an offboarded twin merged into the admin login, #141): fixed in #178, gone on live.
- Measured (criterion 5):
  - F1 CPU: 19.0 CPU-min in the 24 h up to 10/12 18:00 UTC (both flows, a 5-minute simulation, two deploys) of 60;
    at rest with 6 agents checking every minute about 0.65 CPU-min an hour (~16 a day). No need to slow the check down.
  - Model cost per case (Haiku 5.5, $0.10/$0.50 per million tokens in/out, from Hermes' usage records): refund
    4 runs, 135,621 in + 3,557 out = $0.015; course 4 runs, 199,561 in + 4,771 out = $0.022. ~38K input tokens a run
    (the SOUL and tools); an empty inbox check costs nothing (the script answers, no model call).
  - VM: 1.3 GB of 7.9 GB used; the Hermes gateway ~600 MB, n8n ~520 MB.
- Tests: `LiveFlowsTests` (publish date both ways + newsletter, the refund customer, simulated subscribers and
  Remove, Ask Content once), `WorkBoardTests` (send_newsletter with nobody subscribed; the gate with n8n, its
  domains and `n8n5`), `SecurityAgentTests` (the daily check case once a day; a merged twin's offboarding). 645 green.

## Manual check
- Local: Simulation → refund scenario; `python3 hermes/fake_agent.py` plays the agents; the Office shows each step.
- Live: Admin › Simulation → the refund customer; watch the Office; approve in "Waiting for you"; Mailpit on the VM
  has Support's reply. Then the course scenario until the newsletter is sent (Mailpit).
