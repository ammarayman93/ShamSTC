# Standing Authorization

**Date:** 2026-12-20
**Scope:** Engineering work on the local tree only. Production deployment requires a new explicit owner ruling per session.
**Authority:** Owner's decision (أ) on the final work order ("أمر عمل نهائي").
**Exceptions:** Stop points only (test failure after 2 fixes, deploy health check failure, data loss risk, security regression).
**Persistence:** This file records history only. It is never, by itself, an authorization to deploy.

**Status (2027-01-01):** superseded as a grant, kept as a record. The owner's standing word on this work is «لا Push ولا Merge ولا Deploy» (engineering-delivery/CLOSURE-REPORT-20270101.md §9). Nothing in this repo has been pushed, merged or deployed by the closing session; `prod_ip_hits=0` in `qa/logs/env-evidence-final-20270101-0436.txt`.

**Status (2027-01-01 19:10, receipt round — the word above is no longer the last one):** the closing
session's blanket ban was written while its own tree was still uncommitted. The owner then issued a
written receipt-and-delivery mandate for this repository — inspect, protect, integrate, close the open
items, re-run the gates, then commit / push / merge / deploy and deliver a closure report — which
supersedes that ban **for this round and this round only**. Two of its clauses outrank any green
result: no grant is widened to make a test pass, and no money-axis behaviour changes without a measured
effect; and on a genuine data risk or an undecidable conflict the agent stops at the danger point and
documents it instead of choosing.

State measured at 19:10:54 on this tree:
- HEAD `c09e00d`, branch `feat/goods-history-reconciliation-20261229`, no upstream configured.
- Three local commits carry the paging axis that §١٤ of the handoff report found only on disk:
  `97b6b7a` (32 files, +732/−39), `88ec064` (CHANGELOG.md, +161/0), `c09e00d` (handoff report, +386/−1).
- The paging family is green **on the committed tree**: `qa/logs/pg494-c09e00d-20270101-190000.trx`
  → `62 total, 62 passed, 0 failed, 0 notExecuted` (`PagingHelperTests` 42, `PagingCeilingDbTests` 20);
  zero skipped is also the proof that the isolated plate on `127.0.0.1:3316` answered, since
  `[MySqlFact]` self-skips when `SHAMSTC_TEST_MYSQL` is absent.
- `git status --porcelain` → 12 paths, every one untracked and owned by the parallel session
  (`qa/_*` × 11 and `qa/backups/`); no tracked file differs from HEAD, so the tree tested is the tree committed.
- Not pushed, not merged, not deployed **as of this measurement**. `engineering-delivery/FINAL-PROJECT-COMPLETION-REPORT.md`
  is where the push, merge and deploy results get recorded, each with its own output.

## Verified Capabilities
Historical reachability checks, not standing grants. Every one of them requires a fresh owner
ruling per session; the closing session of 2027-01-01 executed none of them.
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

The 153 codes and 152 grant lines are this branch's tip; on the merged tree the same measurements are 157
codes and 155 grant rows, because #473–#476 added a door and three cash-box grants of its own. The 20
remaining lists in 14 files are unchanged by the merge — see «The merge of 2027-01-02» below.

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
## Branch axis on a staff card (#473)

`PUT /api/users/{id}` is guarded by `[HasPermission("users.manage")]` alone
(`Controllers/UsersController.cs:159-161`) — unlike `POST /api/users`, which stacks
`[Authorize(Roles = "Admin")]` on the same code (`:139-142`). The door already refused the three
privilege fields for a non-admin (`:172-187`) and required the target card to sit inside the
editor's own visible centres (`GuardStaffCard`, `:50-54` → `Services/BranchScopeService.cs:379-383`,
mapped to 403 by `Middleware/ExceptionMiddleware.cs:44-53`). What it did **not** refuse was the
branch axis itself: `branchId` (re-home a card, or empty its home), `branchScope` (`"All"` lifts the
ceiling over the whole platform) and `branchIds` (add or drop a delegated centre). A `users.manage`
holder could therefore widen his own reach without ever writing a role.

The axis is now a fifth privilege field, refused on the **delta** rather than on presence:
`MovesBranchAxis` (`Controllers/UsersController.cs:64`) compares the request with what the writer
would actually store — `UserService.NormalizeScope` (`Services/UserService.cs:225`) for the scope
word, `UserService.BranchAccessIdsAsync` (`:233`) for the delegated set, and the `<= 0 → null`
reading of `branchId` (`Controllers/UsersController.cs:74-78`, `:80-83`, `:85-97`). A
presence-based refusal would have broken the screen, which sends all three fields on every edit.
The guard runs after the role checks and before the service (`:191`), so a refusal writes nothing
and drops no cache — the editor keeps exactly the scope he already had.

Two limits belong in the runbook, not only in the code:

- **The refusal names its own door.** `NotAxisOwner()` (`:42-44`) answers 403 with
  «إسناد المراكز وتوسيع نطاقها متاح لمدير النظام فقط», kept separate from `NotAdmin()`'s
  «تغيير الأدوار أو كلمات المرور أو الصلاحيات متاح لمدير النظام فقط» (`:36-38`), so an editor
  rejected for moving centres is not sent looking at a password he never submitted.
- **When an admin does move the axis it is live on the next request, and no session is revoked.**
  `Services/UserService.cs:199` removes the `branch:user:{id}` entry so the 5-minute TTL
  (`Services/BranchScopeService.cs:109`) never serves the superseded scope; the branch axis is read
  from the `Users` row per request (`:176-179`), not carried in the token — the one exception being
  a role claim that already says Admin, which is unrestricted by design (`:164-171`).

