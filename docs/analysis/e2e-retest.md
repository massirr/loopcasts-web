# End-to-end test 12/12 → fixes → live retest

Koze tested the live site end to end on 11-12/12/2026: the refund flow worked (10 minutes, 0 failures) and the test
found 17 problems plus one wrong line in People. This page says, per finding, what happened to it (fixed / explained /
left), where, and how it was checked. The retest on live (13/12) is at the end. Roadmap #168.

## Findings
| # | Finding (12/12) | Status | Where | How it was checked |
|---|---|---|---|---|
| 1 | Approvals: each card is one long stack, Approve / Reject / Edit not grouped | fixed | #189 | `DecisionBarTests`; screenshots before/after (desktop + phone) |
| 2 | The login mail goes to Mailtrap, not Mailpit; "Forgot password" never says whether a mail went | explained | below | by design |
| 3 | "Change it first" opens an empty reply box (T-72, a held reply) | fixed | #184, PR #185 | `TicketsTests` (both kinds); screenshot before/after |
| 4-6 | Talking to an agent: no way to give it a task, a note doesn't wake it, it can't ask a person | fixed | #197 | ADR 0010 A: **New task** on an agent's page and in the Office = a case for that department with the person as its source; **Add note** on a case = a step, and a Working case goes back to its department so the agent wakes (`AgentWakes`); `ask_question` = the case waits, the question shows in the Office and on the case with an answer box, the first answer counts and wakes the agent (`TalkToAgentsTests`); screenshots before/after |
| 7 | Near-duplicate requests in the gate (approval fatigue) | explained | below | Marieke rejects the duplicates with a note |
| 8 | The safety check holds harmless replies ("8 lessons", "/Pricing") | fixed | #187 | `WorkBoardTests` (72 sentences: live examples + reviewer's tricks), MCP test |
| 9 | False promises (T-72 "we are sending the invoice", T-75 "money is on its way") | fixed | #190 | guard: money going back needs a refund that ran on the case (`WorkBoardTests`, `HonestAgentsTests`); `resend_invoice` makes "we sent your invoice" true; rules.md "Say only what you did" |
| 10 | Agents use "Allow a promise" to ask Marieke a question (C-10) | fixed | #197 | `ask_question` for questions; rules.md: ask_marieke only for money back, a discount or a promise ("Never use ask_marieke for a question") |
| 11 | The AI agents borrow the handbook people's names; no AI label | fixed | #190 | "Support agent (AI)" everywhere (People, Office 2D/3D, timelines, replies + mail); Lotte etc. "watch" their agent; screenshots |
| 12 | Mailpit on the VM loses all mail at the nightly shutdown | fixed | #191 | on the VM: 6 mails before and after a Mailpit restart (retest below) |
| 13 | The case page says "waiting for you" but has no Approve button | fixed | #189 | `DecisionBarTests` (approve/reject on the case, Support refused); screenshots |
| 14 | A refunded order still shows Paid (T-75) | fixed | #188 | `RefundedEverywhereTests` (every page, Finance counts once); live T-75 below; screenshots before/after |
| 15 | The chat ignores approved FAQ answers ("Can I pause?" → "contact support") | fixed | #186 | eval questions 19-20; live 3/3 (below) |
| 16 | Two agent systems (C# "agents" page with owners and instructions that never reach Hermes) | fixed | #196 | ADR 0010 B: the AI agents are the Hermes profiles; Admin › Agents is "Automatic checks" (what, when, last run, cases opened; no owner, instructions or dry run), each check opens cases and never proposes (`AutomaticChecksTests`); screenshot before/after |
| 17 | The Coder check labels course questions as bug reports (T-59/64/66) | fixed | #196 | retired: it no longer reads tickets (a real bug reaches IT as a case through the Support agent); `CoderAgentTests` seeds a ticket full of bug words and gets no problem |
| – | People › Joiners and leavers: "Offboarded Marieke De Smet 09/12" while she is active | fixed | #184, PR #185 | `StaffTests` (merged twin label) |

Also found while fixing #184: the VM's n8n never had `LOOPCASTS_N8N_TRANSFER_PROJECT` or `LOOPCASTS_N8N_API_KEY`, so
an offboarding's n8n line always said "manual". The transfer project is set (13/12); the API key needs the n8n owner
in the editor (Koze, docs/n8n.md §6).

## Explained, not built
- **Finding 2 (login mail, "Forgot password"):** on purpose. The site's own login mails go to Mailtrap so they work when
  the VM is down (ADR 0009 point 5), and "Forgot password" answers the same for every address, so nobody can find out
  which e-mail addresses have an account (account enumeration).
- **Finding 7 (near-duplicates in the gate):** agents that run every minute can ask twice for nearly the same thing.
  Each request is checked on its own, so a duplicate can't do harm, but many look-alike cards tire the approver
  (approval fatigue). With more time: one waiting request per case and action (a second one becomes a note on the
  first), and a "same as …" hint on cards with the same case and type. Before the retest Marieke clears the duplicates
  herself (Reject with a note).

## Live checks
- **#186 chat FAQ** (13/12 ~07:35, VM n8n, Groq): "Can I pause?" and "Kan ik mijn abonnement pauzeren?", 3 times each
  (`ONLY=19,20 REPEAT=3 node n8n/eval/run-eval.mjs <live chat URL>`) → 6 of 6 gave the approved answer (no pausing;
  cancel a monthly plan and order again later; a yearly plan runs its year; the Pricing link). One Dutch answer said
  "annuleren" where the check expected "annuleer": the pattern was widened, the answer was right.
- **#188 T-75 refund** (13/12, Approvals › Recently decided on live, as Marieke): order #138, Yearly, €180.29,
  approved 12/12 15:13: "refunded; its access ended today. No Stripe payment (a simulated or hand-paid order)". The
  refund ran; only the pages still said Paid. Simulated, so Finance leaves it out (simulated data never reaches the books).
- **#190 on the VM** (13/12 ~08:15, after its deploy): the n8n e-mails workflow imported and published (a ticket reply
  signs with the agent's name + ", LoopCasts"); `setup.sh` re-run: all six agents "on", Support's tools include
  `resend_invoice`. The first run over ssh couldn't find `hermes` (not on the PATH of an ssh command): fixed in
  `setup.sh` (#196), nothing was paused.
- **#197 talk to agents** (13/12, after its deploy; `setup.sh` re-run: the five department agents have `ask_question`,
  the orchestrator not). As Marieke on live: **New task** to Support "How many questions in the last 7 days, and
  about what?" (C-67) at 12:42 → taken and closed with a topic summary at 12:44. **New task** to Content "Add a video
  to the course." (C-68) at 12:42 → at 12:43 the agent asked which course, title, length and chapters (Waiting for
  Marieke, answer box) → answered at 12:46 "No video this time" → taken again and closed at 12:47 with "nothing was
  added". No mail was sent (Mailtrap quota).
