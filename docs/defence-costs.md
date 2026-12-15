# Costs: measured prototype and production planning

## Before and after: what can we say about savings?

The original LoopCasts handbook (chapters 2, 3 and 6) records a **€9/month shared-hosting package** including domain, mailboxes and one MySQL database. The new prototype's full actual operating cost is not known: the VM is shared, its Azure bill has not been allocated, and AI subscriptions and other services must be included. Therefore **a net monthly euro saving cannot be calculated from the available evidence**. The old and new hosting packages are not equivalent, and the prototype still lacks production email and real video delivery.

The handbook does provide an illustrative baseline for manual work:

| Work before automation | Handbook figures | Illustrative old workload |
|---|---|---|
| Entering orders | About 35 orders/week; 5 minutes when complete, 15 minutes when missing information; about one-third missing | 35 × ((2/3 × 5) + (1/3 × 15)) ≈ **4.9 hours/week** |
| Preparing invoices | 30–35 invoices/week, about 8 minutes each | **4.0–4.7 hours/week** |
| Creating customer accounts | About 5 minutes per account | **About 2.9 hours/week** under the illustrative assumption that all 35 orders need exactly one new account |
| Password resets | 15–20 requests/week, about 5 minutes each | **1.25–1.67 hours/week** |

These independent estimates total about **13.0–14.1 hours/week of old manual effort** under the stated assumptions. They are **not measured time saved**: order and invoice volumes may not refer to the same set of transactions, not every order creates a new account, some team orders need more accounts, and the new process still has exceptions, oversight and mail limitations. Measure before-and-after work on a representative set of cases to calculate realised savings.

For illustration only, at an assumed fully loaded labour cost of **€30/hour**, removing all of that modelled work would be approximately **€391–€423/week gross capacity value**. This assumes every modelled minute is eliminated, which has not been demonstrated; it is not a payroll saving, a staff-reduction estimate or a net profit figure. Net savings require measured hours actually avoided × the relevant labour cost, minus new recurring operating costs and ongoing human work. One-off development and migration costs should be reported separately.

Do not count the handbook's **210 monthly subscriber invoices** as fully automated savings: automatic recurring billing is not implemented. Likewise, the handbook's video-production and publishing work is not equivalent to the prototype's animated placeholder. The old shared hosting cost and other real-world expenses cannot be assumed eliminated.

## Recorded prototype measurements

These are historical project measurements, not an invoice or a current provider quote. Source: `docs/specs/done/163-live-flows.md`; retest timings: `docs/analysis/e2e-retest.md`.

| Item | Evidence | What it means |
|---|---|---|
| Website | F1 used 19 of 60 CPU-minutes over 24 hours on 10 December | Sample usage, not a capacity or availability guarantee. |
| Agent refund | 135,621 input and 3,557 output tokens; reported $0.015 for four runs | Historical estimate using the recorded rates, not a measured invoice or today's API price. |
| Agent course | 199,561 input and 4,771 output tokens; reported $0.022 for four runs | Same caveat. Hermes used a subscription login, so usage-derived estimates are not necessarily billed per case. |
| VM | 1.3 of 7.9 GB memory used in the sample | Shared VM: actual compute, storage and network costs must come from Azure Cost Management. |
| Chat | Groq free usage was used for the demo | Quotas and commercial terms change; verify the account and current pricing. |
| Login email | Mailtrap sandbox; finite quota | Sandbox, not a production delivery service. |
| Workflow email | Mailpit on VM | Captured test mail, not delivery to real customers. |

An empty inbox check does not invoke the language model; it still consumes network and server resources. The project once estimated a roughly $60/month 24-hour VM using US list prices. Do not present that as Belgium pricing or an actual charge.

## A realistic production budget

Estimate these using Belgium Central, expected traffic and uptime, active instance count, storage, email volume and actual model usage. No total is asserted until these inputs are known.

| Cost driver | Production direction | What to price or measure |
|---|---|---|
| Website | Paid App Service, multiple instances if availability and traffic justify them | Plan SKU × instance-hours, monitoring, bandwidth. App Service already has platform load balancing; autoscaling depends on tier. |
| Data | Managed relational database such as Azure SQL or PostgreSQL; backups and restore tests | Compute, storage, backups, redundancy, migration work. Do not scale multiple app instances around the current file database without redesign. |
| Mail | Transactional email provider, domain verification, SPF/DKIM and delivery monitoring | Messages per month, domain, bounce handling and support. Configure both login and workflow mail paths. |
| Agents and workflows | Always-available VM or managed container hosting, with backups, monitoring and recovery | Compute, disks, uptime, licensing and operational time; current single VM is a failure point. |
| AI | API account with usage limits and privacy terms | Input/output tokens, chat volume, retries, model selection; verify real provider prices. |
| Payments and content | Stripe live account, real video hosting and delivery | Payment fees, video storage, streaming bandwidth, CDN and content production. |
| Operations | Logs, alerts, security, backups, domains and support | Retention, recovery objectives, labour, compliance and testing. |

Docker packages software. Azure Container Registry stores container images; it does not run them or distribute traffic. Azure Container Apps or AKS can run containers; Kubernetes adds orchestration and operational complexity and is not required for this small site. Choose it only if workload and team requirements justify it.

Sources: [App Service scaling](https://learn.microsoft.com/en-us/azure/app-service/manage-automatic-scaling), [App Service reliability and load balancing](https://learn.microsoft.com/en-us/azure/app-service/how-to-zone-redundancy), [Azure pricing calculator](https://azure.microsoft.com/en-us/pricing/calculator/).