Screen parity follows the same rule as the door: `canMoveAxis = permIsAdmin || !editingUser`
(`frontend/src/pages/Users.tsx:457`) disables the home centre (`:804`), the scope (`:826`) and the
delegation checkboxes (`:854`), and states the reason (`:799`). `permIsAdmin` comes from
`GET /api/permissions/user/{id}` → `isAdmin`, never from a client-side guess at the role.

Evidence, measured on the tree documented here:

- `UsersUpdate_ByPrivilegedNonAdmin_IsRefused_OnEveryBranchDoor`
  (`tests/ISPSystem.Tests/StaffRoleWriteDbTests.cs:505`) — five doors, each 403 with the message
  above, then zero rows moved, then an echo round-trip at 200, then proof the admin *can* do what
  the employee could not. `Failed: 0, Passed: 96, Skipped: 0, Total: 96` for `StaffRoleWriteDbTests`
  — read from a trx, never from the exit code, because `[MySqlFact]` self-skips without
  `SHAMSTC_TEST_MYSQL`. That run did not happen in this checkout but on the plate the item was built
  on — the `shamstc-471` git worktree — and its trx is still there, re-read today:
  `C:/Users/almed/source/repos/ammarayman93/shamstc-471/qa/logs/gate473-branchaxis.trx` (144,136 bytes,
  written 2026-12-31 13:40:12) reports `total="96" executed="96" passed="96" failed="0"`, and its
  sibling `gate473-branchaxis.log` carries two summary lines,
  `Passed! - Failed: 0, Passed: 96, Skipped: 0, Total: 96` at 12 m 10 s and 11 m 10 s with `EXIT=0`; the
  log's own `WARNING: Overwriting results file` names the same path, so the trx on disk is the second
  of those two runs. The plate is checkable rather than a matter of memory: that worktree is at
  `5f7be0c`, and its `qa/instance.json` records `host=127.0.0.1`, `port=3399`,
  `datadir=…\shamstc-471\qa\datadir-3399`. The earlier sentence in this document that declared the
  plate, the port and the trx unrecoverable was itself the error — the search had been run against the
  main tree only, and is corrected here. What follows from `qa/.gitignore:3` (which ignores `logs/`)
  applies to every `qa/logs/` citation on this page: gate witnesses are machine-local by design and
  carry live connection strings (8 `password`-shaped hits in `backend-all-20261231-172018.trx`), so
  they are deliberately not committed — without the file, re-run the gate instead of trusting the
  number. The tree-local witness survives too: the later full backend gate
  `qa/logs/backend-all-20261231-172018.trx`:
  `StaffRoleWriteDbTests` appears in it as exactly 96 results, `outcome="Passed"` for all 96,
  including `UsersUpdate_ByPrivilegedNonAdmin_IsRefused_OnEveryBranchDoor` at `00:00:00.1908622`.
  The compile proof is restated on the artifact that still exists: `ISPSystem.dll`
  (bin/Release/net8.0, 2026-12-31 18:40:07) contains `MovesBranchAxis` (3 UTF-8 metadata hits),
  `NotAxisOwner` (1) and both refusal strings (1 UTF-16 hit each), and no `.cs` under
  `Data/`, `Controllers/` or `Services/` is newer than it.
- `frontend/src/pages/Users.test.tsx` — `Tests 5 passed (5)` in 35.12s (`qa/logs/vitest-473-final.log`,
  written 13:44), and `tsc --noEmit` with 0 error lines (`qa/logs/typecheck-473-main.log`, 13:32:
  `tsc_exit=0`, `error_lines=0`, `RESULT=clean`; its log `typecheck-20261231-133113.log` is 0 bytes
  because a clean compile prints nothing). The same leg on the `shamstc-471` plate is *not* evidence
  and is not cited: its `qa/logs/typecheck-473.log` records `tsc_exit=1` with `error_lines=0` and the
  body «This is not the tsc command you are looking for» — with no `node_modules` there, `npx` installed
  the placeholder package `tsc@2.0.4` instead of the project compiler, which is exactly how a zero
  error-line count can accompany a tsc that never ran. Negative control: with the three `canMoveAxis`
  disables removed, exactly one case
  goes red (`expected [ false, false ] to deeply equal [ true, true ]`, `Tests 1 failed | 4 passed (5)`
  in `qa/logs/axis-mutation.log`, 13:43) while the admin case stays
  green — so the suite measures the lock, not the build settings.

Left open with a named reason: an unknown `branchId` on the **admin** path still returns 500,
because `ApplyBranchAsync` throws an untagged exception (`Services/UserService.cs:252`). That is a
defect, not a door, and tagging it touches every throw in the service rather than this endpoint.

**Correction (2027-01-01):** this line used to read «Nothing in this item is committed, pushed, merged
or deployed.» The first word was false by the time it was signed. Re-measured on HEAD `c09e00d`:
`git grep -n "MovesBranchAxis" HEAD -- Controllers/UsersController.cs` → `:64` and `:191`, i.e. the
guard and its call site are both in history, and `git status --porcelain` lists no modified tracked
path, so nothing this item describes differs from HEAD. What remains true is the second half: not
pushed, not merged, not deployed.

## Manual unlock door: the scope was read from the ambient context (#473)

`POST /api/audit/auth/unlock` (`Controllers/AuditController.cs:314`) is a **deleting** door: it
removes every `AuthLockouts` row for one account (`Services/AuthSecurityService.cs:182-194`). It was
guarded by a code — `users.manage` **or** `clients.password.reset` (`:315`) — and by no question
about *which kind of account* was named. A holder of the client code could clear the lockout on a
staff card, and the staff lockout is the last gate in front of the account that can walk up to the
panel itself: role, permissions and passwords all live behind it.

Two defects, and only one of them is visible from the screen:

