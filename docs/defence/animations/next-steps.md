# LinkedIn video: where it stands, limits, next steps (handover for a local session)

For a Claude session on Koze's laptop, with access to the agents' VM (Azure CLI). Read this, then `intro-guide.md` §7.
Everything is on branch `koze/clever-keller-h7m6le` (pushed, no PR: Koze asked for no more PRs).

## What exists now

| File | What |
|---|---|
| `out/loopcasts-linkedin.mp4` | **The video, v3** (1:43, 1080 x 1080, 30 fps), silent copy. The version with music was sent to Koze, not committed (music licence unknown). |
| `out/loopcasts-linkedin-cover.png` | Cover / thumbnail for LinkedIn |
| `out/loopcasts-linkedin.srt` | Captions file for LinkedIn (English, timed to v3) |
| `out/scene-1..4.mp4`, `out/loopcasts-diagrams.mp4` | The four diagram animations (from `diagrams.html`, `render.js`) |
| `out/intro-1-site.mp4`, `out/intro-2-admin.mp4` | Older, softer clips (Playwright video, `record-tour.js`): superseded by v3 |
| `edit/record-site.js` | Records the live site (public pages, order never sent) → `edit/clips/s1-site.mp4` |
| `edit/record-admin.js` | Records the admin demo on a **local** copy → `edit/clips/a1..a4-*.mp4` |
| `edit/agents.js` | Scripted agents: call the site's real MCP tools with local throwaway keys |
| `edit/capture.js` | Sharp capture (Chrome screencast at 2x, `--force-device-scale-factor=2`), smooth pointer, eased scroll |
| `edit/compose.js` | Joins everything with crossfades, badge on the demo part, optional `MUSIC=` → `out/loopcasts-linkedin.mp4` |
| `astra-prompt.md` | The prompt given to ChatGPT (GPT-6 Astra) for the edit plan; its 56 s plan was used for v2 |

v3, in order: live site 27 s → scene 2 "From Order to watching" → scene 1 "Four parts" → scene 3 "Agents share a board"
→ admin demo 32 s (Simulation click → board: triage, Finance asks Marieke → Approve → board: Finance → Support → Done,
the robot arm carries every move) → "Live test · 12 December: about 10 minutes, one human click" → scene 4 end line.

## How we got here (decisions)
1. Animated the deck's diagrams (`diagrams.html`): fixed arrow directions, removed the refund-timeline scene, fixed the
   missing orange dot on the first trip, shorter pauses between scenes. Koze did not want cards to shake: the live
   page vibrates the phone instead (Android only; never in an MP4).
2. Recorder for the intro (`record-tour.js`) with a privacy mask (e-mails → customer@example.com, account chip
   blurred, never Connections, Customers or Audit log).
3. GPT-6 Astra plans, it does not render: `astra-prompt.md`. ChatGPT made a 56 s plan and an edit; problems: blurry
   (it had 512 px copies) and the approval card said "Allow a promise", not "Refund".
4. v2: rebuilt in code from sharp stills. Koze's verdict: wanted LoopCasts first (no refund hook), all videos joined,
   the original diagram animations, full-screen shots, smoother motion, a better click pointer, the arm visibly working.
5. v3 (now): Koze's definition of done, all met on the local demo: (1) all videos combined, (2) full screen,
   smooth motion, (3) the orange pointer moves well (the old one jumped on a click: CSS `scale` scaled its translate),
   (4) the arm is seen working.

## Limitations (say them honestly)
- **The admin part is a local copy**, not the live site, with a made-up customer, and the agents in it are
  `agents.js`, not the Hermes agents on the VM. It calls the same MCP tools as Hermes (so board, arm, timeline and
  gate behave identically), but the decisions are scripted. A badge says "Demo data: a local copy, a made-up customer".
- The only live claim is the card "Live test · 12 December: about 10 minutes, one human click" (from the deck,
  `loopcasts-final-deck.html`, slide "One refund: 10 minutes").
- Square 1080 x 1080: black bars on a phone. 1:43 is long for LinkedIn.
- Music: the track from ChatGPT's version, licence unknown; check before posting, or pick a licensed one.
- Board crop: a strip of "Latest steps" text shows above the board; the badge covers part of it.
- Agent lights ("checking in") are kept in memory: after a site restart (F1 unloads when idle) every row says
  "not since the site started" until each agent calls again (about a minute).
- Live costs: F1 has 60 CPU-minutes a day; a Simulation runs 30 minutes at most.

## Next: the same video with the real agents (recommended: record on live)
The agents on the VM only work against the live site, so record there; no tunnel needed.
1. Check the agents: start the VM if needed (`az vm start -g <group> -n <vm>`), check Hermes runs (`az vm run-command
   invoke …` or SSH), then Admin › Office on live: every row shows a recent check-in.
2. Add a **live mode** to `record-admin.js` (`LIVE=1`): no `agents.js` calls and no check-ins. After "A customer
   wants a refund", stay on the Office and let a second, uncaptured page poll Admin › Approvals every 10 s until a
   "Refund an order" card appears (time-out about 12 min); approve it on camera; then stay on the board until the
   case shows in "Done today" (poll its case page; time-out about 10 min). Keep `crops` as now.
3. In `compose.js`, live waits are long: speed the board clips 8–10x, or cut idle stretches (no arm movement).
4. Credentials: `export ADMIN_EMAIL=…; read -s ADMIN_PASSWORD && export ADMIN_PASSWORD`. Never in a file, a commit
   or the chat. Use a demo admin, not a personal login, if possible.
5. Privacy on live: real data may show (Marieke's e-mail, real customers). Keep the mask; watch the result frame by
   frame; drop the "Demo data" badge for live clips and replace it with nothing (or "Live site").
6. Afterwards: Admin › Simulation › **Remove simulated data**.

Alternative (only if live is impossible): a reverse SSH tunnel so the VM's Hermes calls a local site
(`ssh -R 5180:localhost:5180 <vm>`), with Hermes' base URL and keys switched to local ones, then switched back. More
moving parts; the board looks the same as the live recording.

## Improvements (pick what fits the time)
- A 4:5 vertical version (1080 x 1350) for phones: same clips, crops 4:5, diagrams centred on paper.
- A ~60 s cut: drop scene 1 (−12 s), speed the site walk 1.6x.
- Burn short captions into the site and admin parts (the `.srt` covers LinkedIn's own captions meanwhile).
- Tighter board crop (no feed text above), badge bottom-right.

## Rules that still apply
No secrets anywhere (`CLAUDE.md` hard rules); never commit `edit/clips/` (raw takes, ignored), `*.db`, or the
throwaway agent keys; security-check before every commit; no new PR without Koze asking.
