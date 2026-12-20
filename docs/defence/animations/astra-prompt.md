# Prompt for GPT-6 Astra: LoopCasts product video

Paste everything below the line into GPT-6 Astra. Attach as images: 3–4 screenshots of the live site (home, Pricing,
My courses, Admin › Office) and a still from each animated diagram (`out/scene-1.mp4` … `scene-5.mp4`).

---

You are my creative director and video planner. Help me make a 45–60 second product video for LinkedIn about my
school project, LoopCasts. Do not invent facts, features, numbers, customers or quotes: use only the facts below.
If something is missing, ask me instead of guessing.

## What LoopCasts is (facts you may use)
- A school prototype (course Automation Tools) for a fictional company, LoopCasts BV in Ghent, which sells video
  courses about automation. Slogan: "Learn automation. Stop doing boring work."
- Before: an order came in by e-mail, someone typed it into Excel, the invoice was made by hand and coloured green
  when paid, then someone made the customer's account.
- Now, from "Order" to watching, no person is needed: choose a plan, order form (VAT worked out, EU VAT number
  checked), pay with Stripe (test mode), the site marks it paid (invoice, access and login in one step), n8n sends
  the invoice mail with a "choose your password" link, the customer watches in "My courses".
- Six AI agents (orchestrator, support, finance, content, marketing, IT) do the daily work. They never talk to each
  other: they share one work board of cases on the website, and they can only use the site's own tools.
- One human, Marieke (fictional owner), only says yes or no to money and promises: refunds, discounts.
- In a live test on 12 December 2026, one refund took 10 minutes from request to closed case, with one human click.
- Built with ASP.NET Core and EF Core on Azure, n8n for mails, chat and reminders, AI agents on an Azure VM.
- Core message: "AI does the work. Code keeps the rules. A human keeps the money."

## Look and feel
- Neo-brutalist, like my presentation: thick black borders (#16191e), hard offset shadows, flat pastel blocks on a
  light dotted paper background (#f4f4f2). Colours: green #a9d3a0 (code), apricot #ecaa4f (n8n / money moments),
  blue #b0c9e2 (outside services), rose #d983ae (AI agents), coral #e28568 (accents). Font: Manrope (bold, tight).
- Calm, clear, a bit playful. No stock-photo offices, no glowing robot faces, no sci-fi holograms, no realistic
  people: Marieke appears only as a name tag or a simple flat avatar, never as a photoreal person.
- Square 1:1 (1080 x 1080) for the LinkedIn feed, readable with the sound off (big on-screen text).

## What I already have (use these, do not re-generate them)
1. Five animated diagram clips, 1080 x 1080, in the style above: (1) four parts, one job each (12 s),
   (2) from "Order" to watching (12 s), (3) agents share a board (16 s), (4) one refund in 10 minutes (14 s),
   (5) end line "AI does the work…" (7 s). I can trim them.
2. Screen recordings of the live site I can make: ordering a course, the "My courses" page, the admin Office with
   the work board, a case timeline, the Approvals page with Approve / Reject.

## What I need from you
1. Three short concepts (one line each) and your pick, with why.
2. For your pick, a shot list as a table: shot number, seconds, what we see, on-screen text (max 8 words), source
   (my diagram clip + time range, my screen recording, or a new AI-generated shot).
3. A voice-over script that fits the timing (calm, plain English, max 130 words), plus a version without voice-over
   where the on-screen text carries the story.
4. For every new AI-generated shot only: a ready-to-paste prompt for a separate video generation model (subject,
   camera, motion, lighting, style matching the colours above, duration, 1:1, and a negative prompt), short shots of
   3–5 seconds. Keep these to bridges and openers (for example the "before" chaos of e-mail, Excel and paper
   invoices turning into the clean flow), never to fake product screens.
5. Music direction (mood, tempo) and where the beat should land on cuts.
6. A checklist of what I must check before posting: every claim matches the facts above, no real company names or
   faces, captions readable on a phone.