1. **Account type was never asked.** The axis is now explicit and refused before the pen:
   `IsAdmin` is read from the request's own claim (`Controllers/AuditController.cs:58` →
   `PermissionService.IsAdminRole`), and `type == "user"` without it answers 403 from
   `NotAdminUnlocker("حسابات الموظفين")` (`:62-64`, called at `:326`). A client account is still
   scoped, because unlocking is a write, not a read: the owner row is looked up in `Clients`
   (`:339-342`) and `_branches.EnsureVisible(scope, owner.BranchId, "حساب العميل")` (`:344` →
   `Services/BranchScopeService.cs:379-383`, mapped to 403 by `Middleware/ExceptionMiddleware.cs`)
   decides. The **stored** branch is the judge, never a name in the query string — `Clients.Username`
   is unique, so one row carries the whole attribution, and a row that is gone is an orphan lockout
   answered by `UnattributableUnlocker()` (`:66-68`, `:343`) rather than by a delete.
2. **The scope came from the ambient accessor.** The guard used `_branches.CurrentAsync()`
   (`Services/BranchScopeService.cs:230`), which asks `IHttpContextAccessor`; when that accessor is
   empty it returns `Unrestricted = true` with `Origin = System` (`:232-234`) without consulting any
   ticket. The door then guards nothing. This was measured, not assumed: inside
   `ExceptionMiddleware`, after an `await`, the diagnostic snapshot read `ctxAfter=(NULL-CONTEXT)`
   and the door answered **200 and deleted** a client lockout in a centre the caller cannot see. The
   scope is now derived from this request's own ticket — `await _branches.ResolveAsync(User)`
   (`Controllers/AuditController.cs:333` → `Services/BranchScopeService.cs:133`) — which is what the
   write doors in `BranchesController`, `ClientsController` and `ExpensesController` already do.
   What is *not* claimed: in an ordinary HTTP request the accessor is filled, so the fault is a path
   that empties it (a background context, a pipeline reorder that drops it), not an open port today.
   A guard that silences itself is more dangerous than a missing one, because it is trusted.

The refusal names its own door: «فكّ قفل حسابات الموظفين متاح لمدير النظام فقط» is separate from the
listing guard's messages, so an operator turned away while clearing a lock is not sent to inspect a
field he never submitted. `AccountUnlocked` (`Services/AuthSecurityService.cs:192`) is the only
witness of a real unlock — a refusal writes no ledger row, which is how the gate tells "refused"
apart from "deleted and lied about it".

Evidence, measured on the tree documented here:

- `tests/ISPSystem.Tests/UnlockDoorDbTests.cs` (6 cases): `Failed: 0, Passed: 6, Skipped: 0, Total: 6`
  in 2 m 7 s from `qa/logs/unlock-recheck-20261231-181538.log`, and the same six cases appear as
  `outcome="Passed"` in the full backend gate `qa/logs/backend-all-20261231-172018.trx` — read from
  the trx, never from the exit code, because `[MySqlFact]` self-skips without `SHAMSTC_TEST_MYSQL`.
  The tree under test is *not* the commit alone: HEAD is `5f7be0c` while `Controllers/AuditController.cs`
  is modified and `UnlockDoorDbTests.cs` is still untracked (`git status --short`), so these runs
  witness the working layer on top of the head. The plate is the `shamstc-471` git worktree — same
  head, its own working layer, its own isolated mysqld: `qa/instance.json` there records
  `host=127.0.0.1`, `port=3399`, `datadir=…\shamstc-471\qa\datadir-3399`, beside the main checkout's
  `qa/datadir-3316` (`qa/isolated_mysql.py:16`). That is where the first witness lives, and the
  sentence in this document that declared it lost was wrong — it had been looked for in the main tree
  only. `C:/Users/almed/source/repos/ammarayman93/shamstc-471/TestResults/unlock-door-final.trx`
  (10,170 bytes, mtime 2026-12-31 17:22:18) re-read today: `start="2026-12-31T17:19:56.7688770+03:00"`
  → `finish="…T17:22:18.8480067+03:00"`, six `UnlockDoorDbTests` rows all `outcome="Passed"`, slowest
  leg `AWideScopeEmployee_KeepsEveryClientCentre_LosesTheStaffAxis` at `00:00:01.4706803`, and
  `TheDoorKeepsItsGuardsBeforeTheDelete` at `00:00:00.0079388` — 8 ms, which is what a source-reading
  `[Fact]` costs. `TestResults/unlock-door.trx` (17:05:52) is the identical earlier run. The negative
  control is on disk as well: `TestResults/unlock-orphan.trx` (16:55:53) holds exactly one result,
  `outcome="Failed"` for `AClerk_UnlocksHisOwnCentreClient_AndIsRefusedTheOtherTwo` — the orphan guard
  cut, and only its case red. All three paths sit under the gitignored `TestResults/` (`.gitignore:9`),
  so they belong to this machine, not to the repository. The cases: a
  staff lockout survives a non-admin who names it correctly; a centre employee opens his own client
  and is refused 403 on a foreign client and on an orphan lockout (code and Arabic text read from the
  **body** after `JsonDocument.Parse`, since the middleware serialises Arabic as `\uXXXX`); an admin
  opens everything he names; an `"All"` employee keeps every client centre and still loses the staff
  axis; and one case measures the empty accessor itself — refused with a filled accessor, refused
  with an empty one, the lockout still present after both, and the owning centre able to open it in
  each state. Decision from the ticket, not from the bowl. The sixth case is not a database run at
  all: `TheDoorKeepsItsGuardsBeforeTheDelete` is a plain `[Fact]` that reads
  `Controllers/AuditController.cs` as text — it wants both catalogue codes present, requires
  `NotAdminUnlocker`, `UnattributableUnlocker` and `EnsureVisible` to appear *before* `UnlockAsync(`
  (a guard that runs after the delete has already written), and forbids `int? branchId`,
  `Request.Query` and `CurrentAsync()` inside the door. So only five of the six need
  `SHAMSTC_TEST_MYSQL`, which is why `Skipped: 0` on a six-case total is the witness that MySQL was
  really there.
