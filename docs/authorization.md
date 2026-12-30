# Standing Authorization

**Date:** 2026-12-20
**Scope:** Full execution of the engineering improvement plan (batches 0-4), including production deployment to 179.67.210.56.
**Authority:** Owner's decision (أ) on the final work order ("أمر عمل نهائي").
**Exceptions:** Stop points only (test failure after 2 fixes, deploy health check failure, data loss risk, security regression).
**Persistence:** This authorization survives context compaction. If this file exists, deployment is authorized.

## Verified Capabilities
- SSH to production: ✓
- GitHub push (dev/engineering-mandate-20261218): ✓
- Local file modifications: ✓

## Deploy History
- **Batch 0:** 2ea043c (2026-12-20) — SSH hardening, fail2ban, runbooks
- **Batch 1:** 9532771 (2026-12-20) — /health/backup restriction, CSP tightening, CORS warning

## Role template writes (#15 phase 7)
`PUT /api/permissions/roles/{role}` rewrites a role template in `RolePermissions`. The door is
double-guarded on purpose — `[HasPermission("users.manage")]` **and** `[Authorize(Roles = "Admin")]`
— because a template applies to every holder of the role, so a non-admin holding `users.manage`
could otherwise write himself a role that contains everything.

Two limits belong in the runbook, not only in the code:

- **The write is live on the next request, not on the next deploy.** `PermissionService.InvalidateRoleAsync`
  drops the cached `perm:user:{id}` list of every holder, so the 5-minute TTL never serves a template
  the admin already changed. It does **not** revoke sessions (owner ruling ق٥=ج): a session is derived
  from the `Users` row, which this door never writes.
- **The seed is add-only, so an edit is not permanent.** `PermissionSeed.SyncRolePermissions` only
  inserts. Every grant the screen *removed* comes back at the first container boot after a deploy;
  every grant it *added* stays. Treat this endpoint as a live override until restart. A permanent
  template change means editing `PermissionSeed.cs` — or, for removals, an owner-run SQL prune, since
  no code path deletes catalogue rows.
- The response reports `invalidatedUsers`, and every write and every refusal is written to the audit
  log as `RoleTemplateWrite` (`Success` / `Denied`) with the role, the stored code list and the number
  of dropped caches.

## Named write doors (#422, waves م١–م٨)

**Measured on this branch:** 56 write doors converted from `[Authorize(Roles = "…")]` to
`[HasPermission("code")]` across 27 controllers — 49 on actions, 7 on classes. Catalogue
99 → 153 codes, grant lines 125 → 152 (`+27`, **zero removals**), literal role lists
77 → 20 remaining in 14 files (8 shapes). No schema change: the phase is 0 `ALTER`.

The conversion is a rename of the *same* hand, not a widening of it. For every converted door the
new code is granted to exactly the templates that the old role list named: `Admin`-only doors get a
code no template holds (so only the bypassing admin passes, as before), and `<Admin, X>` doors get a
code granted only in template `X`. `RoleListRatchetTests` accepts an increase in grants and fails on
a decrease, because a removal closes a live employee's window on the first deploy day.

**Twelve doors keep both attributes.** A class-level role barrier above a code attribute is an AND,
not an OR, so granting the code cannot widen such a door. Ten of them are named as deviations in
`qa/door-code-auditor.py` §١ب (nine with a code wider than the list, one — `PaymentsController.cs:35`
/ `payments.create` — narrower, and proven by `git show 7cb8579:Controllers/PaymentsController.cs` to
predate this branch). Two are exact parity on `users.manage`. None were touched: changing one needs a
live two-account comparison, not a text reading.

**What the sidebar now does.** Six gates in `frontend/src/components/Layout.tsx` named admin
membership for a door guarded by a code; they now name the code, and the rule is "holds the code or
is admin". `UiMenuGateParityTests` freezes those six rows, re-reads every `HttpGet` in the named
controller, cross-checks the holder sets against the seed templates, and ratchets UI membership checks
at the measured ceiling of 51 files (32 source + 19 test). `PermissionCatalogCoverageTests` fails if a
catalogue code disappears from the `API.md` §١٦ table or a table row outlives its code.

**Runbook consequence.** Nothing about the 102 remaining membership checks in the UI (task #424) was
converted in #422 — each needs its own grant decision. The wave closes doors that were open by role
name only; it does not open any. Full accounting, per-wave numbers and risks:
`docs/dashboard-permissions-plan.md` §١٤.
