# Staff logins with department roles, Admin › People (#90)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Every employee gets a staff login with one or more department roles, and Marieke gives or removes access herself in
Admin › People. Everyone sees only their part of the admin; nobody needs a developer to get access.
As Marieke (founder, admin), I want each employee to have a staff login with a department role, and to give or
remove that access myself in Admin › People, so that everyone sees only their part of the admin.

## Acceptance criteria
1. [x] Roles exist: Admin (everything), Finance, Support, Content, Marketing, IT. One person may have several.
2. [x] The handbook team is seeded once, without passwords: Marieke De Smet = Admin, Lotte Janssens = Support,
   Pieter Claes = Content, Yasmine El Amrani = Marketing, Tom Verhaeghe = IT (e-mails `@loopcasts.example`).
3. [x] Given I am Admin, when I open Admin › People, then I see every staff member with name, e-mail, roles, last
   login and status.
4. [x] I can invite a new employee (name, e-mail, roles): the login gets a set-password link shown to me once (same
   pattern as team seats), never a password. A seeded employee without a password gets the same link on request.
5. [x] I can change someone's roles and switch their access off (they can't log in, and an open session ends) or on.
6. [x] Given I am Support (or another department), when I open the admin, then I see only my department's pages, and
   every other admin URL returns 403, checked on the server per page (not by hiding links).
7. [x] Nobody can remove their own Admin role or switch off their own access, and the last Admin can't lose Admin.
8. [x] Every role or access change is logged (ILogger now; the audit log of #91 takes over).
9. [x] Tests cover criteria 1, 2, 4, 5, 6 and 7.

## Affected code
- `Services/StaffService.cs`: roles, the ONE page → department map (`PageDepartments`), team, People rules,
  last login (cookie `OnSignedIn` → claim `last_login`); `Data/AdminSeeder.cs` seeds roles + team once
- `Program.cs`: folder convention on `/Admin` (roles from the map; not listed = Admin only); security stamp check 1 min
- Page → department (handbook): Orders = Support + Finance, Invoices & accounts = Finance + Support,
  Courses = Content, Import + People = Admin only
- `Pages/Admin/People.cshtml(.cs/.css)`, `_AdminNav`, `_LoginPartial`, `Invoice`/`Lesson` (MayOpen), AccessDenied (403), Lockout text
- Access off = Identity lockout without end + new security stamp; staff name = account name (#88)
- Migration: none
- Security: authz per page; can't lock yourself out; no passwords anywhere

## Out of scope
- Audit log UI (#91), department dashboard (#92), n8n offboarding (#95).

## Reviews
- Reviewer (business): criteria 1-9 met. Fixed: setup link now logged; staff without pages get a way out on AccessDenied.
  Left: Marketing and IT have no admin page yet (#92 dashboard, #87, #101).
- Reviewer (security): convention covers all handlers; self-lockout blocked; setup link shown once; only known roles.
  Fixed: empty department list and non-staff targets refused; last-login write can't fail a login.
  Left: two Admins switching each other off in the same second can lock both (recovery: database); a crash halfway
  through the very first seed leaves the rest of the team unseeded (re-invite in People).
- Reviewer (UX): follows loopcasts-ui; checked 360/720/1320 px without sideways scroll.

## Notes
- Decisions by Koze: #103 (seeded roles for the 5 handbook employees, Marieke sees everything, demo leaver = Tom).
- Tests: `StaffTests` (9), `AdminCoursesTests` folder rule updated. The real 403 is checked by hand (an HTTP-level
  test needs the `Mvc.Testing` package: ask Koze first).
- Manual: role change reaches an open session within 65 s (no new login); access off ends it.

## Manual check
- Log in as Admin → `http://localhost:5180/Admin/People` → 5 staff + you; copy Lotte's setup link, set a password.
- Log in as Lotte → `/Admin/Orders` works, `/Admin/Courses` and `/Admin/People` → 403.
- As Admin: switch Tom's access off → Tom's open session ends, he can't log in; switch on again.
- Try removing your own Admin role → refused with a message.
