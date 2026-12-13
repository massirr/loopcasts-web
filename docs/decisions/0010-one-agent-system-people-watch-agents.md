# 0010: One agent system; people talk to agents through cases and watch their own department's agent

Date: 13/12/2026 · Status: accepted (Koze approved decisions A-D in the brief of 13/12) · Issues: #190, #196, #197, #199
Amends [ADR 0008](0008-agents-act-marieke-approves-refunds-and-promises.md): it said "every employee except Marieke is
an AI agent". The agents keep acting and Marieke keeps the gate, but the agents stop borrowing the people's names.

## Context
The live test of 12/12 found:
- two agent systems: the C# "agents" in the site, with owners, instructions and "may propose", and the Hermes AI agents
  that really do the work;
- agents that used the handbook people's names ("Lotte") without saying they are an AI, and promised what no tool did;
- no way to give an agent a task or answer its question, other than misusing "Allow a promise" (C-10).

## Options
| Option | Notes |
|---|---|
| Keep both systems, explain the difference | two places to look; settings that change nothing (instructions never reach Hermes) |
| **One AI system (Hermes) + plain automatic checks; all talk through cases** | one timeline per piece of work; every rule stays in the site |
| A chat window per agent | talk outside the cases: no timeline, no server checks per step |

## Decision
- **A. Talking to agents goes through cases.**
  - "New task": a department and a text become a case, with the person as its source.
  - A note on an open case wakes its agent.
  - `ask_question(case, question)` waits for Marieke or a person of the case's department, with a text answer
    under "Waiting for you". The first answer counts, becomes a timeline step and wakes the agent.
  - `ask_marieke` / `case.promise` stay for refunds, discounts or credits, and promises.
  - Who talks to whom:
    - Marieke ↔ any agent;
    - a department person ↔ their own department's agent;
    - customers → tickets and the chat → the orchestrator;
    - agent ↔ agent only through hand-offs.
- **B. One agent system.**
  - The AI agents are the Hermes profiles.
  - The C# "agents" become **automatic checks**: what each checks, when, its last run and the cases it opened.
  - There are no instructions, owners, "may propose" or dry run, and nothing proposes outside the gate.
- **C. A person per department watches its agent.**
  - The agents have their own names with an AI label ("Support agent (AI)").
  - The handbook people keep their logins: Lotte Support, Pieter Content, Yasmine Marketing, Tom IT. Marieke covers
    Finance.
  - A department person may:
    - see their department's cases and its agent's page;
    - give it a task, add notes and answer its questions;
    - pause and resume it.
  - They may not:
    - decide the gate;
    - change an agent's instructions, tools or keys;
    - see another department's cases.
  - The server checks "Admin or that department" for every case and agent (the rule of `Approvals.MayDecide`), never
    only a hidden link.
- **D. Adding a department is a code change (a PR), never a form.**
  - It needs its tools (`Api/McpScopes.cs`), rules (`hermes/agents/<dept>.md`), a key, and a Hermes profile
    (`setup.sh`).
  - The website never gets access to the VM.
  - People adds a person only to an existing department.

## Consequences
- Customers always see when an AI answered (EU AI Act transparency). An agent states only what a tool did on the case.
- One place to look: the case timeline. The automatic checks open cases; they never decide.
- A department person can watch and steer their agent without Admin rights; Marieke stays the only one who decides
  money and promises.
- A new department takes a developer (tools, rules, key, profile). That is on purpose: the site never drives the VM.

## Built
- C (names, AI label, "Say only what you did"): #190.
- B (automatic checks): #196. Admin › Agents is titled "Automatic checks" (the address `/Admin/Agents` stayed); the
  Coder check no longer reads tickets for bug words (it labelled course questions as bugs, T-59/64/66). Instructions
  live in the code only; an old override in `AgentSetting.Instructions` is no longer read.
- A (talking through cases): #197. New task (agent page, Office), Add note (wakes the agent), `ask_question` with an
  answer box (case page, Office "Waiting for you"; the first answer counts). #198 (ADR 0011): MCP keys made on a page.
- C (department people): #199. Lotte, Pieter, Yasmine and Tom open their own agent and its cases ("Your agent" in
  their menu): task, note, answer, pause/resume. Another department's case or agent is "not found" on every handler;
  the gate (Approvals) and Office, People, Connections stay Marieke's.
- D (a department is a PR): #199. `hermes/README.md` "Add a department"; `setup.sh` makes one profile per
  `hermes/agents/*.md`; `DepartmentPeopleTests.Departments_AreNamedAlikeInRolesAgentsToolsAndHermes` keeps roles, agents, tools and files in step.
