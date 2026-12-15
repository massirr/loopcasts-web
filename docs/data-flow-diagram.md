# LoopCasts: data flow diagram

This is a **Level 1 logical DFD** of the website's case workflow, scoped to a customer request, agent case work, a decision request and a reply. It is not a map of Azure servers. The website is the system boundary: customers, Marieke and the separate Hermes agent system are external entities for this diagram. Other website functions, including checkout, Stripe refunds, email transport and chat, are outside this diagram's scope.

![Level 1 data flow diagram for customer requests, Hermes case work, Marieke's decision and a reply.](design/case-data-flow.svg)

**How to read it:** a customer ticket enters process 1. The website creates a case, process 2 routes and updates it with agent input, and process 3 sends an approval request to Marieke and records her decision. Process 4 records and sends the reply. The case store represents relevant records in the website's database; it is not a separate database. These are possible data movements, not a promise that every case needs all four processes or that a reply is always sent.

An arrow describes the data crossing a boundary. For example, “case details” is data the website returns to an agent, while “case update” is data an agent submits. The actual work can involve several calls, and other application rules are simplified here. Marieke may also create tasks and answer questions; those flows are omitted to keep this diagram focused.

## Try drawing your own

1. Pick a boundary: the website case workflow, the full LoopCasts system, or just checkout. Write it above the drawing.
2. Draw external entities as rectangles, actions that transform data as rounded rectangles, and stores as two horizontal lines.
3. Draw one-way arrows labelled with the **data** that moves: “ticket”, “case details” or “decision”, rather than “uses” or “then”.
4. Check every arrow touches a process: no direct entity-to-entity, entity-to-store, or store-to-store flow. Each process needs meaningful inputs and outputs.
5. Compare your diagram with the code and ask: what did I leave outside the boundary? If a flow does not happen for every case, avoid presenting the DFD as a sequence.

The notation and level distinction follow [GeeksforGeeks: What is a Data Flow Diagram?](https://www.geeksforgeeks.org/software-engineering/what-is-dfddata-flow-diagram/). A full-system context diagram would show LoopCasts as **one process** with only its external entities and flows; this diagram instead decomposes one subsystem.
