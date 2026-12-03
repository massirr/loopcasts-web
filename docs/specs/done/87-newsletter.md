# Newsletter: subscribe in the footer, one-click unsubscribe, send from the admin  (#87)
Status: done · Area: admin · Tests: full suite

## Goal
Visitors subscribe to the newsletter in the site's footer (double opt-in), every newsletter has a one-click unsubscribe,
and Yasmine sends a plain-text newsletter from Admin › Newsletter. Nobody keeps the subscriber list by hand any more.
As LoopCasts staff (Yasmine, marketing), I want visitors to subscribe and unsubscribe themselves and to send a newsletter
from the admin, so that nobody keeps the list by hand and unsubscribes are handled straight away and by the rules.

## Acceptance criteria
1. [x] Given a visitor, when they enter their e-mail in the footer form and click the link in the confirmation mail, then they are subscribed. Without that click they never get a newsletter (double opt-in).
2. [x] Given an address already on the list, when it subscribes again, then there is still one entry and the page says the same as for a new address (the list isn't revealed).
3. [x] Every newsletter has a one-click unsubscribe link. Clicking it unsubscribes at once, without logging in, and shows a confirmation. The link works for that one address only. (A `List-Unsubscribe` header isn't possible: n8n's Send Email node sets no custom headers; see Notes.)
4. [x] Given Yasmine (Marketing) or an Admin in Admin › Newsletter, when they write a subject and plain text and press Send, then n8n sends it only to confirmed subscribers who didn't unsubscribe, and they see how many it went to.
5. [x] Every sent newsletter is kept (subject, text, sent at, by whom, how many) and listed on Admin › Newsletter.
6. [x] The list stores only the e-mail address and the subscribe, confirm and unsubscribe dates; the Privacy page mentions the newsletter.
7. [x] The footer form can't be used to flood someone's inbox: rate limit per IP, and at most one confirmation mail per address a day.
8. [x] Tests cover each criterion (n8n faked).

## Affected code
- `Models/Newsletter.cs` (`NewsletterSubscriber`, `SentNewsletter`), `Data/AppDbContext.cs`, migration `Newsletter`
- `Services/Newsletter.cs` (subscribe, confirm, unsubscribe, send, tokens); `Services/Input.cs` (stricter `IsEmail`, all callers)
- `Pages/Newsletter` (public: POST subscribe, Confirm button, Unsubscribe), `Pages/Shared/_Layout.cshtml` footer form, `wwwroot/css/site.css`
- `Pages/Admin/Newsletter` + `Services/StaffService.cs` (Marketing); `wwwroot/js/site.js` (`data-confirm`)
- `Services/N8nNotifier.cs` (`newsletter.mail`) + `n8n/workflows/loopcasts-emails.json`; `Pages/Privacy.cshtml`; `Services/CustomerRemoval.cs` (Erase)
- Security: antiforgery, `/Contact`'s rate limit per IP, 128-bit random key per address, the same answer for every address

## Out of scope
- Scheduled or automatic newsletters, open/click tracking, segments, importing an old list, a checkout checkbox.

## Reviews
- Reviewer (business): criteria 1, 2, 4, 5, 6 met. Fixed: criterion 3 reworded (no header possible with n8n), a test for criterion 7's rate limit, the history row is saved before the first mail (a reload finds it), Send asks first. Left: two sends at the very same moment, a confirm link without expiry.
- Reviewer (security): tokens, authorization, antiforgery, the rate limit and the logs are fine. Fixed: the confirm link opens a button (POST), so a mail scanner confirms nothing; `IsEmail` refuses `,` `;` `<>` and other list characters (every form). Left: the response time differs for a new and a listed address (documented, slowed by the rate limit); unsubscribe on GET (as the criterion asks); a same-address race (a 500 at worst).
- Reviewer (UX): footer works at 360 and 1320 px, labels and errors are fine. Fixed: the 429 text says "requests". Left: the 429 page is plain text; the result messages need cookies (TempData).

## Notes
- Decisions by Koze (02/12/2026, in #87): form in the **footer** only; **no** checkout checkbox; **plain text**; **keep a history** (the Marketing agent #102 uses it).
- Decisions while building (autonomous, Koze can change): a disabled customer's address (#94) gets no newsletter; Erase removes the address from the list; an address that unsubscribed and subscribes again goes through double opt-in again.
- Mail: test with Mailpit only; live Mailtrap = 50 mails/month, so a live send counts one mail per subscriber.
- Tests: `NewsletterTests` (9: double opt-in, one entry and one mail a day, the same page answer, n8n down or slow, the Confirm button vs a scanner, one-click unsubscribe, send only to confirmed and not disabled with each its own link, history and audit, page/list/Privacy/n8n route), `CustomerRemovalTests` (Erase), `DashboardTests` (nav), `VatNumberTests` (`IsEmail`). Full suite 494 green.
- Found in the manual check: n8n can time out after it sent the mail; the subscriber is now saved before the mail, so that mail's link works (a failed mail doesn't count against the one-a-day limit).
- Manual check done locally through the real footer → n8n → Mailpit (after re-importing the e-mails workflow): confirm mail, the button, resubscribe, unsubscribe, a bad link, a list as address, 360/1320 px. The admin Send wasn't clicked (the seed passwords stay with Koze); tests cover it.

## Manual check
- `http://localhost:5180/` → footer → `test@example.com` → Subscribe → "Check your inbox" → Mailpit (`http://localhost:8025`) has the confirmation → its link → "You're subscribed".
- The same address again → the same message as the first time.
- `http://localhost:5180/Admin/Newsletter` (Admin) → subject + text → Send → "Sent to 1" → Mailpit: the mail with an unsubscribe link → click → "You're unsubscribed" → Send again → "Sent to 0", history shows both.
