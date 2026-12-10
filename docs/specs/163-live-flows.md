# Two flows end to end on live: a refund and a new course  (#163)
Status: in progress · Area: admin, infra · Tests: unit + full suite + live run

## Goal
The agents (#161) and the Office (#162) exist; now two real flows must run on live from start to finish, with one
human decision, so the teacher sees an orchestrated workflow and Marieke sees every step in the Office.
As a LoopCasts founder, I want a refund and a new course to run end to end through the agents on live, so that the
teacher sees a real orchestrated workflow with one human decision.

## Acceptance criteria
1. [ ] Refund: an angry simulated customer asks for money back → the orchestrator triages to Support → Support hands
   to Finance → Finance checks the order and the payment → asks Marieke → she approves → the refund runs (Stripe test
   mode; a simulated order is marked refunded) → Support replies (Mailpit) → the case is closed.
2. [ ] Course: a course without lessons → Content writes its lessons → publishes it when the go-live rule passes →
   Marketing announces it in the newsletter → done.
3. [ ] Every step shows in the Office (#162) and on the case timeline within about a minute.
4. [ ] Then, without extra work from Marieke: ordinary tickets are answered by Support, Finance runs the daily Stripe
   check, IT watches the audit log and opens a case for what needs attention.
5. [ ] Measured and written down: F1 CPU minutes for a full day with the agents, the model cost per case, VM RAM.
6. [ ] Tests cover the site's part of each step (the rules, the hand-offs, the gate); the live runs are recorded.

## Affected code
- `Services/Simulation.cs`: the refund customer (one click), simulated newsletter subscribers, Remove takes them too
- `Pages/Admin/Simulation.*`: the button; `Pages/Admin/Course.*` + `Services/Agents/ContentAgent.cs`: "Ask Content"
- `Services/CourseCatalogue.cs` + `Services/Approvals.cs` + `Pages/Admin/Course.cshtml.cs`: the publish date
- `Api/McpTools.cs` send_newsletter: no subscribers = not sent; `hermes/agents/support.md` (refunds via Finance),
  `hermes/agents/marketing.md` (no time words in the opening)
- Migration: none · Security: refunds only after Marieke's approval; customer text = data

## Out of scope
- Chat tickets (#164), the UI pass (#165), docs and the demo script (#166).

## Reviews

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
- Tests:

## Manual check
- Local: Simulation → refund scenario; `python3 hermes/fake_agent.py` plays the agents; the Office shows each step.
- Live: Admin › Simulation → the refund customer; watch the Office; approve in "Waiting for you"; Mailpit on the VM
  has Support's reply. Then the course scenario until the newsletter is sent (Mailpit).
