# Session timeout + reset-link warning  (#66)
Status: done · Area: accounts · Tests: full suite

## Goal
Nobody keeps working in someone else's session on a shared computer: a login ends after 1 hour without activity,
and a password-reset link opened while another account is logged in says so instead of looking like that account.
As a customer or LoopCasts staff member, I want to be logged out after a while without activity and warned when a
mail link is for another account, so that nobody keeps working in someone else's session.

## Acceptance criteria
1. [x] Given I am logged in, when I do nothing for 1 hour, then my next request asks me to log in again.
2. [x] Given I keep using the site, when the hour passes, then I stay logged in (each request renews the timer).
3. [x] Given I am logged in as X, when I open a password-reset link, then the page says I am logged in as X and offers to log out first.
4. [x] Given I reset a password while logged in as X, then only the account in the link changes; I am not signed in as it.
5. [x] Tests cover the cookie settings (1 hour, sliding); criteria 3–4 by manual check (view only, no web host in the tests).

## Affected code
- `Services/LoginCookie.cs` (new), used in `Program.cs` via `ConfigureApplicationCookie`
- `Areas/Identity/Pages/Account/ResetPassword.cshtml`: notice + "Log out and continue" (returns to the same link)
- Migration: none
- Security: authentication cookie lifetime; no change to roles or authz

## Out of scope
- Two-factor login, "log out on all devices", a countdown or "you will be logged out" popup.

## Reviews
- Reviewer (business, security, UX): criteria 1–5 met, no open redirect (Logout uses LocalRedirect on a local path), cookie 1 h sliding. Fixed: `stack` spacing on the notice. Left: real idle logout is 30–60 min (sliding renews after half the window, documented in `LoginCookie`); the reset code also appears in the Logout POST URL (same exposure as the page URL).

## Notes
- Decisions by Koze: 1 hour idle, sliding (issue #66). "Keep me logged in" follows the same 1-hour idle limit (confirmed 29/11): it only keeps the login across a browser restart within that hour.
- Root cause (bugs): no cookie options set, so the .NET default of 14 days applied; the reset page showed the existing cookie's user in the header.
- Tests: `LoginCookieTests` (1 test), full suite 236 green.
- Manual check (criteria 3–4): not run by Claude (needs a logged-in browser + Mailpit); Koze checks it in the combined review of #66–#68. Code path confirmed by the reviewer.

## Manual check
- `http://localhost:5180/Identity/Account/Login` → log in as marieke → open a reset link for another user (Mailpit) → expect the "logged in as Marieke, log out first" notice.
- Temporarily set the timeout to 1 minute locally → wait → click → expect the login page.
