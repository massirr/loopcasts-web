# Step texts read as structured blocks, Copy buttons get room  (#215)
Status: done · Area: ui · Tests: full suite

## Goal
On the live site the work board's texts are one block each: a hand-off, an agent's three questions, a long request.
Marieke has to read every word to see where a case went or what she is asked. After this, a step text shows its
structure (move, points, short paragraphs, reference), and the Connections key panel no longer glues its Copy buttons
to the inputs.
As Marieke or a department person, I want readable step texts, so that I see at a glance what an agent asks.

## Acceptance criteria
1. [x] A hand-off ("New → Content: …") shows the move on its own line; a closing "Ticket T-79, from the form." is a
   quiet reference line.
2. [x] Inline points "(1) … (2) …" (a run 1, 2, 3; "(id 4)" in a sentence is no list) become a numbered list; lines
   starting with "- " a bullet list; long texts short paragraphs, split only at sentence ends.
3. [x] Used on the step lists (Agent page), the case timeline, the agent's question and the request card (Approvals,
   case page). Every piece stays HTML-encoded.
4. [x] Timeline: the step kind as a small tag, each step's words in a box; a person's step stands out.
5. [x] On a phone (360px) a step list is a stack of blocks, no sideways scroll; at 1300px a table.
6. [x] Admin › Connections: each Copy button has room under its input; the value groups are clearly apart.
7. [x] Unit tests for the parser and a test on the real app (list + encoding).

## Affected code
- `Services/StepText.cs` (new): pure parser, text in → move, blocks (paragraph / list), reference out
- `Pages/Shared/_StepText.cshtml` (new): renders it; Razor encodes every piece (no `Html.Raw`)
- `Pages/Admin/_StepList.cshtml`, `Case.cshtml` (+ `.css`), `_RequestCard.cshtml`, `Connections.cshtml`
- `wwwroot/css/site.css`: `.step-text`, `.table-steps` (phone layout), `.field-action`, `.key-once`
- Migration: none. Security: no new input; output still encoded (test with a `<script>` text).

## Out of scope
- The Office's "Latest steps" feed (`office.js`, built in the browser; it already shows short texts).
- Changing what the agents write (their prompts live on the VM).

## Reviews
- Reviewer (business): criteria 1-7 met. Fixed: a lead line above bullets stayed one flat paragraph (now runs of
  bullet/numbered lines, every other line on its own); a last point with two questions was cut. Left: "e.g. Foo" can
  start a new paragraph in a text over 220 characters (no words lost).
- Reviewer (security): output encoded (no `Html.Raw`, test with `<script>` and `<b>`), bounded regexes on 2000-char
  texts, no new input. Left: none.
- Reviewer (UX): fixed spacing off the 4px scale, an empty box for an empty text, a bold timestamp; table roles kept
  for screen readers when the phone layout stacks the rows. Left: none.

## Notes
- Tests: `StepTextTests` (12, the parser on real texts), `StepTextPageTests` (timeline, agent page, request card on
  Approvals and the case page, encoding). Suite 806 green.
- Decisions by Koze: act autonomously, review at the end (16/12); the screenshots of 17/12 are the brief.

## Manual check
- Done 17/12 locally (Playwright, 360px + 1300px, no sideways scroll on Case, Agent, Approvals, Office, Connections,
  Dashboard). On the live site after deploy: open a case with an agent question → numbered list; Admin › Agent →
  steps as blocks on a phone; make a key on Connections → the Copy buttons sit apart from their inputs.
