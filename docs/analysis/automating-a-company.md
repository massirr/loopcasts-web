# Automating a company: reusable checklist

1. **Map the work.** List triggers, actors, inputs, outputs, systems and exceptions. Establish who owns each process and what happens when it fails. LoopCasts: customer order, support question, refund, course publication and newsletter.
2. **Choose the mechanism by risk.** Deterministic code enforces payment, identity, authorization and data rules; no-code workflows send notifications or connect systems; an LLM agent interprets unstructured cases within scoped tools; a human approves consequential exceptions. LoopCasts uses C# rules, n8n workflows, Hermes profiles and Marieke's gate.
3. **Design the hand-offs.** Give work an ID, state, owner, durable history, explicit transitions and retry/idempotency rules. Record what actually happened. LoopCasts uses cases, department hand-offs, an approval inbox and audit records.
4. **Protect boundaries.** Use least-privilege keys, secret storage, input validation, rate limits, human approval where appropriate and auditable actions. Treat customer instructions as untrusted; test prompt injection and failed external calls.
5. **Plan operations.** Select hosting and database, backups and recovery, uptime targets, monitoring, alerts and support ownership. Understand single points of failure. Validate deployment and rollback.
6. **Estimate cost.** Measure baseline usage, estimate volume and growth, then price compute, database, network, messaging, AI, observability and labour. Record assumptions and run a low/high scenario. See `docs/defence-costs.md`.
7. **Test with people.** Test normal paths, exceptions, security and accessibility, then run end-to-end trials with representative users. Track false positives, time saved, error rates and approvals waiting too long. Maintain a manual fallback.
8. **Improve gradually.** Start with a low-risk process, observe it, and expand only when outcomes support it. Maintain documented limitations and assign owners to outstanding risks.
