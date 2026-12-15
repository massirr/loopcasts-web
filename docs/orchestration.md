# LoopCasts orchestration: oral defence

## The system

![LoopCasts architecture: customer and Marieke interact with the website; Hermes agents call its inbox and MCP tools; the site connects to SQLite, Stripe and n8n through Caddy; n8n connects to Mailpit and Groq.](design/orchestration-diagram.png)

Arrows show who initiates a request, not the only direction data travels. Login mail uses the site's SMTP settings and the Mailtrap sandbox, independently of VM mail. Caddy is for inbound n8n webhooks; Hermes calls the App Service directly.

## One refund

1. A ticket or simulation opens a case. Marieke can also create a task.
2. Each profile's Hermes gateway checks its inbox every minute using `hermes/inbox.sh`. The site decides whether there is new work; only a wake starts the model.
3. The orchestrator triages the case to Finance. Finance takes it, checks the order and proposes a refund.
4. The website checks the scoped MCP key, the allowed action, case and business rules. Money and promises wait for Marieke. She approves or rejects on the case or Approvals page.
5. After approval, the site records the result; the case can be handed to Support, which replies and closes it. Each hand-off and decision is visible on the timeline.

The recorded 13 December live retest took **7.3 minutes from triage after repairing the orchestrator's tools**, excluding the earlier wait. The original 12 December test took 10 minutes. A failed Stripe refund can still appear as Refunded in the site and requires manual follow-up; this is a known limitation.

## Models, safety and recovery

- The six recorded Hermes profiles use Haiku: orchestrator triages; Support, Finance, Content, Marketing and IT work their departments' cases. The chat workflow uses the configured Groq model (`openai/gpt-oss-120b` in the checked-in workflow). Check actual live configuration before claiming an exact version.
- Prompts guide behaviour; the site enforces its implemented permissions, limits and approval checks. Customer text is untrusted. Human approval and audit reduce risk; they do not prove every output is safe.
- If a wake produces no subsequent MCP call for five minutes, the site can request a retry; the profile attempts to re-add its tools before the next run. See `hermes/README.md` and `docs/specs/done/206-wake-again.md` for limits.
- The VM must be running for Hermes, n8n, chat and Mailpit. The website and its separate login-mail service can remain available while it is off.
