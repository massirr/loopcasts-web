# Security agent: daily access and audit check for Tom and Marieke  (#101)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Every morning an agent reads the access list and the audit log and reports what needs a look: forgotten access, odd
logins, old keys. Tom and Marieke read one mail instead of checking People, Audit and the keys by hand.
As Tom (IT) and Marieke, I want a daily security check by an agent that reads the audit log and the access list, so
that forgotten access, odd logins and old keys are caught without anyone checking by hand.

## Acceptance criteria
1. [x] Daily findings, each with a severity: staff with access but no login for 30+ days; offboarded people with
   anything still active; role changes in the last 24 h; many failed logins; MCP keys older than 90 days; admin
   actions outside office hours.
2. [x] A report to Tom and Marieke (n8n mail, the agent's run log): one line per finding with its severity.
3. [x] Proposals where an action makes sense: offboard a person with forgotten access (`staff.offboard`, an Admin
   decides); for an old key only a reminder line (rotating a key is a setting, not a site action).
4. [x] No findings → a short "all clear" (proof that it ran).
5. [x] The agent itself can never change roles or keys: its allowed actions are proposals only (scope test).
6. [x] Visible in Admin › Agents (owner Tom, Dry run) and the 3D office (IT room).
7. [x] Tests: who gets picked per rule, which proposal, not proposed twice, all clear, dry run.

## Affected code
- New `Services/Agents/SecurityAgent.cs` (`FindAsync`, `OutsideOfficeHours`, `OfficeHours`) + `AgentRunner.All`
- New `Services/LoginLockout.cs` (`LoopCastsSignInManager`, registered in `Program.cs`): wrong passwords lock (5 → 5 min), audit `login.lockout`
- `Api/McpScopes.cs` (`RecordKeysAsync`: audit `mcp.keys` with fingerprint prefixes at start-up); reads
  `StaffChanges`, `RevokedMcpKeys`, the last-login claim and the audit log. Report via `AgentContext.ReportAsync` (#99). No migration.
- Security: reads + proposes only (ADR 0006); no secret values, only key fingerprints; customers only as a count

## Out of scope
- Rotating keys or changing roles by the site; blocking IP addresses; customer logins.

## Reviews
- Reviewer (business): criteria 1-6 met in code; criterion 7 lacked a dry-run test and a rule-6 test → added
  (`DryRun_ProposesAndMailsNothing`, `OutsideOfficeHours_PerPerson`). A roles change hid a stale last login → fixed
  (rule 1 uses the last login when there is one). Left: key age counts from the first #101 start-up; holidays and
  5-minute-lockout edge cases.
- Reviewer (security): no blocking finding. Login page → `LoopCastsSignInManager` verified by hand (5 wrong passwords
  → Lockout page → one `login.lockout` row); the audit write is wrapped (no 500). Left: lock-out by someone who
  guesses, a small account-existence hint, audit growth (architecture.md Known limits).
- Reviewer (UX): nothing found.

## Notes
- Decisions by Koze (02/12/2026, #103/#101): agents in the app as code, draft only, a human approves, templates +
  optional AI text.
- Autonomous decisions: password lockout switched on (the Lockout page already promised it; without it nothing records
  failed logins); key ages from audit `mcp.keys` (no migration); daily 07:30, one mail a day to IT + Admin; no
  offboarding proposed for an Admin; office hours Mon-Fri 08:00-18:00; an unfinished offboarding step is a reminder
  for 14 days.
- Tests: `SecurityAgentTests` (each rule, run/propose/mail once/scope refusal, all clear + key ages, rule 6, dry run,
  office hours theory, wrong passwords lock + audit once); `OfficeTests` (IT room). Full suite 458 green.

## Manual check
- `http://localhost:5180/Admin/Agents` as Marieke → Security agent → Dry run → its log lists each finding with its
  severity, or "all clear" → Run now → a staff member without login for 30+ days → `staff.offboard` proposal in
  Approvals; the report mail in Mailpit.
- Done 02/12 locally: the start-up run found 7 findings and mailed 4 Admin/IT logins (Mailpit); 5 wrong passwords at
  `/Identity/Account/Login` → "This login is locked" → dry run lists it as [High].
