# Close the staff sign-up page to everyone but an Admin  (#167)
Status: done · Area: admin · Tests: unit

## Goal
The staff sign-up page ("New staff account") answered 200 to anyone on 09/12, locally and on live, although the
site means it for Admins only. Close it so only an Admin can make a staff login.
As Marieke, I want the staff sign-up page closed to everyone but an Admin, so that nobody can make themselves staff.

## Acceptance criteria
1. [x] Given a logged-out visitor, when they GET or POST `/Identity/Account/Register`, then they are sent to the login.
2. [x] Given a logged-in non-Admin (staff or customer), when they open it, then access is refused.
3. [x] Given an Admin, when they open it, then they are sent to Admin › People (Invite), the one way to add staff.
4. [x] A test fails if the page opens up again.
5. [x] The PR reports how many live logins were made through it (a count only: start-up warning, read after deploy).

## Affected code
- `Areas/Identity/Pages/Account/Register.cshtml(.cs)`: own `RegisterModel` (Admin → People), replaces Identity UI's
- `Program.cs`: the `AuthorizeAreaPage` convention (comment) + the start-up count; `Services/StaffService.cs`
  `UnlockedWithoutRoleAsync`
- `tests/.../AppHost.cs` (new test host), `RegisterPageTests.cs`
- Migration: none
- Security: authz

## Out of scope
- A message on People for an Admin who followed an old bookmark (nothing links to the page).

## Reviews
- Reviewer (business): the closing fix works; criterion 3 and Out of scope reworded to the redirect; the live count
  goes in the PR after deploy, as "at most N". Left: none.
- Reviewer (security): closed for logged-out users and non-admins, GET and POST, proven through the real app; the log
  gets a count only, no PII. Left: none.
- Reviewer (UX): an Admin is redirected without a message; nothing links to the old page. Left: no flash (accepted).

## Notes
- Decisions by default (Koze to confirm): the Admin no longer gets Identity's form (it signed the Admin in as the new
  login, with no department) but goes to People › Invite. New test-only package `Microsoft.AspNetCore.Mvc.Testing`
  (boots the real app in memory, reused by the MCP fake-agent test of #159). The live count is read from a start-up
  warning (copying the live db to a laptop was refused): "at most N", because any unlocked login without a role counts.
- Root cause (bugs): confirmed. Identity UI's `RegisterModel` carries `[AllowAnonymous]`; the authorization middleware
  skips every check when an endpoint has that marker, so the `AuthorizeAreaPage` convention never ran. The old test
  only read `Program.cs` as text.
- Tests: `RegisterPageTests` (5, real app via `AppHost`; all 5 fail against the old page), `RolelessLoginsTests` (1)

## Manual check
- `http://localhost:5180/Identity/Account/Register` logged out → expect the login page.
- Same as a Member → expect Access denied. As Admin → expect Admin › People.
