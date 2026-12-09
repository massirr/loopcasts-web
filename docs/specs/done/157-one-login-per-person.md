# Staff: one person once, @loopcasts.admin, the seeder bug  (#157)
Status: done · Area: admin · Tests: unit

## Goal
Live People shows Marieke twice (a handbook login without a password and a seeded test login). Every staff member
must exist once, as `<firstname>@loopcasts.admin`, active, with only Marieke as Admin, so the agent pages of #160
show one person per role. The seeder must stop skipping an entry that has no password when the login already exists.
As Marieke, I want each colleague once with one address, so that People, the audit trail and the agents line up.

## Acceptance criteria
1. [x] Given a `SeedAdmins` entry with an e-mail and no password, when the login exists, then it is still promoted and
   merged (#141); without a password a missing login is not created (a password is only needed to create one).
2. [x] Given the handbook team, when the site starts, then each person has exactly one login `<firstname>@loopcasts.admin`
   (renamed from their old address), with their history kept (audit, approvals, tickets, last login).
3. [x] Only Marieke is Admin; a seeded entry for another handbook person (Lotte) gets their department, never Admin.
4. [x] The fix runs at every start, is idempotent (a second start changes nothing) and audited (`staff.renamed`).
5. [x] Local user-secrets `SeedAdmins:*:Email` point to `@loopcasts.admin` (passwords untouched).
6. [x] Tests cover 1-4.

## Affected code
- `Data/AdminSeeder.cs`: password only to create (an existing login without one gets it), handbook e-mail → team
  address, `TidyTeamAsync` before the SeedAdmins loop
- `Services/StaffService.cs`: `Team` at `@loopcasts.admin`, `TidyTeamAsync`, `RenameAsync`, `MoveNamedRowsAsync`
  (shared with `MergeAsync`)
- Migration: none (e-mail and user name are columns of the login)
- Security: Admin only for Marieke; no password in logs; live Azure `SeedAdmins__0__Email` = marieke@loopcasts.admin

## Out of scope
- The Finance and orchestrator agent logins (#159/#160).

## Reviews
- Reviewer (business): criteria 1-4 met and tested, including the live situation. Fixed: the tidy only looks at the
  three staff domains (a customer at another loopcasts.* address is never merged); tests for a lone offboarded login and
  two logins with a password. Left: audit rows keep the old address (append-only; #160 maps old → new via
  `staff.renamed`/`staff.merged`); no forced-rollback test (each step is one transaction, a failure is logged and retried).
- Reviewer (security): no password logged, only Marieke is Admin, the live admin can't be locked out. Fixed: a refused
  password is logged with Identity's error codes. Left: none.
- Reviewer (UX): a renamed person is logged out once (new security stamp) and logs in with the new address. Left: none.

## Notes
- Decisions by default (Koze to confirm): the login WITH a password survives a merge (it is someone's real login; the
  #141 merge takes the department from the handbook login), ties go to the team address. The tidy never switches a
  person back on: an Admin's switch-off sticks (locally Pieter is off from a 09/12 demo; on live all five were active).
  A handbook person's configured e-mail (marieke@loopcasts.test) always means the team address, so old secrets can't
  make a second login.
- Root cause (bugs): seeder skips entries without a password even when the login exists (live log "SeedAdmins:0 is
  missing Email or Password, skipped").
- Tests: `StaffTests` (#141 tests rewritten from the live situation `OldTeam()`, + 4 for #157), `AuditApprovalsTests`
  (address). 617 green.

## Manual check
- `http://localhost:5180/Admin/People` as Admin → each handbook person once, `@loopcasts.admin`, only Marieke Admin.
