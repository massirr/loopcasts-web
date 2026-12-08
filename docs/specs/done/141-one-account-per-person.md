# Every handbook person has one account in their own department  (#141)
Status: done · Area: admin · Tests: unit

## Goal
Admin › People showed the same handbook person twice (a seeded test login next to the handbook login) and a
support person as Admin. Each handbook person must exist once, in their own department, with Marieke the only Admin.
As a LoopCasts admin, I want every handbook person to exist once, in their own department only, so that People,
Office, Approvals and the audit log show one Marieke, one Lotte, … and only Marieke can do admin work.

## Acceptance criteria
1. [x] Given the seeded admin logins and the handbook team, when the site starts, then each handbook person has exactly
   one login (People, Office, Approvals, audit log).
2. [x] Given a duplicate login for a handbook person, when the site starts, then it is merged into one login without
   losing audit entries, approvals or login history, and the merge is audited.
3. [x] Only Marieke is Admin; Lotte = Support, Pieter = Content, Yasmine = Marketing, Tom = IT; seeding makes nobody
   else Admin. A seeded login that is not a handbook person keeps Admin (the live admin is never locked out).
4. [x] Seeding a second time changes nothing (idempotent), locally and on live.
5. [x] Tests cover each criterion.

## Affected code
- `Data/AdminSeeder.cs` (SeedAdmins loop), `Services/StaffService.cs` (`HandbookPerson`, `MergeAsync`)
- Rows that name a staff login: `Proposal.DecidedBy` + `staff.offboard` target, `StaffChange`, `SentNewsletter.SentBy`,
  orders/accounts/tickets (`CustomerData.MoveToEmailAsync`); the audit stays append-only
- Migration: none (data fix in code at start-up, one transaction, audited)
- Security: never lock out `SeedAdmins:0:Email`; no e-mail addresses in logs or the audit result

## Out of scope
- Renaming e-mail domains; changing how invites work (#90).

## Reviews
- Reviewer: no blocker. Fixed: offboarded twin's lockout carried (never for the handbook Admin), merge in one
  transaction + seeder catches a failure, Admin kept when no other active Admin → criteria 2, 3; tests for all three.
  Left: a seeded non-Marieke login that is already Admin without a twin stays Admin (only creation and the merge set
  the department, so later People changes stick); `HandbookPerson` takes any `loopcasts.*` domain; old audit lines
  keep the removed login's e-mail (append-only, `staff.merged` links it).

## Notes
- Decisions (by default, Koze to confirm):
  - A seeded login and a handbook person are the same person when the mailbox name matches (`marieke@…test` ↔
    Marieke). The login that can sign in (seeded, has a password) survives and takes the handbook name and department.
  - The append-only audit keeps old entries; one `staff.merged` entry links the removed login id to the survivor.
- Root cause (bugs): `AdminSeeder` made every `SeedAdmins` entry an Admin, next to the handbook team #90 seeds once
  with `.example` addresses: the same person twice (live: Marieke; locally Marieke + Lotte, Lotte as Admin).
- Tests: `StaffTests` (8 new: one login per person, merge keeps history, idempotent, other seed logins stay Admin,
  later change sticks, offboarded twin, handbook Admin never locked, only active Admin keeps Admin).
- Local check 09/12: both duplicates merged at start-up, a second start merged nothing.

## Manual check
- `http://localhost:5180/Admin/People` → each handbook person once; only Marieke has Admin.
- Restart `dotnet watch` → still once each. Log in as the seeded Marieke → admin pages open.
- `/Admin/Audit` → one `staff.merged` line per removed duplicate.
