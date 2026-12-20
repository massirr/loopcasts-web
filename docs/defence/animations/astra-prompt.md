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
1. `intro-1-site` (~25 s): home page, scroll, Courses, Beginner filter, a course, Pricing, the order form being
   filled in with a demo customer, the pointer on "Continue to payment".
2. `office-8x` (~60 s): the admin Office sped up 8x: "Waiting for you", the latest agent steps, the board where
   case cards move between columns (New, With a department, Working, Waiting for Marieke, Done today).
3. `intro-3-approve` (~8 s): Approvals, a request card from an agent, Marieke clicks Approve.
4. Animated diagrams in the same style: (a) four parts, one job each (13 s), (b) from "Order" to watching (12 s),
   (c) agents share a board (16 s), (d) the closing line (7 s).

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
