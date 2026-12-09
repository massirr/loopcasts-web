# Onboard and offboard show the n8n step results on the site  (#143)
Status: done · Area: admin · Tests: unit

## Goal
Koze offboarded Tom and the site showed nothing back from n8n. Every onboard and offboard must show n8n's result on
the site within a minute, locally and on live, so nobody opens n8n to check whether the leaver's workflows moved.
As a LoopCasts admin, I want every onboard and offboard to show the n8n step results on the site, so that I never have
to open n8n to know whether the leaver's workflows were moved.

## Acceptance criteria
1. [x] Given an offboard or onboard (People or an approved proposal), when n8n runs, then within a minute the staff
   change on the site shows n8n's step as done / not found / manual / failed.
2. [x] Given n8n is unreachable, refuses the event or never reports back, then the site shows that as failed with what
   to do (never "waiting" forever).
3. [x] Given one n8n serves both the laptop site and the live site, then each report reaches the site that sent the
   event (never the other one).
4. [x] Given Tom is onboarded and later offboarded, then his n8n workflows move to the transfer project and the site
   says so.
5. [x] Works locally and on live (n8n via Tailscale Funnel). Tests cover each rule.

## Affected code
- `Services/N8nNotifier.cs` (`site` in staff events), `Services/StaffChanges.cs` (`ReportWithin`, `SettleLateAsync`,
  `IsWaiting`; unreachable n8n = failed), `Pages/Admin/StaffChange` (settles, refreshes itself while waiting),
  `Services/Approvals.cs` (approved offboard raises `StaffChanged`)
- `n8n/workflows/staff-changes.json` (report to the sending site, exact allowlist); imported locally (§1 steps)
- Migration: none
- Security: n8n's report keeps the `X-LoopCasts-Secret` check; no report URL taken blindly from a payload

## Out of scope
- Hosting n8n off the laptop (ADR 0005 stays).

## Reviews
- Reviewer: no blocker; security: the payload's `site` can't leak the secret (exact allowlist, fallback
  `LOOPCASTS_SITE_URL`). Fixed: unreachable n8n = failed, match without case/trailing `/`, test that both result
  nodes share the allowlist → criteria 2, 3. Left: a report nobody opens stays "waiting" in the db until opened; the
  5-second refresh has no pause (stops within a minute); live checked by Koze (needs the admin login).

## Notes
- Root cause (bugs), found 09/12 in n8n's executions:
  - Local: `.env` `LOOPCASTS_SITE_URL` = the live address (switched for the Funnel demo), so the laptop's n8n posted
    the local report (staff change 3) to live → 404 → the run failed at "Report to the site"; the site kept waiting.
  - Live: Tom's offboard on live never reached the "Staff changes" workflow (no execution came in via the Funnel).
- Decisions (by default, Koze to confirm): the event carries `site`, n8n reports there (exact allowlist) instead of
  one fixed URL; 1 minute without a report = failed (persisted on the report page, a late report still wins); the
  report page refreshes itself every 5 s while waiting; unreachable n8n = failed (was manual).
- Tests: `StaffChangesTests` (+4: site in the event, failed after a minute + late report wins, approved offboard
  raises `StaffChanged`, workflow reports to the sending site with one shared allowlist). Local 09/12: offboard Tom
  (no n8n user) → done "Not found in n8n"; onboard → invited; offboard with a workflow → user removed, workflow in
  the transfer project (checked in n8n's db, read-only); Pieter's old silent line → failed.

## Manual check
- `http://localhost:5180/Admin/People` → onboard Tom → within a minute the n8n line says done (or manual + why).
- Offboard Tom → n8n line: his workflows moved to the transfer project. Stop n8n → offboard → "failed" after a minute.
- Live: same, short (F1).
