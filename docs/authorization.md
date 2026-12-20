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
