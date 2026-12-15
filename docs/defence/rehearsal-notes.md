# Oral rehearsal: your answers and refinements

These are short prompts for speaking in your own words, not a script to memorise. They reflect our rehearsal; see the linked project documents for details and limits.

| Topic | What you said, in short | Stronger or more precise answer |
|---|---|---|
| The project | LoopCasts sells automation courses; manual onboarding, access and administration caused errors. | Explain the company briefly, then your solution: the website handles core business rules, n8n handles notifications and chat, Hermes works cases, and Marieke supervises sensitive decisions. VAT depends on the customer's location and a valid check. |
| Refund | The orchestrator routes the request to Finance, which asks Marieke. | A ticket creates a case; the orchestrator routes it; Finance checks the order and requests a refund; Marieke approves or rejects in the site. The site runs the action and Support can reply. A failed Stripe refund can still appear Refunded and needs manual follow-up. |
| Agent wake-up | `inbox.sh` checks whether each agent has work. | The Hermes gateway schedules each profile's check; the script calls the website's inbox endpoint using its key. The site decides whether to wake the model. The agent then calls its permitted MCP tools directly over HTTPS. |
| Why a script? | Calling the model constantly would cost more. | The script avoids a model call when there is no new work; checks still use network and server resources. |
| MCP tool and scope | Each agent has a key and tools. | A tool is an operation such as `my_work`; a scope defines which operations a client may use. A key identifies the scope; the site also checks the action's business rules. A stolen key could still be misused within its permissions. |
| Human approval | The code requires Marieke to approve money actions. | Permission to request a refund is not permission to execute it. The site applies the gate and records the result; Support can prepare the subsequent reply. |
| n8n outage | The core business continues and invoices remain in accounts. | Core orders and account records are in the website; n8n email notifications, reminders and chat are unavailable while n8n is down. Stripe and the separate login-mail service remain external dependencies. |
| Payment webhook | Stripe notifies the site when checkout completes. | The site checks the session with Stripe, including payment status, order, amount and currency. A repeated notification for an already-paid order normally avoids a second invoice and invoice email: idempotency. |
| Database | SQLite is in App Service storage; EF connects models and data. | The live SQLite file is documented at `/home/data/loopcasts.db`. EF Core maps entities and lets C# query and save them; migrations describe schema changes. EF Core is not the database. |
| Production | Use real email, measure traffic, scale and monitor agents. | Also use production payments and video, paid hosting, tested backups, monitoring and reliable refund handling. App Service already load-balances; before multiple instances, revisit the file database and in-memory coordination. Kubernetes is optional. |
| DFD vs architecture | A DFD shows data moving; architecture shows the connected tools. | The DFD shows processes, stores, external entities and labelled data flows within a chosen boundary. The Azure architecture shows deployed components and connections. A DFD does not by itself specify the sequence of every event. |
| Prompt injection | The code requires approval for a refund. | Customer text is untrusted; prompts guide the model, scopes limit tools, and the site's code requires Marieke's approval for the refund. These layers reduce risk; they do not make all prompt injection impossible. |
| VM stopped | Agents, n8n and its mail stop; the site and separate login mail continue. | Hermes, n8n, chatbot and Mailpit depend on the VM. The separate App Service can serve pages and stored invoices; Mailtrap captures login mail in a sandbox, and payments still depend on Stripe. |
| Lesson presenter | It is currently a placeholder. | The presenter is an animated SVG with simulated playback, chapters and sometimes lesson text; it does not stream an actual AI-generated video. Do not call the lesson text timed subtitles. |
| Customer walkthrough | I bought a course and a team licence, but Buy still appeared; I found the team controls after looking. | The catalogue and pricing do not reflect existing access, and duplicate single-course orders appear possible. The existing Your team card is below the Lessons list; the buyer has one of five seats. These are demo limitations, not fixes already made. |
| Cost and savings | The old manual process took time and the prototype has running costs. | The handbook-based example estimates about 13–14 hours/week of old manual work under stated assumptions; actual time saved and net euro savings are unknown. The old €9/month hosting included mail and domain. |
| Next improvements | Add real video, improve agents and test more. | Prioritise real content and playback; end-to-end and failure tests, including failed Stripe refunds; then add agent tools or instructions only for demonstrated needs while retaining the gate. |

## Short opening

“LoopCasts is a fictional company selling automation courses. Its old processes relied on manual onboarding, invoicing and access management, which caused delays and errors. I rebuilt the website to handle orders, payments, invoices and accounts. n8n runs workflows such as notifications and chat. Hermes agents work cases through the site, and Marieke can follow their work and approve sensitive actions.”

## Continue practising

Open the [five-minute demo script](../demo-script.md) and practise clicking through it. You reported completing the customer purchases and finding team management; the lesson presenter and live-agent flow should be rechecked before the oral. Use an existing case timeline if a live agent run takes too long.
