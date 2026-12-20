# Intro video: the live site, the board at work, Marieke approving

The plan: `record-tour.js` drives a clean browser through the live site and records it (no shaky hands, same speed
every take, a visible pointer). A privacy mask hides personal data on screen. You add the speed-up, captions and
music afterwards. GPT-6 Astra plans the edit (`astra-prompt.md`); it does not record or render video.

```
1 site walk (~25 s)  →  2 the board, agents working (8 min, shown 8x faster)  →  3 Marieke approves  →  diagrams
```

## 1. What must never be on screen
| Never show | Why | How it's handled |
|---|---|---|
| Admin › Connections, MCP keys, `.env`, Azure portal, terminal | keys and settings | the script never opens them; record nothing else |
| Customers, Orders, Invoices, Audit log | names, e-mails, IPs | the script never opens them |
| any real e-mail address (also yours, the test account) | personal data | the mask turns it into `customer@example.com` |
| "Signed in as …", the account chip | your login | blurred by the mask |
| Stripe dashboard, Mailpit, n8n editor | payments, mails, secrets | not part of the tour |
| your browser (tabs, bookmarks, other accounts) | private | the script uses its own empty browser |

The mask only changes what the camera sees, never the data. Still watch the result frame by frame (step 6).

## 2. Set up once (on your Mac)
```bash
cd docs/defence/animations
npm init -y && npm i playwright && npx playwright install chromium
brew install ffmpeg            # for the speed-up and the final file
```

## 3. Make the agents work (just before recording)
1. Check that the agents run: Admin › Office, each agent shows a recent check-in (Hermes on the VM).
2. Admin › Simulation → **A customer wants a refund**. It creates a fictional customer and a refund case, no real
   person. The flow took about 7 minutes in the 13/12 test: triage, the finance agent asks Marieke, then support.
3. Start the recording within a minute (step 4).

## 4. Record
Type the password so it isn't saved in your shell history, and use a demo admin login, not your own if you can:
```bash
export ADMIN_EMAIL='marieke@…'
read -s ADMIN_PASSWORD && export ADMIN_PASSWORD

OFFICE_SECONDS=480 APPROVE=1 node record-tour.js
```
- Part 1 walks home, courses, a Beginner course, pricing and fills the order form with "Alex Demo /
  alex@example.com". It does **not** send the order (no junk orders on live).
- Part 2 films the Office for 8 minutes: "Waiting for you", the latest steps, then the board refreshing itself.
- Part 3 opens Approvals and clicks **Approve** on the first card (leave out `APPROVE=1` for a hover only).
- Want the support agent's reply and the case going to Done on film too? A minute after part 3:
  `PARTS=2 OFFICE_SECONDS=180 node record-tour.js` (another board shot).
- Try first on your laptop: `BASE_URL=http://localhost:5180` (Simulation works locally too, without agents).
- Square 1080 x 1080 by default (fits the diagrams). For a 16:9 version: `SIZE=1920x1080`.

Afterwards: Admin › Simulation → **Remove simulated data**.

## 5. Edit: speed up the board, add the diagrams, one file
```bash
cd out
ffmpeg -i intro-2-office.webm -filter:v "setpts=PTS/8" -an office-8x.mp4      # 8 minutes → 1 minute
ffmpeg -i intro-1-site.webm -i office-8x.mp4 -i intro-3-approve.webm -i loopcasts-diagrams.mp4 \
  -filter_complex "[0:v]scale=1080:1080,fps=30,setsar=1[a];[1:v]scale=1080:1080,fps=30,setsar=1[b];\
[2:v]scale=1080:1080,fps=30,setsar=1[c];[3:v]scale=1080:1080,fps=30,setsar=1[d];[a][b][c][d]concat=n=4:v=1[v]" \
  -map "[v]" -c:v libx264 -pix_fmt yuv420p -crf 18 -movflags +faststart loopcasts-intro.mp4
```
### A short, separate admin video (about 35 s)
Dashboard → Simulation started (Busy, 5 min) → the Office board, 8× faster → Marieke approves → back to the board: the
case leaves "Waiting for Marieke" (`AFTER_SECONDS`, default 20; on live the agents then carry on to Done).
`out/intro-2-admin.mp4` is a version made on a local copy (no agents there, so the board moves less). For the live
version, with the agents working:
```bash
PARTS=4,2,3 OFFICE_SECONDS=120 AFTER_SECONDS=40 REFUND=1 APPROVE=1 node record-tour.js
cd out && mv intro-2-office-*.webm intro-2-office.webm
ffmpeg -i intro-4-admin-start.webm -i intro-2-office.webm -i intro-3-approve.webm -filter_complex \
  "[0:v]setpts=PTS/1.25,fps=30,scale=1080:1080[a];[1:v]trim=start=1,setpts=(PTS-STARTPTS)/8,fps=30,scale=1080:1080[b];\
[2:v]setpts=(PTS-STARTPTS)/1.5,fps=30,scale=1080:1080[c];[a][b][c]concat=n=3:v=1:a=0[v]" \
  -map "[v]" -c:v libx264 -pix_fmt yuv420p -crf 18 -movflags +faststart intro-2-admin.mp4
```
Is Approvals still empty after 2 minutes? The finance agent hasn't asked yet: run `PARTS=3 APPROVE=1` a bit later.

Then captions and music in CapCut, iMovie or Clipchamp, following Astra's plan. LinkedIn: MP4, under 10 minutes,
1:1 or 16:9; burn the captions in (most people watch without sound).

## 6. Check before you post
- Step through the board and the "Latest steps" frame by frame: no real name, no real e-mail, no key.
- Every caption is true (compare with the facts in `astra-prompt.md`), and "fictional company, school project" is
  said once.
- Nothing from Connections, the Audit log, Stripe or Mailpit.

## 7. The finished LinkedIn video (about 1:43), made in code
Everything in one file: the live site → the four diagram animations → the admin demo (the arm carries the refund from
Triage to Done) → the live-test card → the end line. Sharp: Chrome's own screen capture at 2x, cropped to fill the frame.
```bash
cd edit
node record-site.js                                   # live site, public pages, the order is never sent
# a local copy, started with throwaway agent keys (Mcp__Clients__agent_*__Key) so agents.js can call the real MCP tools
ADMIN_EMAIL=… ADMIN_PASSWORD=… node record-admin.js   # Simulation → board (triage, Finance asks) → Approve → board (Support closes)
MUSIC=~/Downloads/track.m4a node compose.js           # → out/loopcasts-linkedin.mp4 (leave MUSIC out for a silent one)
```
The admin part is a local copy with a made-up customer; a badge says so on screen. Only the "Live test, 12 December"
card states the live result.
