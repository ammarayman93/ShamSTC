#!/usr/bin/env python3
# قراءةٌ فقط: لكلِّ رمزٍ في الكتالوجِ — من يحمله فاعلاً، ومن يقرؤُهُ في الشيفرةِ.
# الغرضُ: قرارُ الطورِ ٥ (بابٌ يقرأُ الرمزَ أو يخرجُ من الكتالوجِ) مبنيٌّ على الجدولِ لا على الذاكرةِ.
import io
import os
import re
import sys
import glob

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CODE = r'"([a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+)"'

seed = open(os.path.join(ROOT, "PermissionSeed.cs"), encoding="utf-8-sig").read()

declared = []
for m in re.finditer(r'\bP\(\s*"([^"]+)"', seed):
    if m.group(1) not in declared:
        declared.append(m.group(1))

grants = {}
for m in re.finditer(r'\["([A-Za-z]+)"\]\s*=\s*new[^{]*\{([^}]*)\}', seed):
    grants[m.group(1)] = set(re.findall(CODE, m.group(2)))

holders = {}
for role, codes in grants.items():
    for c in codes:
        holders.setdefault(c, set()).add(role)

readers = {}
for pattern in ("Controllers/*.cs", "Services/*.cs", "Helpers/*.cs", "Middleware/*.cs",
                "Models/*.cs", "Data/*.cs", "*.cs", "tests/ISPSystem.Tests/*.cs",
                "frontend/src/**/*.tsx", "frontend/src/**/*.ts"):
    for f in glob.glob(os.path.join(ROOT, pattern), recursive=True):
        try:
            text = open(f, encoding="utf-8-sig").read()
        except OSError:
            continue
        rel = os.path.relpath(f, ROOT).replace(os.sep, "/")
        for c in set(re.findall(CODE, text)):
            readers.setdefault(c, set()).add(rel)


def effective(code):
    out = set(holders.get(code, set()))
    out.add("Admin")
    return out


def where(code, prefix):
    return sorted(r for r in readers.get(code, set()) if r.startswith(prefix))


def attr_reads(code):
    # سمةُ الحاجزِ فقط، لا مجرّد ذكرِ النصِّ في شرحٍ أو في قائمةِ أكوادٍ.
    hits = []
    for f in where(code, "Controllers/"):
        text = open(os.path.join(ROOT, f.replace("/", os.sep)), encoding="utf-8-sig").read()
        if re.search(r'HasPermission\(\s*"' + re.escape(code) + r'"', text):
            hits.append(f)
    return hits


by_attr = set()
for c in declared:
    if attr_reads(c):
        by_attr.add(c)

orphans = [c for c in declared if c not in by_attr]

print(f"الكتالوجُ: {len(declared)} رمزًا معلَنًا، {len(by_attr)} تقرؤُهُ سمةَ بابٍ، {len(orphans)} لا تقرأُهُ.")
print()
print("=== اليتيمةُ: من يحملُها فاعلًا، وأين يُذكرُ اسمُها ===")
for c in sorted(orphans):
    svc = [r for r in where(c, "Services/") if r != "Services/PermissionService.cs"]
    other = [r for r in readers.get(c, set())
             if not r.startswith("Controllers/") and not r.startswith("Services/")
             and r != "PermissionSeed.cs"]
    print(f"  {c:<28} فاعلًا={sorted(effective(c))}")
    if svc:
        print(f"      خدمةٌ تقرأُهُ: {svc[:4]}")
    if other:
        print(f"      ذكرٌ آخرُ: {other[:4]}")
