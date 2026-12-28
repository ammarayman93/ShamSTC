#!/usr/bin/env python3
# قراءةٌ فقط: يطبعُ أبوابَ ملفاتٍ مسماةٍ بحواجزِها، ليُرى أيُّ رمزٍ يتيمٍ له بابٌ طبيعيٌّ
# وأيُّها بلا بابٍ أصلاً. لا يكتبُ شيئًا ولا يغيّرُ شجرةً.
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

VERB = r"Http(Get|Post|Put|Delete|Patch)"

for arg in sys.argv[1:]:
    path = os.path.join(ROOT, "Controllers", arg if arg.endswith(".cs") else arg + ".cs")
    if not os.path.exists(path):
        print(f"!!! لا ملفَّ: {arg}")
        continue
    lines = open(path, encoding="utf-8-sig").read().split("\n")
    cls = next((i for i, l in enumerate(lines) if re.search(r"class\s+\w+Controller\b", l)), -1)
    print(f"===== {arg} =====")
    if cls >= 0:
        s = cls
        while s - 1 >= 0 and lines[s - 1].strip().startswith("["):
            s -= 1
        for j in range(s, cls + 1):
            print(f"   {j + 1:5d} {lines[j].rstrip()}")
    for i, line in enumerate(lines):
        if not re.search(r"\[" + VERB, line):
            continue
        s = i
        while s - 1 >= 0 and lines[s - 1].strip().startswith("["):
            s -= 1
        e = i
        while e < len(lines) and not re.search(r"public\s+", lines[e]):
            e += 1
        block = lines[s:e + 1]
        guarded = any("HasPermission" in b for b in block)
        named = next((b.strip() for b in block if re.search(r"public\s+", b)), "")
        named = re.sub(r"\s*\(.*", "", named).split()[-1] if named else "?"
        print(f"{'  OK' if guarded else '  !!'} {s + 1:5d} {named}")
        for b in block:
            if b.strip().startswith("["):
                print(f"         {b.strip()}")
    print()
