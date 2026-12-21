# LinkedIn video: where it stands, limits, next steps (handover for a local session)

For a Claude session on Koze's laptop, with access to the agents' VM (Azure CLI). Read this, then `intro-guide.md` §2.
Everything is on branch `koze/clever-keller-h7m6le` (pushed, no PR: Koze asked for no more PRs).

## What exists now

| File | What |
|---|---|
| `out/loopcasts-linkedin.mp4` | **The video, v4** (2:04, 1080 x 1080, 30 fps), silent copy. With music: `edit/clips/loopcasts-linkedin-music.mp4` (ignored, sent to Koze), the lengthened track `edit/clips/music-bed.wav`. |
| `out/loopcasts-linkedin-cover.png` | Cover / thumbnail for LinkedIn (v4: `edit/cover.js`, title above the board, nothing on it) |
| `out/loopcasts-linkedin.srt` | Captions file for LinkedIn (English, timed to v4, with a line for the chat) |
| `out/scene-1..4.mp4`, `out/loopcasts-diagrams.mp4` | The four diagram animations (from `diagrams.html`, `render.js`) |
| `edit/record-site.js` | Records the live site (public pages, order never sent) and a real question to the chat assistant (needs hermes-vm on) → `edit/clips/s1-site.mp4` |
| `edit/record-admin.js` | Records the admin part as **one continuous take** in one frame → `edit/clips/a-admin.mp4`: local (scripted agents) or `LIVE=1` (the real Hermes agents). `recut` cuts the last take again (`ARM`, `WAIT` at the top) |
| `edit/agents.js` | Scripted agents: call the site's real MCP tools with local throwaway keys |
| `edit/capture.js` | Sharp capture (Chrome screencast at 2x, `--force-device-scale-factor=2`), smooth pointer, eased scroll |
| `edit/compose.js` | Joins everything with crossfades, badge on the admin part (`LIVE=1`: "Live site · the real AI agents · sped up"), optional `MUSIC=` and `OUT=` → `out/loopcasts-linkedin.mp4` |

v3, in order: live site 27 s → scene 2 "From Order to watching" → scene 1 "Four parts" → scene 3 "Agents share a board"
→ admin demo 32 s (Simulation click → board: triage, Finance asks Marieke → Approve → board: Finance → Support → Done,
the robot arm carries every move) → "Live test · 12 December: about 10 minutes, one human click" → scene 4 end line.

## How we got here (decisions)
1. Animated the deck's diagrams (`diagrams.html`): fixed arrow directions, removed the refund-timeline scene, fixed the
   missing orange dot on the first trip, shorter pauses between scenes. Koze did not want cards to shake: the live
   page vibrates the phone instead (Android only; never in an MP4).
2. Recorder for the intro (`record-tour.js`, removed 21/12: superseded by `edit/`) with a privacy mask (e-mails → customer@example.com, account chip
   blurred, never Connections, Customers or Audit log).
3. GPT-6 Astra plans, it does not render (its prompt `astra-prompt.md` was removed 21/12). ChatGPT made a 56 s plan and an edit; problems: blurry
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
- Square 1080 x 1080: black bars on a phone. 2:04 is long for LinkedIn.
- Music: the track from ChatGPT's version. Its spectrum shows pure synthetic tones, clicks and digital silence: made in
  code (most likely ChatGPT's sandbox), not a library recording, so kept (21/12).
- Board crop: a strip of "Latest steps" text shows above the board; the badge covers part of it.
- Agent lights ("checking in") are kept in memory: after a site restart (F1 unloads when idle) every row says
  "not since the site started" until each agent calls again (about a minute).
- Live costs: F1 has 60 CPU-minutes a day; a Simulation runs 30 minutes at most.

## Next: the same video with the real agents (record on live)
v4 (21/12, Koze: ready to post): the site walk on live with a **real** chat answer on the home page ("We're a team of 5.
Which plan fits us?"), the admin part as one continuous local take with the arm at 60 fps (GPU flags in `capture.js`;
before: 2–11 fps), the v3 music lengthened by one loop (56 s), the order form filled with "John Doe / john.doe@example.com" (Koze),
the `.srt` retimed, a new cover. Done; the live site and hermes-vm are stopped (`docs/handover.md`).

**Chat bug on live (21/12, not fixed):** a course question ("Which course should I start with?") gets "the assistant
isn't available": the `courses` tool returns all 57 courses (11 KB), so one answer needs ~2 300 + ~5 800 tokens, over
Groq's free 8 000 tokens/minute (n8n execution log: 429 `rate_limit_exceeded`). Plans questions fit. Fix in its own
issue: a smaller courses answer (filter by level/search, fewer fields) or a model/plan with a higher limit.

Optional, the admin part with the real Hermes agents instead of the local copy:
1. Start the VM (`az vm start -g RG-HERMES -n hermes-vm`), then Admin › Office on live: every row shows a recent
   check-in, and the Triage cell does not say "N more" (cards there are oldest first: the new case could hide).
2. `LIVE=1 node record-admin.js` (10–25 min; it waits for a new
   "Refund an order" request, up to 12 min, then for the ticket under "Done today", up to 10 min), then
   `LIVE=1 OUT=../out/loopcasts-linkedin-live.mp4 node compose.js`. Commands: `intro-guide.md` §2.
3. Retime `out/loopcasts-linkedin.srt` to the new cut.
4. Credentials: `export ADMIN_EMAIL=…; read -s ADMIN_PASSWORD && export ADMIN_PASSWORD`. Never in a file, a commit
   or the chat. Use a demo admin, not a personal login, if possible.
5. Privacy on live: the mask turns every e-mail address into admin@example.com (also the approver under "Recently
   decided" and in the feed) and keeps the header with the account name out of the frame; still watch the result
   frame by frame.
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
