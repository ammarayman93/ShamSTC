#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
مُولِّدُ أبوابِ #422 (الطورُ ٥ من #15): يستبدلُ سطرَ `[Authorize(Roles = "…")]` بسطرِ
`[HasPermission("<رمزٍ جديدٍ>")]` في موضعِهِ وبحرفِ المسافةِ البادئةِ، لكلِّ بابٍ في ملفِّ
خطةٍ يُمرَّرُ مسارُهُ. لا يقرَأُ الكتالوجَ ولا يكتبُ فيهِ: الرمزُ يُعلَنُ في الالتزامِ نفسِهِ
ويُثبِتُهُ حارسُ الغطاءِ، فلو تولّى هذا السطرَ لكانَ الحكمُ والشاهدُ يدًا واحدةً.

ملفُّ الخطةِ سطرٌ لكلِّ بابٍ:  الملف.cs|رقمُ_السطر|نصُّ_القائمةِ_الحرفي|الرمزُ
أيُّ انحرافٍ يوقفُ العملَ كلَّهُ قبلَ أن تُمَسَّ شجرةٌ، والمعالجةُ من آخرِ ملفٍ إلى أولِهِ
لأنَّ الأرقامَ الأصليةَ تتزحزحُ مع كلِّ استبدالٍ.
"""
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ARGS = [a for a in sys.argv[1:] if not a.startswith("--")]
CHECK = "--check" in sys.argv[1:]

if len(ARGS) != 1:
    print("الاستعمالُ: qa/mint-doors.py <ملفُّ الخطةِ> [--check]")
    sys.exit(2)

LIST_RE = re.compile(r'^([ \t]*)\[Authorize\(\s*Roles\s*=\s*"([^"]*)"\s*\)\][ \t]*$')

plan = {}
problems = []
seen_codes = {}
for raw_line in open(ARGS[0], encoding="utf-8"):
    line = raw_line.rstrip("\n").rstrip("\r")
    if not line.strip() or line.lstrip().startswith("#"):
        continue
    parts = line.split("|")
    if len(parts) != 4:
        problems.append(f"سطرُ خطةٍ لا رباعيٌّ: «{line}»")
        continue
    fname, lineno, roles, code = parts[0].strip(), parts[1].strip(), parts[2].strip(), parts[3].strip()
    if not re.fullmatch(r"[a-z_][a-z0-9_]*(?:\.[a-z0-9_]+)+", code):
        problems.append(f"{fname}:{lineno} رمزٌ لا على نمطِ الكتالوجِ: «{code}»")
        continue
    if code in seen_codes:
        problems.append(f"رمزٌ يسمّي بابَينِ: «{code}» في {fname}:{lineno} وفي {seen_codes[code]}")
        continue
    seen_codes[code] = f"{fname}:{lineno}"
    if not re.fullmatch(r"\d+", lineno):
        problems.append(f"{fname}: رقمُ سطرٍ ليس عددًا: «{lineno}»")
        continue
    plan.setdefault(fname, []).append((int(lineno), roles, code))

for fname, entries in sorted(plan.items()):
    path = os.path.join(ROOT, "Controllers", fname)
    if not os.path.isfile(path):
        problems.append(f"{fname}: لا ملفَّ في Controllers/")
        continue
    with open(path, "rb") as fh:
        blob = fh.read()
    raw = blob.decode("utf-8-sig")
    lines = raw.split("\n")
    for lineno, roles, code in entries:
        idx = lineno - 1
        if idx < 0 or idx >= len(lines):
            problems.append(f"{fname}:{lineno} سطرٌ خارجُ الملفِ.")
            continue
        m = LIST_RE.match(lines[idx])
        if not m:
            problems.append(f'{fname}:{lineno} ليسَ قائمةَ أدوارٍ محضةً: «{lines[idx].strip()}»')
            continue
        if m.group(2) != roles:
            problems.append(f'{fname}:{lineno} القائمةُ «{m.group(2)}» لا «{roles}».')
            continue
        for step in (1, 2):
            j = idx - step
            if j < 0:
                break
            if not lines[j].strip():
                break
            if "HasPermission" in lines[j]:
                problems.append(f"{fname}:{lineno} وسمُ رمزٍ يقفُ فوقَ القائمةِ — البابُ مزدوجُ الحرسِ.")
                break

if problems:
    print(f"!!! الخطةُ لا تطابقُ الشجرةَ في {len(problems)} موضعاً (لم تُمَسَّ شجرةٌ):")
    for p in problems:
        print("   ", p)
    sys.exit(1)

if CHECK:
    print(f"مطابقٌ: {len(seen_codes)} باباً أرقامُها وقوائمُها كما في الخطةِ — الشجرةُ سليمةٌ.")
    for fname in sorted(plan):
        print(f"  {fname}: {len(plan[fname])}")
    sys.exit(0)

total = 0
for fname, entries in sorted(plan.items()):
    path = os.path.join(ROOT, "Controllers", fname)
    with open(path, "rb") as fh:
        blob = fh.read()
    had_bom = blob.startswith(b"\xef\xbb\xbf")
    raw = blob.decode("utf-8-sig")
    newline_at_end = raw.endswith("\n")
    lines = raw.split("\n")
    for lineno, roles, code in sorted(entries, reverse=True):
        indent = LIST_RE.match(lines[lineno - 1]).group(1)
        lines[lineno - 1] = f'{indent}[HasPermission("{code}")]'
        total += 1
    out = "\n".join(lines)
    if newline_at_end and not out.endswith("\n"):
        out += "\n"
    body = out.encode("utf-8")
    with open(path, "wb") as fh:
        fh.write((b"\xef\xbb\xbf" + body) if had_bom else body)
    print(f"  {fname}: {len(entries)} قائمةٌ استُبدِلَتْ")

print(f"المجموعُ: {total} باباً صارَ برمزٍ مسمًّى، و{len(seen_codes)} رمزاً جديداً يُلزَمُ الكتالوجُ بها.")