- **#198 Connections** (13/12 ~12:55, after its deploy; script, key in a 600 file, never printed): Admin › Connections
  as Marieke → key "Live check 13-12", scope `content` → tools/list with `Authorization: Bearer` and with
  `X-LoopCasts-Mcp-Key`: HTTP 200, the five content tools → Revoke → the next call HTTP 401 (6 s after the click, no
  restart). The live `content` Azure-setting key shows "Refused since an offboarding": Marieke's Claude Desktop needs
  a key from this page.
- **#199 department people** (13/12, locally, as Lotte (Support) before/after: before every admin page refused; after
  her agent and a Support case open, a Finance case and the Finance agent answer 404; screenshots). On live Lotte has
  no password yet: Koze sets it once (People › Lotte › setup link), then opens the Finance case C-71 and gets a 404.

## Retest on live (13/12, 13:08-13:27 Brussels time, VM on, simulated customers, no mail to Mailtrap)
| Flow | Timeline | Result |
|---|---|---|
| Chat FAQ | 13:09-13:11, the two FAQ questions 3 times each, ~21 s an answer | 6 of 6 the approved answer |
| Course | 13:09 task "lessons for the empty course 14" → 13:09:30 Content: 4 draft lessons → 13:12 the content check opens C-72 "Ready to go live?" → 13:13:30 Content puts it live and hands it to Marketing → 13:14:30 Marketing closes it | 5.5 min, no person needed. Marketing sent no second newsletter (this month's went out 10/12): its own sound choice |
| Refund (T-76) | 13:09 the ticket opens C-69 → **stuck** (below) → 13:20:35 triaged to Finance → 13:22:36 Finance asks Marieke (request 84, €18.15) → approved → 13:24 handed to Support → 13:26:40 reply stored, case closed | 7.3 min from the moment the orchestrator had its tools; the reply mail is in the VM's Mailpit |
| Task from Marieke | C-71 to Finance "nothing to do, close with: checked" 13:09 → closed 13:10:30; C-67 (#197 above) | as asked |
| Agent asks a question | C-68 (#197 above): asked 12:43, answered 12:46, closed 12:47 | the answer woke it |
| Support can't open Finance | locally as Lotte (#199 above); on live the Koze step above | her Support case opens; a Finance case and the Finance agent: 404 |
| Mail survives (#191) | `docker compose restart mailpit` on the VM: 6 messages before, 6 after, the T-76 reply the newest | kept |

**Found in the retest (#206):** the orchestrator had no tools on live. An MCP call timed out at 07:52 while the site
was slow (a deploy); from then on Hermes ran it without the site's tools ("Tool 'my_work' does not exist"), and the
site counted each run as woken, so C-69 waited. Nobody saw it for 5 hours, because the department agents worked: the
re-run of `setup.sh` at 08:08 had re-added Support's server by chance. Fixed by hand at 13:19 (`heal.sh`: the server out of the
orchestrator's config for two ticks and back), then for good in #206: a wake without a call since is tried again
after 5 minutes, and the VM re-adds the tools itself first (hermes/README.md "How it runs").
