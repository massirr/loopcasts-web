# Intro video (LinkedIn): the live site, the board at work, Marieke approving

The scripts in `edit/` drive a clean browser (no shaky hands, same speed every take, a visible pointer), capture it
sharp with Chrome's own screen capture at 2x, and join everything in code: the live site and a question to the chat
assistant → the four diagram animations → the admin part, one continuous take (Simulation → board → "Waiting for you"
→ Approve → board, the arm carrying the refund to Done) → the live-test card → the end line. State and decisions:
`next-steps.md`.

## 1. What must never be on screen
| Never show | Why | How it's handled |
|---|---|---|
| Admin › Connections, MCP keys, `.env`, Azure portal, terminal | keys and settings | the scripts never open them |
| Customers, Orders, Invoices, Audit log | names, e-mails, IPs | the scripts never open them |
| any real e-mail address (also yours, the test account) | personal data | `record-admin.js` masks it as `admin@example.com` |
| "Signed in as …", the account chip | your login | blurred, and the header stays out of the crop |
| Stripe dashboard, Mailpit, n8n editor | payments, mails, secrets | not part of the video |
| your browser (tabs, bookmarks, other accounts) | private | the scripts use their own empty browser |

The mask only changes what the camera sees, never the data. Still watch the result frame by frame (step 3).

## 2. Make it
```bash
cd edit
npm install --prefix . --no-save --no-package-lock playwright && npx --prefix . playwright install chromium   # once
node record-site.js                                   # live site (hermes-vm on, for the chat); the order is never sent
export ADMIN_EMAIL=…; read -s ADMIN_PASSWORD && export ADMIN_PASSWORD   # never in a file or the chat
LIVE=1 node record-admin.js                           # the real agents on live, 10–25 min (without LIVE: a local copy
                                                      # with throwaway Mcp__Clients__agent_*__Key, agents.js plays them)
node record-admin.js recut                            # cut the last take again after changing ARM / WAIT
MUSIC=clips/music-bed.wav OUT=clips/loopcasts-linkedin-music.mp4 node compose.js   # LIVE=1 for a live admin take;
                                                      # no OUT: out/loopcasts-linkedin.mp4, no MUSIC: silent
node cover.js clips/frames/<a board frame>.jpg        # → out/loopcasts-linkedin-cover.png
```
Afterwards on live: Admin › Simulation › Remove simulated data. A local take gets the badge "Demo data: a local copy, a
made-up customer"; the "Live test, 12 December" card states the measured live result. The captions for LinkedIn are
`out/loopcasts-linkedin.srt`: retime them when a part changes length.

## 3. Check before you post
- Step through the board and the "Latest steps" frame by frame: no real name, no real e-mail, no key.
- The chat answer on screen is the real assistant's (`record-site.js` stops when it says "isn't available").
- Every caption is true, and "fictional company, school project" is said once.
- Nothing from Connections, the Audit log, Stripe or Mailpit.