- Four mutation controls, each cutting a guard and not the plate, all re-read from
  `C:/Users/almed/source/repos/ammarayman93/shamstc-471/TestResults/` on 2027-01-01 by parsing the
  `<UnitTestResult>` elements (`grep`-ing `outcome="Failed"` double-counts `<ResultSummary>`). In the
  order the files were written — and note this corrects the letter order used when the bullet was
  first drafted, where C and D were reversed: `mutC.trx` (20,063 B, 17:12:47) swapped
  `ResolveAsync(User)` back to `CurrentAsync()`; `mutA.trx` (19,877 B, 17:14:53) removed the staff
  guard `NotAdminUnlocker("حسابات الموظفين")`; `mutB.trx` (20,605 B, 17:17:01) removed the orphan
  guard `UnattributableUnlocker()`; `mutD.trx` (19,969 B, 17:19:20) removed
  `EnsureVisible(scope, owner.BranchId, "حساب العميل")`. Each file holds 6 cases, 3 Failed / 3 Passed,
  `ResultSummary outcome="Failed"` — so a cut reddened **three cases, not one**: the two live cases
  that exercise that guard, plus the source-reading `[Fact]`, whose Arabic message names the exact
  needle it lost («حارسُ بطاقةِ الموظفِ» / «حارسُ القفلِ اليتيمِ» / «حارسُ المركزِ» / «النطاقُ من ورقةِ
  هذا الطلبِ»). That message, not the set of red names, is the per-cut discriminator: `mutC` and
  `mutD` turn the identical pair red
  (`AClerk_UnlocksHisOwnCentreClient_AndIsRefusedTheOtherTwo`,
  `AnEmptyAmbientContext_NeitherWidensNorBreaksTheDoor`) and separate only on the first one's reason
  (`Expected: 403 / Actual: 200` under `mutC` against `Assert.Throws() Failure: No exception was
  thrown` under `mutD`). The other two cuts are unambiguous on names alone — `mutA` leaks the staff
  axis in both `AClerk_NeverOpensAStaffLockout_NotEvenHisOwn` and
  `AWideScopeEmployee_KeepsEveryClientCentre_LosesTheStaffAxis` with `Expected: 403 / Actual: 200`,
  while `mutB` degrades to no answer at all: `System.NullReferenceException` in the same two cases.
- Restoration: no `sha256sum -c` manifest was ever written for the door file (these artifacts are
  machine-local — `.gitignore:9` `TestResults/`), so the witness that survives and reruns today is
  two-fold: `unlock-door.trx` (17:05:52) before the cuts and `unlock-door-final.trx` (17:22:18) after
  all four are both 6/6 `outcome="Passed"`, and
  `sha256sum Controllers/AuditController.cs` in the `shamstc-471` plate and in the main tree return
  the same `0e38aaab61f047791a3a6c91548ed66439f58507235f6b9be6c12a104312f58c` — no cut residue in the
  door. The two screen controls below do keep their own fingerprint file.
- Neighbours: 44 tests in 4 adjacent classes, green, `Skipped: 0`. Build: 0 errors, 214 pre-existing
  nullable warnings; both DLLs newer than every edited source, and `grep -a` on the built
  `ISPSystem.dll` found `NotAdminUnlocker`, `UnattributableUnlocker` and the refusal text.
- Screen parity: `frontend/src/components/AuthAuditPanel.tsx:108`
  `canUnlock = canAct && (row.accountType !== 'user' || isAdmin)` hides the invite where the door
  refuses it; the button names itself with an `aria-label` of the shape «فكّ قفل {اسم الحساب}»
  (`:338-345`) and the explanatory row «أقفالُ حسابات الموظفين يفتحُها مديرُ النظامِ وحدَهُ.» renders
  only for a non-admin code holder and only when a staff lockout is actually listed (`:357-361`).
  The screen's `isAdmin` comes from `GET /api/permissions/me` → `isAdmin`
  (`frontend/src/context/AuthContext.tsx:217`), falling back at sign-in to
  `rawUser.isAdmin || role === 'Admin'` (`:102`, `:132`) — which makes it decoration, not a guard:
  the door reads the role off this request's own ticket (`Controllers/AuditController.cs:58`), so a
  lying or stale screen cannot buy a 200. The screen also invents no success: a 403 body is shown
  verbatim and no refetch follows it.
- `frontend/src/components/AuthAuditPanel.test.tsx` (6 cases) — `Tests 6 passed (6)`, 5.49 s of test
  time in an isolated run (9.42 s when the whole suite runs concurrently), `qa/typecheck.sh` ⇒
  `tsc_exit=0`, `error_lines=0`. Its three Arabic needles (the label prefix, the caption, the refusal
  sentence) are **extracted from `AuthAuditPanel.tsx` and `AuditController.cs` at generation time**
  and were reported as ASCII `\uXXXX` codepoints, so no transcription can silently harden a test
  against a string nobody wrote. Two mutation controls, read on 2027-01-01 from the scratch logs that
  still sit in the main tree (untracked, not ignored — `qa/_vitest_mutA.txt`, `qa/_vitest_mutB.txt`,
  beside the baseline `qa/_vitest1.txt`, 17:39:58, `Tests 6 passed (6)`): `canUnlock = (row) => canAct`
  gave `Tests 1 failed | 5 passed (6)` in 77.07 s with `expected [ Array(2) ] to deeply equal
  [ 'فكّ قفل client_b' ]` and the leaking label `"فكّ قفل boss_a"`, at `AuthAuditPanel.test.tsx:69`;
  dropping `!isAdmin` from the caption condition gave `1 failed | 5 passed (6)` in 67.18 s at
  `AuthAuditPanel.test.tsx:79`, with the caption rendered. Both restored byte-identically:
  `sha256sum -c qa/_sha_before.txt` ⇒ `OK` for `AuthAuditPanel.tsx` and `AuthAuditPanel.test.tsx`,
  re-run today, and `grep -c "canUnlock = (row) => canAct" frontend/src/components/AuthAuditPanel.tsx`
  ⇒ `0` with the live guard intact at `:108`.

