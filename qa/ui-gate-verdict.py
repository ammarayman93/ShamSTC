#!/usr/bin/env python
# Read-only: holder-based verdict of Layout menu gates vs the page's own GET doors.
# For each menu entry: which templates SEE the entry, and which templates PASS each coded GET
# the page fires. Two defects: "sees-but-refused" and "hidden-but-allowed".
# Usage: PYTHONIOENCODING=utf-8 python qa/ui-gate-verdict.py
import re, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)

TEMPLATES = ["Employee", "Support", "Accountant", "Technician", "SalesPerson"]

t = re.sub(r"//[^\n]*", "", open(os.path.join(ROOT, "PermissionSeed.cs"), encoding="utf-8").read())
region = t[t.index("DesiredRoleGrants"):]
region = region[: region.index("SyncRolePermissions")]
holders = {}
for m in re.finditer(r'\["(\w+)"\]\s*=\s*new\[\]\s*(\{[^}]*\})', region, flags=re.S):
    holders.setdefault(m.group(1), set()).update(re.findall(r'"([^"]+)"', m.group(2)))


def who(codes):
    """templates holding any of codes (empty codes -> open to all staff)."""
    if not codes:
        return set(TEMPLATES)
    return {r for r in TEMPLATES if codes & holders.get(r, set())}


lay = re.sub(r"//[^\n]*", "", open(os.path.join(ROOT, "frontend", "src", "components", "Layout.tsx"), encoding="utf-8").read())
gates = []
for m in re.finditer(r"\{\s*path:\s*'([^']+)'([^}]*)\}", lay):
    pm = re.search(r"permissions:\s*\[([^\]]*)\]", m.group(2))
    gates.append((m.group(1), [c for c in re.findall(r"'([^']+)'", pm.group(1))] if pm else [],
                  "adminOnly: true" in m.group(2)))

out = subprocess.run([sys.executable, os.path.join(HERE, "list-ui-doors.py")], capture_output=True, text=True, encoding="utf-8")
blocks = {}
for blk in out.stdout.split("\n\n"):
    m = re.match(r"(/\S*)\s+gate=\[([^\]]*)\]", blk.strip())
    if m:
        blocks[m.group(1)] = blk

flags = 0
for path, codes, admin in gates:
    blk = blocks.get(path, "")
    gets = {}
    for line in blk.splitlines():
        mm = re.match(r"\s+(\S+)\s+GET\s+(/[\w\-]+/\w+)\s+codes=\[([^\]]*)\](.*)", line)
        if mm:
            gets[mm.group(1)] = {c for c in mm.group(3).split(",") if c}
    seers = set(TEMPLATES) if (not codes and not admin) else set()
    if codes:
        seers = who(set(codes))
    if admin:
        seers = set()
    if not gets:
        continue
    allowed = set.intersection(*[who(c) for c in gets.values()]) if gets else set()
    stranded = seers - allowed
    hidden = allowed - seers
    if stranded or hidden:
        flags += 1
        print("%-22s gate=%-40s" % (path, ",".join(codes) or ("ADMIN" if admin else "-")))
        for u, c in sorted(gets.items()):
            print("    GET %-44s codes=[%s] ok=%s" % (u, ",".join(sorted(c)), sorted(who(c))))
        if stranded:
            print("    SEES-BUT-REFUSED: %s" % sorted(stranded))
        if hidden:
            print("    HIDDEN-BUT-ALLOWED: %s" % sorted(hidden))
print("\nflagged menu entries: %d of %d" % (flags, len(gates)))
