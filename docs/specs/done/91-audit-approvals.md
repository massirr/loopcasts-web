# Audit log + Approvals inbox (#91)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Every important action by staff or an agent is recorded, and agents (in-app #104, or outside AI clients via MCP #93)
can only propose changes: a proposal waits in Admin › Approvals until the right department approves, then the site
runs it with its normal rules. Agents save work but never change money, access or customer data on their own.
As Marieke, I want every action recorded and agent proposals waiting until the right employee approves them,
so that the agents save us work but never change money, access or customer data on their own.

## Acceptance criteria
1. [x] Audit log: an important action stores when, who (staff login or agent name), what (type), target and
   result. Nothing in the app can change or delete an entry (UI and code).
2. [x] Admin › Audit (Admin and IT) lists the log, newest first, with filters: person/agent, type, date range.
3. [x] A proposal has: type (from a fixed action catalogue), target, payload, reason, approving department,
   proposed by, created. The site refuses an invalid proposal when it is created, and checks it again on approval.
4. [x] Given a proposal for my department (Admin: all), when I open Admin › Approvals, then I see it with the
   reason, and I can Approve (the site runs it with the normal rules) or Reject with a note. Both are audit-logged.
5. [x] A proposal older than 7 days expires; an approved proposal can never run twice.
6. [x] The first catalogue action is real: "publish a draft course" (Content approves).
7. [x] Role, access and invite changes from Admin › People (#90) are written to the audit log.
8. [x] ADR `docs/decisions/0006-agents-propose-humans-approve.md` (replaces ADR 0001 rule 8 for agents).
9. [x] Tests cover criteria 1, 3, 4, 5, 6 and 7.

## Affected code
- New models `Models/AuditEntry.cs`, `Models/Proposal.cs` + migration `Migrations/20261202120515_AuditAndApprovals.cs`;
  `Data/AppDbContext.cs` refuses changed/deleted audit entries
- New `Services/Audit.cs`, `Services/Approvals.cs` (catalogue: type → department, check, run, describe)
- New `Pages/Admin/Audit`, `Pages/Admin/Approvals`; `StaffService.PageDepartments` (Audit: IT; Approvals: all staff)
- `Services/StaffService.cs`: audit instead of only ILogger
- Security: approve only for your department (server-side), re-check on approve, run once (status + concurrency)

## Out of scope
- The agents themselves (#104), MCP proposals (#93), more catalogue actions (each later issue adds its own).

## Reviews
reviewer (02/12/2026), no blocking findings. Fixed after the review: inbox filtered by department before any limit
(all pending shown), expiry race caught, removed catalogue type fails instead of crashing, input length caps on
proposals, audit date filter in Brussels days.
- Reviewer (Business): criteria 1 to 9 covered by diff and tests. Left: People audit entries are best effort (a second
  save after Identity's own; documented in `Audit.cs` and ADR 0006); hand edits in Admin › Courses not audited (not
  asked).
- Reviewer (Security): server-side department check, re-check on approve, run-once via the concurrency token, no
  secrets, the catalogue is the only list of actions. Left: append-only is enforced in EF `SaveChanges` only (raw SQL /
  `ExecuteDelete` could bypass it); `ProposedBy` must come from the authenticated client when #93 calls it.
- Reviewer (UX): labelled fields, flashes with roles, aria-labels per button, Reject note required. Left: the
  Who/What dropdowns list every distinct value (fine for a five-person team).

## Notes
- Decisions by Koze: #103 (agents draft, a human approves, the site executes; n8n keeps mail + outside services).
- Tests: `tests/LoopCastsWeb.Tests/AuditApprovalsTests.cs` (13): append-only (1), invalid proposal refused + logged,
  department from the catalogue, no duplicate, length caps (3), only the right department + approve runs + logged,
  reject needs a note (4), runs once with two contexts, expires after 7 days (5), course.publish (6), People actions
  audited (7), inbox not pushed out by another department, removed catalogue type fails, Brussels day filter.
  `StaffTests`: Marketing's home is now Approvals. Full suite 348 green.
- Approvals shows the target by name (`Describe`, looked up when shown), never only the id.
- Pre-existing, not fixed here: `Pages/Admin/Import.cshtml.css` styles `<form>` tags, which CSS isolation never
  reaches (button row loses its flex). Rule added to the loopcasts-ui skill.

## Manual check
- Propose "publish draft course X" (test helper / MCP later) → as Pieter `http://localhost:5180/Admin/Approvals` → Approve → course is live; Audit shows proposal + approval.
- As Lotte, the same proposal is not listed and approving it by URL/POST is refused.
- As Tom (IT) `http://localhost:5180/Admin/Audit` → filter by person "Marieke" → only her actions.
- Done 02/12/2026 locally: proposal inserted in the local DB (agents come in #104); Lotte (Support) empty inbox + 403 on
  Audit; Marieke (Admin) approved (course live, audit proposal.approved + course.publish) and rejected with a note;
  filters who/what/from/to work (checked as Admin, Tom has no local password); no sideways scroll at 360/720/1320.