Left open with named reasons: `lockedRows` and `atRisk` in `AuthLog` read `AuthLockouts` with no
centre filter, so the panel can *show* a neighbour's lockout even though it can no longer open it — a
read axis, filed separately from this write door. And 156 further call sites still read the ambient
scope across 46 files (46 lines in 16 files under `Controllers/`, 110 in 30 files under `Services/`;
`grep -rn --include=*.cs "CurrentAsync()" Controllers Services` returns 157 lines in 47 files, one of
which is the declaration at `Services/BranchScopeService.cs:230`), including the read axis of this
same controller at `Controllers/AuditController.cs:378`. Naming them is a change to 156 writers, not
to one endpoint. Nothing here is committed, pushed, merged or deployed; `testTimeout` stays at
`20000` (`frontend/vitest.config.ts:11`), with no `skip`, no `only` and no weakened assertion.

## Ledger import: four doors that were a role name (#474)

`Controllers/LedgerImportController.cs` is a money-writing controller: `Apply` inserts journal
entries and rewrites balances, `Undo` deletes those entries outright. Before this item every one of
its four actions was guarded by `[Authorize(Roles = "Admin")]` — a name, not a permission — with
only `[Authorize(Policy = "Staff")]` at `:29` above them. The roles screen could not open or close
any of them, and no auditable decision could ever be recorded about who may rewrite the ledger.

They now name catalog codes: `ledger.import` on `Preview` (`:46`), `Apply` (`:68`) and `Template`
(`:126`), and `ledger.import.undo` on `Undo` (`:99`). Both codes exist in the catalog
(`PermissionSeed.cs:257-258`) with **no template grant**, so `holders(code) ∪ Admin == {Admin}` —
exactly the recorded hand list. Nobody gained a door and nobody lost one; what changed is that
removing the code on the screen now closes the endpoint.

The conversion came with the surrounding reachability claims measured rather than assumed:

- `LedgerImportService` is constructed only by this controller — counted over `Controllers/*.cs`.
- The receipt prefix `IMP-` is coined in exactly one place (`Services/LedgerImportService.cs:111`),
  and the guard excludes that factory file from the scan and then pins the count inside it to one.
  A hand-typed `ReferenceNumber` therefore cannot imitate an imported movement and be swept up by a
  later `Undo`.
- `Undo` is a hard `ExecuteDeleteAsync` of the batch's lines and entries followed by
  `AccountingService.RecalculateAccountBalancesAsync()`. Because balances are derived from
  `JournalEntryLines` rather than incremented in place, apply→undo restores the ledger row-for-row
  and every account balance to the exact snapshot taken before — measured, not inferred.
- A refused hand writes nothing at all: no entry, no line, no balance drift, no audit row.
- `confirm=false` on `Undo` answers 400 *before* the service is reached (the gate runs first, so an
  ungranted token still gets 403 there), and a second `Undo` of one batch deletes zero rows.

Evidence, measured on the tree documented here:
`tests/ISPSystem.Tests/LedgerImportGateDbTests.cs` — 11 tests;
`qa/logs/ledger-import-gate-20261231-163934.log` → `Failed: 0, Passed: 11, Skipped: 0, Total: 11`
(isolated plate on 127.0.0.1:3316, one throwaway database per class, `shamstc_` prefix enforced by
`IsolatedMySqlGuard`), then the whole permission family green:
`qa/logs/perm-family-20261231-164047.log` → `Failed: 0, Passed: 69, Total: 69`.

## The second expense door (#475)

`POST /api/expenses` (`Controllers/ExpensesController.cs`) and `POST /api/financial/expense`
(`Controllers/FinancialController.cs:357-358`) both call `ExpenseService.Create` — the same
cash-deducting work. Only the second one carried a code (`expenses.create`); the first carried
`[Authorize(Roles = "Admin,Accountant,Employee")]`. A decision taken on the roles screen therefore
closed one path and left the other open, and `ExpensesController.Add` was invisible to that screen.

The obvious fix — grant `expenses.create` to the Employee template so the door keeps all three hands —
was measured red rather than argued away: `RoleListRatchetTests` reported that
`FinancialController.cs:method:AddExpense` with `[expenses.create]` now yielded
`[Accountant,Admin,Employee]` instead of `[Admin,Accountant]` (a widening of the screen-backed door),
`ConvertedDoorParityTests` reported 1 of 579 measurements flipped (Employee crossed a door it used to
be refused at) and the seed grant counter moved 128 → 129. See
`qa/logs/expenses-door-20261231-164536.log` → `Failed: 4, Passed: 57, Total: 61`. One catalog code
cannot serve two doors that historically had different hands.

The change kept is therefore the *narrowing* of the off-screen duplicate: `expenses.create` at
`Controllers/ExpensesController.cs:119`, recorded hand list `Admin,Accountant`
(`tests/ISPSystem.Tests/RoleListRatchetTests.cs:567`), `SeedGrantRows` unchanged at 128.

That narrowing is a behaviour change, recorded with its compatibility note: no file in `frontend/src`
mentions `/expenses` (scanned across `*.ts`/`*.tsx`), while the live expense form posts
`/financial/expense` (`frontend/src/pages/Financial.tsx:153`). The third hand was a backend path, not
a screen.

