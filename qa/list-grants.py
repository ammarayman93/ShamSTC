#!/usr/bin/env python
# Read-only: which catalog templates hold which codes (role -> codes), from PermissionSeed.cs.
# Usage: PYTHONIOENCODING=utf-8 python qa/list-grants.py [code ...]
import re, os, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
t = re.sub(r"//[^\n]*", "", open(os.path.join(ROOT, "PermissionSeed.cs"), encoding="utf-8").read())
region = t[t.index("DesiredRoleGrants"):]
region = region[: region.index("SyncRolePermissions")]

grants = {}
for m in re.finditer(r'\["(\w+)"\]\s*=\s*new\[\]\s*(\{[^}]*\})', region, flags=re.S):
    role = m.group(1)
    codes = re.findall(r'"([^"]+)"', m.group(2))
    grants.setdefault(role, set()).update(codes)

want = sys.argv[1:]
if want:
    for c in want:
        print("%-34s held by: %s" % (c, ", ".join(sorted(r for r, s in grants.items() if c in s)) or "NO TEMPLATE"))
else:
    for r in sorted(grants):
        print("%-14s %d" % (r, len(grants[r])))
