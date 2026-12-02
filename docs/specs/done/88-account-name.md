# Account name in Account settings (#88)
Status: done · Area: accounts · Tests: unit + full suite

## Goal
A login gets a name of its own (display name), separate from the billing name typed on an order. Today the header
shows the name of the latest paid order, so a test order typed "test" renamed the account. Staff (#90) need this
name too.
As a customer (or LoopCasts staff), I want to set my own name in Account settings, so that the name on my account
stays the same when I type a different billing name at checkout.

## Acceptance criteria
1. [x] Given I am signed in, when I open Account settings, then I can see and change my name, and the header shows
   the new name after I save.
2. [x] Given my account has a name, when I pay an order with a different name, then the header and menu still show
   my account name.
3. [x] Given my account has a name, when I open checkout, then the Name field is pre-filled with it, and I can still
   change it for that order only.
4. [x] Given an existing account without a stored name, then it shows the name from its last paid order (as today),
   or else the name taken from the e-mail.
5. [x] Given a login without a stored name, when its order is paid, then it gets a name once: a new login takes the
   order's name, a login from before #88 keeps the name it showed until now (its previous paid order).
6. [x] Given an invoice that already exists, when I change my account name, then the invoice keeps its name.
7. [x] The name is checked server-side: required, trimmed, max 100 characters (same as the order name).
8. [x] Tests cover criteria 2, 3, 4, 5, 6 and 7.

## Affected code
- Storage: Identity user claim `name` (`MemberService.NameClaim`), no migration
- `Services/CustomerData.cs` `StoredNameAsync` + `NameAsync`: account name, then last paid order, then e-mail
- `Areas/Identity/Pages/Account/Manage/Index.cshtml(.cs)`: own PageModel, "Your name" card; nav "Name and e-mail"
- `Pages/Order.cshtml.cs` prefill, `Services/MemberService.cs` (`SetNameAsync`, `NameIfMissingAsync`),
  `Services/PaymentService.cs` (names a login once), `Services/RenewalReminders.cs` (greeting uses `NameAsync`)
- Security: only the signed-in user changes their own name; server-side validation; HTML-encoded on output

## Out of scope
- Changing the name on existing orders or invoices.
- Staff names in Admin › People (#90 uses this name).

## Reviews
- Reviewer (business/security/UX), 1st pass: BLOCKING, legacy logins were renamed by their next paid order → fixed
  (the previous paid order's name is stored; own try/catch after the setup link) + test → criteria 2, 4, 5.
- 2nd pass: all 8 criteria met. Left: the name is not in "Download my data"; a login without any paid order (e.g.
  seeded staff) takes its first order's name (changeable in settings).

## Notes
- Decisions by Koze: from the issue (billing name and display name are two separate things).
- Root cause (bugs): Identity only stores the e-mail, so the header borrowed the newest paid order's (billing) name.
- Storage: Identity user claim `name` (`AspNetUserClaims`, cascades on "Delete my account"), so no migration.
  Not `ClaimTypes.Name`: that one is the login e-mail behind `User.Identity.Name`.
- Known limit: "Download my data" (Identity's export) doesn't include the name claim (orders aren't in it either).
- Tests: `AccountNameTests` (11); the fallback for logins without a name stays in `CustomerDataTests`.

## Manual check
- `http://localhost:5180/Identity/Account/Manage` → change Name to "Ann Peeters" → Save → header shows "Ann".
- `http://localhost:5180/Order?plan=single` → Name is pre-filled "Ann Peeters"; type "test", pay (mock) → header
  still shows "Ann"; the new invoice says "test".
- Save an empty name or 101 characters (DevTools: remove `required`/`maxlength`) → error under the field.