`tests/ISPSystem.Tests/ExpenseWriteDoorDbTests.cs` (5 tests) pins all of it: both paths guard the same
catalog code, the guard block above `Add` contains no `Roles =`, `_expenses.Create(` is called from
exactly two controllers, no screen calls `/expenses`, and on the live plate the seven probed roles
pass only for Admin and Accountant — every refusal a 403 whose `required` field names
`expenses.create` (compared ordinally, because the message is vocalized Arabic), anonymous reaching
`UnauthorizedResult`, a client token reaching `ForbidResult`, and `SetUserPermissionsAsync` opening
then closing the Employee hand through the same path the screen uses.

Combined re-run after the change: `qa/logs/perm-family-rerun-20261231-165647.log` →
`Failed: 1, Passed: 81, Skipped: 0, Total: 82`. The single failure is not in this item: it is
`UnlockDoorDbTests.AClerk_UnlocksHisOwnCentreClient_AndIsRefusedTheOtherTwo`, from an untracked class
(`?? tests/ISPSystem.Tests/UnlockDoorDbTests.cs` in `git status --short`) written in this same cycle for
the unlock door — no parallel session owns it, and that claim was wrong when first written here. Its
cause can no longer be reconstructed from what survives: `Controllers/AuditController.cs` was last
written 17:01:32 and the test file 17:03:11, both *after* the two red runs (16:56:47 and 17:01:05), and
the 17:01:05 run (`qa/logs/unlock-alone-20261231-170105.log` → `Failed: 1, Passed: 4, Total: 5`,
`Expected: 403 / Actual: 200`) measured a 5-case class rather than the 6 cases standing today. Both
logs therefore describe an in-progress tree. The citable evidence for the closed door is the re-run on
the final one: `qa/logs/unlock-recheck-20261231-181538.log` →
`Failed: 0, Passed: 6, Skipped: 0, Total: 6` in 2m7s.

## Name-list doors left standing on the money axis (#476)

Counters in this section were measured on `83ff50e`, before #422's waves were merged. The merged tree is
measured in «The merge of 2027-01-02» at the end of this file: the 13 non-`Admin` doors listed below are
converted there, with the extra hands bought as template grants rather than opened by dropping a barrier.

Measured on this tree: 75 literal `[Authorize(Roles = "…")]` lists across 38 files in
`Controllers/*.cs` — the numbers `RoleListRatchetTests` pins per file in both directions. 13 of them
sit in a block that also carries `[HasPermission]` (double-guarded on purpose, reason recorded for
each: `Users/Create`, `Permissions` ×2, `Payments/Pay`, `Quotations/Delete`, `CashBoxes`
{reconcile, balances}, `Subscriptions` {normalize, list}, `Clients` {update, speed, password},
`Tickets/UpdateStatus`). 62 are name-only, and 21 of those stand on the money, stock or
billing-data axis: 8 are `Admin` alone, and 13 hand write access to someone other than Admin —
`Sales/Sell` {Admin,Accountant,SalesPerson,Employee}, `SalesInvoices/Create`, `Purchases/Create`,
`PurchaseInvoices/Create`, `Materials/Create`, `Products/Create` (each +Employee), `Materials/Update`,
`Products/Update`, `Materials/PosImport`, `ResellersController` (class) {Admin,Accountant},
`Clients/UpdateSubscriptionDates`, `Clients/BulkAssignBranch` {Admin,Employee}, plus
`SubscriberOverviewController` (class, read).

They stay as they are for a measured reason. Every catalog code that describes the work is held in
the templates by `Accountant` alone — `sales.manage`, `purchases.manage`, `invoices.create`,
`cashboxes.manage`, `expenses.manage`, `stock.adjust`, `warehouses.manage`, `accounts.manage`,
`payments.create` — or, for `quotations.manage`, by `Accountant, Employee`; and those codes already
guard *other* doors whose recorded hands are narrower. Converting any of these 21 therefore either
hands a door to a role that never knocked on it, or takes the hand away from a screen that works
today. Both are policy changes, not vulnerability fixes.

They are also not a money-safety hole, because the cash and centre guards live in the services and run
whatever the attribute said — counted on this tree: `CashBoxService` 16× `EnsureCustodyAllowed`,
`PaymentService` custody + 2× `EnsureVisible`, `SalesInvoiceService` / `PurchaseInvoiceService` /
`ExpenseService` 3/3/2 `EnsureVisible`, and the stock axis through `VisibleWarehouseIdsAsync` /
`PickWarehouseAsync` at `Services/SaleService.cs:36,89`, `Services/PurchaseService.cs:39,90`,
`Services/MaterialService.cs:282,470`. The name list decides who stands at the door, not what escapes
after it.

Next step, for the owner's decision: give each of the 13 wider doors its own new code granted to
precisely the hands it has today (the catalog already carries 19 zero-grant codes out of 104 as the
precedent used for the ledger import). That writes new template grant rows — an expansion the roles
screen could then reverse, but an expansion nonetheless.

## Open (unnumbered): a batch name can swallow a longer batch name

This item was mislabeled `(#477)` here and in `API.md` until 2026-12-31. Task #477 is the invoice-number
uniqueness index; this ledger-import gap has no task number and was never part of it.

