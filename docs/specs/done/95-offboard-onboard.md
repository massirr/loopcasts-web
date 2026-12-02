# Employee leaves or joins: one action, one report  (#95)
Status: done · Area: admin · Tests: unit + full suite

## Goal
Marieke offboards a leaver (or onboards a new colleague) with one action in Admin › People. The site does its own part
at once, n8n does the outside part and reports back, and Marieke gets one report instead of a checklist.
As Marieke, I want one "Offboard" action when an employee leaves (and one "Onboard" when someone joins), so that their
access disappears everywhere at once, and I get a report instead of a checklist to work through by hand.

## Acceptance criteria
1. [x] **Offboard** (Admin › People, Admin only): the site at once switches off the staff login, removes all staff
   roles, ends open sessions, and revokes the MCP keys the leaver could know. Not yourself, not the last Admin.
2. [x] Then n8n (workflow "Staff changes") removes the leaver's n8n user (their workflows move to a shared project first) through the n8n API and reports each step
   back to the site. The report shows per system ✅ done / ⚠️ manual / ❌ failed; n8n off or not answering = ⚠️ manual.
3. [x] The report has an "Azure" line saying explicitly that the login lives in the site's database on the App
   Service (ASP.NET Identity, not Entra ID), so switching it off is what removes them "from Azure". No paid services.
4. [x] The report lists the leftovers a person must do (shared passwords: `paswoorden.xlsx` → password manager, …).
5. [x] **Onboard** = the reverse: staff login + department role + set-password link (#90) + n8n user invite, with
   the same report.
6. [x] Offboarding can be proposed (`staff.offboard`, MCP `propose_offboard_staff` for the security client); only an
   Admin approves. Everything is audit-logged.
7. [x] Tests for each criterion; docs (`docs/n8n.md`, `docs/mcp.md`, architecture) updated.

## Affected code
- `Services/StaffChanges.cs` (offboard/onboard + report), `Models/StaffChange.cs`, `Pages/Admin/People`, `Pages/Admin/StaffChange`
- `Api/McpScopes.cs` (revoked keys), `Api/AutomationApi.cs` (n8n reports its step), `Services/N8nNotifier.cs`,
  `Services/Approvals.cs` (catalogue + "not about yourself"), `Api/McpTools.cs`
- `n8n/workflows/staff-changes.json` + router output in `loopcasts-emails.json`; the n8n API key and transfer project live in n8n's `.env`
- Migration `20261202161904_StaffChanges` (report + steps, revoked key fingerprints)
- Security: Admin only; n8n callback checked with `X-LoopCasts-Secret`; only a hash of a revoked key is stored

## Out of scope
- The security agent itself (#101); deleting staff logins (they stay, switched off, for the audit history).

## Reviews
Reviewer (Business): criteria 1 to 6 met after fixing the n8n delete (workflows were deleted with the user) and self-approval. Left: report "By" shows "proposal N" (the audit log has the approver); onboarding saves the invite and the report in two saves.
Reviewer (Security): self-approval path and n8n rewriting site lines: fixed. Left: revoking a key switches the department's MCP client off until its key is rotated (by design); the security client can see whether an e-mail has a login.
Reviewer (UX): nothing blocking. Left: the report page has no auto-refresh (a reload link instead).

## Notes
- Decisions by Koze (#95, #103): "removed from Azure" = removed from the site's login database. Stay free. Demo
  leaver = Tom Verhaeghe.
- Autonomous (comment in #95): MCP keys live in App Service settings, which the site can't change. So "revoke" = the
  site refuses the scope's current key (by its fingerprint) until someone sets a new value. The keys revoked = the
  scopes of the leaver's departments (Admin: all). n8n deletes a user's own workflows unless `transferId` is given:
  without `LOOPCASTS_N8N_TRANSFER_PROJECT` the n8n user stays and the line says ⚠️ manual.
- Tests: `StaffChangesTests` (9: offboard, refusals, n8n down, n8n callback incl. site lines refused, onboard, return
  after offboard, proposal + not about yourself, Admin-only pages, scopes per department),
  `McpScopesTests.RevokedKey_Refused_OthersKeepWorking`. Suite 399 green.

## Manual check
- `http://localhost:5180/Admin/People` as Marieke → Offboard Tom → report: site steps ✅, MCP keys ✅, n8n ✅ (n8n up
  with its API key) or ⚠️, Azure line, leftovers → Tom can't log in, the IT MCP key gets 401 → Onboard a new
  colleague → set-password link + n8n invite in the report, mail in Mailpit.
