# Login page shows new customers and invited staff their way in  (#142)
Status: done · Area: accounts · Tests: unit

## Goal
A new person on the login page had no path in: Koze had to use "Forgot password". Customers still get their login
automatically when they pay (order → invoice → account, the core of the assignment); staff get it from People.
As a new customer or newly invited employee, I want the login page to show me my way in, so that nobody has to tell
me to use "Forgot password" to get my first password.

## Acceptance criteria
1. [x] Given I am new on the login page, then I see "New customer? Choose a plan" (the account comes with the
   payment), linking to the plans.
2. [x] Given I am invited staff or a paying customer who never chose a password, then the login page offers "First time
   logging in? Set your password" (under "New here?"): I enter my e-mail and get a set-password link by the existing login e-mail; no "forgot"
   wording on that page, in the mail or on the page where I choose it.
3. [x] Given a login that already has a password asks for the link, then the mail is the usual reset mail (same answer
   on the page for every address, so the page never tells who has a login).
4. [x] Register stays admin-only; no free sign-up, so nobody gets course access without a paid plan.
5. [x] Tests cover each criterion.

## Affected code
- `Areas/Identity/Pages/Account/Login.cshtml` ("New here?" card), `ForgotPassword.cshtml` (`?first=1` wording),
  `ForgotPasswordConfirmation.cshtml` + `ResetPassword.cshtml` (neutral words), `.h3` in `wwwroot/css/site.css`
- `Services/LoginEmailSender.cs`: no password yet → "Set your LoopCasts password" (lookup fails → usual words)
- Migration: none
- Security: same answer for every address (no account probing); rate of mails unchanged

## Out of scope
- A free account without a plan; mailing the staff setup link automatically on invite (the Admin still sends it).

## Reviews
- Reviewer: no blocker. Fixed: spec wording = page ("First time logging in?" under "New here?"), reset page label
  "Password", test for a failing lookup → criteria 2, 3. Left: Identity's existing timing difference (a mail is only
  sent for a known login; our lookup adds a query inside that path only); page wording checked by file content (no
  page-rendering test harness in the project).

## Notes
- Decisions (by default, Koze to confirm): reuse Identity's ForgotPassword flow with a "first time" wording
  (`?first=1`) instead of a new endpoint: one token flow, one mail sender.
- Tests: `LoginEmailSenderTests` (+4: wording by password, no "forgot", lookup fails), `DocsTests` (+1: both
  links, Register AdminOnly). Local 09/12: Yasmine (no password) got "Set your LoopCasts password" in Mailpit, set a
  password, logged in to her dashboard; asked again with a password → the usual "Choose a new" mail.

## Manual check
- `http://localhost:5180/Identity/Account/Login` → both paths visible.
- "Set your password" → enter a seeded staff e-mail without password → Mailpit (`http://localhost:8025`) shows a
  "Set your password" mail → link → choose a password → log in.