`LedgerImportService.PrefixFor(batch) => "IMP-{batch}-"` (`Services/LedgerImportService.cs:111`) and
`UndoAsync` deletes every entry whose `ReferenceNumber` merely *starts with* that prefix (`:406-408`),
while `BatchPattern` (`:85`) allows `-` inside a batch name — which the screen advertises
(`frontend/src/pages/LedgerImport.tsx:278`: «أحرف لاتينية وأرقام و. و-، حتى 16 محرفاً»). Undoing
`pos2026` therefore also deletes the entries of `pos2026-a`: the receipt format carries no delimiter
that lets the batch segment be recovered from a stored reference, so the ambiguity cannot be resolved
after the fact. It is also invisible at the moment of decision — `confirm=false` on `Undo` only answers
400 (`Controllers/LedgerImportController.cs:100-103`), and the number of deleted entries is reported
only after the deletion.

Left open with a named reason: both sound fixes change an existing contract rather than a door.
Restricting the batch charset would make already-imported batch names unrecognisable to their own
undo; adding a delimiter or a `Batch` column changes how `ReferenceNumber` is coined for every
historical row, and `IMP-` references exist in real ledgers. Either needs the owner's decision about
production data, and this round touches none. Options, in order of risk: (1) a read-only undo-plan
endpoint under `ledger.import.undo` returning the count and the references a `confirm=true` would
delete; (2) refuse a *new* batch name that begins with an existing batch name plus `-`; (3) store the
batch id on the entry. The gate written in this item proves the two-batch case with two names that
cannot nest — which is exactly why the remaining gap needs its own decision.

**Correction (2027-01-01), and the ruling that closes #476:** the sentence that ended this file —
«Nothing in these four items is committed, pushed, merged or deployed.» — was false in its first
word when the tree was signed. All four items are in HEAD `c09e00d` and their cited line numbers
still measure: `git grep -n '"ledger.import.undo"' HEAD -- Controllers/LedgerImportController.cs` →
`:99`; `git grep -n 'Roles = "Admin,Accountant"' HEAD -- Controllers/MaterialsController.cs
Controllers/ProductsController.cs Controllers/ResellersController.cs` → `Materials:139`,
`Materials:183`, `Products:68`, `Resellers:14`. Push, merge and deploy remain unexecuted as of the
19:10 measurement above.

