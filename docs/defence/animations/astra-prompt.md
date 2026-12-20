# Prompt for GPT-6 Astra: plan the LoopCasts intro video

GPT-6 Astra plans and reviews; it does not record or render video. Record the clips first (`intro-guide.md`), then
paste everything below the line into Astra and attach a few stills: the site walk, the board, the Approvals card and
one frame of each diagram scene.

---

You are my video editor and director. I recorded the clips below for a 45–60 second intro video for LinkedIn about my
school project, LoopCasts. Plan the edit. Do not invent facts, features, numbers, customers or quotes: use only the
facts below. If something is missing, ask me instead of guessing.

## Facts you may use
- A school prototype (course Automation Tools) for a fictional company, LoopCasts BV in Ghent, which sells video
  courses about automation. Slogan: "Learn automation. Stop doing boring work."
- Before: an order came in by e-mail, someone typed it into Excel, made the invoice by hand, then the account.
- Now, from "Order" to watching, no person is needed: plan, order form (VAT worked out, EU VAT number checked),
  Stripe payment (test mode), invoice + access + login in one step, invoice mail by n8n, "My courses".
- Six AI agents (orchestrator, support, finance, content, marketing, IT) do the daily work on one shared work board;
  they never talk to each other and can only use the site's own tools.
- One human, Marieke (fictional owner), says yes or no to money and promises (refunds, discounts).
- A refund in the live test went from request to closed case in about 10 minutes, with one human click.
- Built with ASP.NET Core on Azure, n8n, and AI agents on an Azure VM.
- Closing line: "AI does the work. Code keeps the rules. A human keeps the money."

## My clips (1080 x 1080, 30 fps, no sound)
1. `intro-1-site.mp4` (28 s): home page, scroll, Courses, Beginner filter, a course and its lessons, Pricing, the
   order form filled in with a demo customer ("Alex Demo"), the pointer on "Continue to payment" (not sent).
   The chat bubble (n8n) is visible bottom right.
2. `intro-2-admin.mp4` (37 s, already sped up): the admin Dashboard, the Simulation page starting fictional
   customers, the Office board 8x faster (columns New, With a department, Working, Waiting for Marieke, Done today),
   Approvals with a refund request from the finance agent, Marieke clicks Approve, then back to the board: case C-5
   leaves "Waiting for Marieke" and goes back to Finance ("With a department").
   Note: this clip was made on a local copy of the site, without the AI agents running, so do not caption it as
   "agents working live". "The board after Marieke's yes" is true.
3. `loopcasts-diagrams.mp4` (43 s), or the scenes one by one: `scene-1.mp4` four parts, one job each (12.4 s),
   `scene-2.mp4` from "Order" to watching (10.6 s), `scene-3.mp4` agents share a board (13.8 s),
   `scene-4.mp4` the closing line (5.8 s).

## Style
Neo-brutalist like my diagrams: thick black borders, hard shadows, pastel blocks (green #a9d3a0, apricot #ecaa4f,
blue #b0c9e2, rose #d983ae, coral #e28568) on light dotted paper (#f4f4f2), font Manrope. Calm, clear, a bit playful.

## What I need from you
1. Your edit as a table: order, clip + in/out time, speed, zoom/pan (which part of the screen to zoom into, e.g. a
   case card moving or the Approve button), transition, on-screen caption (max 7 words). Total 45–60 s.
   Suggest where to use a diagram scene to explain what the screen shows, and what to cut from my clips.
2. Caption style: position, size, when each appears and disappears, readable on a phone without sound.
3. An optional voice-over (max 110 words) that fits the timing.
4. Music: mood, tempo, where the beat lands on cuts.
5. A cover frame and a 1-line hook for the first 2 seconds.
6. A privacy and truth checklist for me: no real names, e-mails or keys on screen, every caption matches the facts,
   "fictional company, school project" said once.
