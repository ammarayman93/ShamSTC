#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""قياسُ عدّاداتِ الحارسِ على الشجرةِ الحاليّةِ: عددُ القوائمِ النصيَّةِ، وعددُ الملفاتِ التي
تسمّيها، وعددُ الأشكالِ، وعددُ رموزِ الكتالوجِ وأسطرِ المنحِ. لا تكتبُ شيئاً."""
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

total = 0
files = {}
shapes = {}
for fn in sorted(os.listdir(os.path.join(ROOT, "Controllers"))):
    if not fn.endswith(".cs"):
        continue
    src = open(os.path.join(ROOT, "Controllers", fn), encoding="utf-8-sig").read()
    # التعليقاتُ خارجَ العدِّ كما يفعلُ الحارسُ.
    src = re.sub(r"//[^\n]*", "", src)
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
    n = len(re.findall(r'\[Authorize\(\s*Roles\s*=\s*"', src))
    if n:
        total += n
        files[fn] = n
        for m in re.finditer(r'\[Authorize\(\s*Roles\s*=\s*"([^"]*)"', src):
            shapes[m.group(1)] = shapes.get(m.group(1), 0) + 1

print(f"القوائمُ النصيَّةُ: {total} في {len(files)} ملفًا")
for fn, n in sorted(files.items(), key=lambda kv: (-kv[1], kv[0])):
    print(f"  {fn} = {n},")
print(f"الأشكالُ: {len(shapes)}")
for s, n in sorted(shapes.items(), key=lambda kv: (-kv[1], kv[0])):
    print(f'  "{s}" = {n}')

seed = open(os.path.join(ROOT, "PermissionSeed.cs"), encoding="utf-8-sig").read()
nos = re.sub(r"//[^\n]*", "", seed)
nos = re.sub(r"/\*.*?\*/", "", nos, flags=re.S)
codes = re.findall(r'\bP\(\s*"([^"]+)"', nos)
print(f"رموزُ الكتالوجِ: {len(codes)} (فريدةٌ {len(set(codes))})")
start = seed.index("DesiredRoleGrants()")
blk = seed[start:seed.index("};", start)]
marks = [(m.group(1), m.start()) for m in
         re.finditer(r'\["(Employee|Support|Accountant|Technician|SalesPerson)"\]\s*=\s*new', blk)]
for i, (r, at) in enumerate(marks):
    end = marks[i + 1][1] if i + 1 < len(marks) else len(blk)
    print(f"  قالبُ {r}: {len(re.findall(chr(34) + '[a-z_][a-z0-9_]*(?:.[a-z0-9_]+)+' + chr(34), blk[at:end]))}")
print(f"سطورُ المنحِ في القوالبِ الخمسةِ: {sum(len(re.findall(chr(34) + '[a-z_][a-z0-9_]*(?:.[a-z0-9_]+)+' + chr(34), blk[at:(marks[i + 1][1] if i + 1 < len(marks) else len(blk))])) for i, (_r, at) in enumerate(marks))}")