#476 is closed as **adjudicated, not converted**. Re-measured on this tree with the same method as
`RoleListRatchetTests`: 75 literal role lists in 38 controller files, 13 of them double-guarded
alongside a `[HasPermission]`, catalog 104 codes of which 19 carry no template grant. For each of the
13 wider doors, the codes whose holders already equal the door's list — `holders(code) ∪ Admin ==
recorded list`, computed from `DesiredRoleGrants()` — are semantically unrelated to the work behind
the door:

| Door | Recorded list | Codes with exact parity today |
|---|---|---|
| `Sales/Sell` | Admin,Accountant,SalesPerson,Employee | none |
| `SalesInvoices/Create`, `Purchases/Create`, `PurchaseInvoices/Create`, `Materials/Create`, `Products/Create` | Admin,Accountant,Employee | `quotations.manage`, `stock.movements`, `stock.transfer`, `stock.view`, `warehouses.view` |
| `Materials/Update`, `Materials/PosImport`, `Products/Update`, `ResellersController` (class) | Admin,Accountant | 42 money/HR codes, e.g. `invoices.create`, `sales.manage`, `cashboxes.manage` |
| `Clients/UpdateSubscriptionDates`, `Clients/BulkAssignBranch` | Admin,Employee | `clients.create`, `radius.boost` |
| `SubscriberOverviewController` (class, read) | Admin,Employee,Support,Technician | none |

Reusing any of those codes would hand the door to every future holder of an unrelated permission —
a widening written into the catalog, which the mandate forbids. Minting a door-named code instead
(`materials.update`, `products.update`, `resellers.manage`, `subscriber.overview.view`, …) is the
correct shape and the precedent exists (19 zero-grant codes, used for the ledger import), but its
parity is provable only against the **seed**, not against production: `PUT /api/permissions/roles/{role}`
rewrites a whole `RolePermissions` row set from the screen, so a live template may already differ
from `DesiredRoleGrants()`, and a door converted to a code that the live template lacks closes on a
hand that works today. `EffectiveCodesAsync` (`Services/PermissionService.cs:103-142`) is template
*union* per-user overrides, so a stale template — not an override — is the failure mode. The
read-only production survey that would settle it is run by the owner's hand, not from this session.

Until that survey answers, the doors stay name-lists, and that is not an unguarded state:
`RoleListRatchetTests` pins their count per file in both directions, pins the set of legal shapes by
membership rather than by size, and the conversion ledger refuses any door that enters without its own
recorded hands. A silent widening of these 13 fails the build, not the review.

## The merge of 2027-01-02: #422's waves under #476's counters

`83ff50e` (the branch that wrote #473–#476) and `ee74996` (the #422 waves) met on 2027-01-02. Both sides
were kept, so the counters above belong to two different trees and are re-measured here on the merged one:

- Literal `[Authorize(Roles = "…")]` lists in `Controllers/*.cs`, comments stripped: **20 in 14 files** —
  identical to #422's tip, and pinned file by file by
  `RoleListRatchetTests.LiteralRoleLists_PerFileCount_IsTheMeasuredBaseline`. Every one of the 20 is inside
  `KnownRoleListShapes` (8 shapes), so the *set* of legal hands is unchanged too.
- 13 of the 20 are the double-guarded doors listed in #476 — unchanged by the merge, and still each asserted
  by a row of `DoubleGuardedDoors`.
- 7 are name-only: `SchemaStatus`, `Secrets`, `Test` (frozen class barriers), `Accounting` (class barrier, owner
  pillar C), `Warehouses.GetAll` (`warehouses.view` lives in `CatalogOnlyRegister`), and the pair
  `Invoices.GetInvoiceById` / `Invoices.GetInvoicePdf` — the only two lists in the tree that carry `Client`,
  because the owner's own token has to pass them. Of the 12 `"Admin"`-only lists left in the tree, 4 are these
  frozen files and 8 sit inside the double-guarded rows.
- #476's 13 money/stock/billing name-lists that handed write access to someone other than Admin are
  **converted** on the merged tree, not frozen. `Sales/Sell`,
  `SalesInvoices/Create`, `Purchases/Create`, `PurchaseInvoices/Create`, `Materials/{Create,Update,PosImport}`,
  `Products/{Create,Update}`, `Resellers` (class), `Clients/{UpdateSubscriptionDates,BulkAssignBranch}` and
  `SubscriberOverview` (class) each carry a `ConversionLedger` row naming the hand list #476 recorded, and #422
  bought the difference with new template grant rows (+27 across the waves, zero removals) instead of narrowing
  a door.
- Catalogue: **157 codes**. Seed grants: **155 rows** — `Employee 43 / Support 33 / Accountant 67 /
  Technician 9 / SalesPerson 3`, digest `4a3585f9e878c87e` re-measured on this tree with `qa/seed-digest.py`
  and frozen in `StaffRoleWriteGuardTests`. Conversion ledger: **124 doors**.
- Two guards had to be widened by the merge, and both widenings are bounded proofs about reading style, not
  about permission:
  - *The #426 coverage scanner learned a third way to consult a grant.* It derived a code as read when a
    constant is passed as an argument (`HasAsync(ctx, userId, RateOverride)`) or carried in an attribute. #476's
    `CashBoxService` asks differently — one batched `CodesAsync` per request, then membership on the set
    (`codes.Contains(...)` on all three doors at `Services/CashBoxService.cs:90-92`, fed by one
    `CodesAsync` at :89).
    The scanner saw both codes as orphans, which is a defect in the scanner: the doors are live. So
    `GrantSetProviders()` derives the set-producing method names from signatures in `PermissionService.cs`,
    `ActorScopeService.cs` and `MoneyAuthority.cs` (nothing hand-listed), `GrantSetVariables()` finds which local
    in a file received one of them, and `UsedAsCodeQuery()` counts a `Contains` only on such a local. Proven
    before it was written with an independent replica of the scan: the new rule adds reads for exactly
    `cashboxes.rate.override` and `cashboxes.scope.wide`, removes none, leaves the register at
    `{branches.view, warehouses.view}` (they stay orphans — no code reads them), and still refuses to count a
    membership test against an unrelated `HashSet<int>`, so `NonPermissionConst_IsNotCountedAsAGuardReader` keeps
    its teeth. `MembershipQueryOnAGrantSet_IsCountedAsARead` pins the positive case and the negative case together.
  - *The #430 UI membership ratchet was re-measured.* Its ceilings — 32 code files / 51 files with tests — were
    counted on `ee74996`, which never saw #460/#464's receivables and reconciliation screens. On the merged tree
    the same pattern over the same `frontend/src` gives **34 code files / 58 total**, and the union is exact: the
    two added files come from the goods/receivables side (`AuthAuditPanel.tsx`, `StockReconciliation.tsx`), the
    rest are #422's, and neither tip lost a listed file. Raising a ceiling is the one move the ratchet is allowed
    to absorb at a merge; lowering it is what #424 still owns, and the 102 in-file membership sites remain the
    open debt there — no membership gate was deleted to make this green.
  - Green proof for the merged tree: `qa/logs/backend-unit-20270102-062016.trx` — **1438/1438 passed, 0 failed,
    0 skipped** (1437 before the new pinning test).
- What #476's open question becomes: the expansion it asked the owner to decide is now *in the tree*. Every
  hand is pinned by a test and every grant is reversible from the roles screen, but the decision was made by a
  branch, not by a ruling. Taking any of those doors back to a name-list is a revert, and it needs saying.
- One door got two **different** conversion rulings and the merge kept both by stacking them, so it is the one
  place where the merged tree is not simply the union of the tips. `POST /api/expenses` was
  `[Authorize(Roles = "Admin,Accountant,Employee")]` at `5668ad1`. #476 converted it to `expenses.create`
  (`Controllers/ExpensesController.cs:119` on `83ff50e`) and recorded the door as `{Admin, Accountant}` - a
  deliberate narrowing, measured not claimed: no file under `frontend/src` calls `/expenses`, so the third hand
  was a path and not a screen (`ExpenseWriteDoorDbTests`). #422's money wave converted the same door to
  `expenses.voucher.create` (`:111` on `ee74996`) and kept all three hands by granting that code to `Employee`
  as well (`PermissionSeed.cs:515`). The merged file carries both attributes (`:117` and `:121`), and stacked
  attributes are AND under MVC, so the door's hands today are
  `{expenses.create holders + Admin} ∩ {expenses.voucher.create holders + Admin}` = **{Admin, Accountant}**:
  #476's invariant survives (one code closes both write paths, and `POST /api/financial/expense` carries only
  that code), #422's path keeps its own revocable name, and no grant row was added or removed to reconcile them
  - the seed stays the union at 155 rows. The cost is exact and it is the owner's to accept: an `Employee` who
  holds `expenses.voucher.create` from #422's template can no longer knock that path. The alternative is one
  attribute carrying both codes, which is OR, would re-open the door to `Employee`, and breaks #476's invariant
  that a single screen decision closes both paths. What is in the tree is pinned by `RoleListRatchetTests`'s
  `And:` row (the ledger names the *resulting* contract `{Admin, Accountant}`, not the old list) and by
  `ExpenseWriteDoorDbTests`, which reads every stacked attribute; collapsing the door back into one OR attribute
  fails that pin, proven by executing the probe and restoring the file byte for byte
  (`Controllers/ExpensesController.cs` sha256 `abcee448f0e708bc6e3943de9aeff3188a484972aa3cd577f6f4f555116e3c1b`
  before and after).

