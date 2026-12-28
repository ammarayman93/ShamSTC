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
