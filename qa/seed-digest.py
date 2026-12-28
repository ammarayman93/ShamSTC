#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
أداةُ 4ب (من #15): تُعيدُ حسابَ البصمةِ المجمَّدةِ في «StaffRoleWriteGuardTests.SeededGrants_AreFrozen_AtTheMeasuredDigest»
وعدِّ كلِّ قالبٍ من شجرةِ «PermissionSeed.cs» نفسها، بنفسِ الخطواتِ التي يخطوها الحارسُ:
تجريدُ الشرحِ مع وعيِهِ بالاقتباسِ، ثمَّ المنطقةُ بينَ «DesiredRoleGrants» و
«SyncRolePermissions»، ثمَّ «دور|رمز» مرتَّبٌ موصولٌ بأسطرٍ، ثمَّ أولُ ستَّ عشرةَ حرفًا من
SHA-256 بالعربيةِ الصغرى.

لا تكتبُ شجرةً ولا تلمسُ قاعدةً: البصمةُ تُجمَّدُ حينَ يتغيَّرُ المنحُ قرارًا، فالحارسُ
لا يقولُ «ماذا توقَّعتَ؟» بل «ما الذي انقلَبَ؟» — وهذا يسمُّ اللوحةَ التي يُلصَقُ بها الرقمُ
قبلَ أن يُلتزَمَ، لا بعدَ فشلِ البناءِ.

نفسُ الخطإِ الذي يحرسُهُ الحارسُ محليًّا: لو تُرِكَتِ البصمةُ القديمةُ، صارَ الفشلُ في
«unit» صرخةً بلا عنوانٍ؛ ولو حُسِبَتْ يدويًّا، صحَّتْ اليومَ وانقلبتْ مع أوَّلِ سطرِ شرحٍ.
"""
import hashlib
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def strip_comments(source):
    """كما يقرؤُها الحارسُ: الشرحُ خارجَ النصِّ، والاقتباسُ لا يمسُّهُ المشطُ."""
    kept = []
    i = 0
    quote = ""
    n = len(source)
    while i < n:
        c = source[i]
        nxt = source[i + 1] if i + 1 < n else ""
        if quote:
            kept.append(c)
            if c == "\\" and nxt:
                kept.append(nxt)
                i += 2
                continue
            if c == quote:
                quote = ""
            i += 1
            continue
        if c in ('"', "'"):
            quote = c
            kept.append(c)
            i += 1
            continue
        if c == "/" and nxt == "/":
            while i < n and source[i] != "\n":
                i += 1
            continue
        if c == "/" and nxt == "*":
            i += 2
            while i + 1 < n and not (source[i] == "*" and source[i + 1] == "/"):
                if source[i] == "\n":
                    kept.append("\n")
                i += 1
            i += 2
            continue
        kept.append(c)
        i += 1
    return "".join(kept)


# «sys.argv[1]» يسمّي ملفًا آخرَ: البصمةُ تُقلَبُ على شجرةِ HEAD أولًا لتُثبَتَ طريقةُ الحسابِ،
# ثمَّ على الشجرةِ العاملةِ ليقُولَ الرقمَ الجديدَ — وإلا كانَ الرقمُ المجمَّدُ ادعاءً.
target = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "PermissionSeed.cs")
with open(target, encoding="utf-8-sig") as fh:
    seed = strip_comments(fh.read())

frm = seed.index("DesiredRoleGrants")
until = seed.index("SyncRolePermissions", frm)

grants = []
for role, body in re.findall(r'\["([^"]+)"\]\s*=\s*new\[\]\s*\{([^}]*)\}', seed[frm:until]):
    for code in body.split(","):
        code = code.strip().strip('"')
        if code:
            grants.append(f"{role}|{code}")

grants.sort()
print("count  ", len(grants))
print("digest ", hashlib.sha256("\n".join(grants).encode("utf-8")).hexdigest()[:16])

per = {}
for line in grants:
    per[line.split("|")[0]] = per.get(line.split("|")[0], 0) + 1
for role in sorted(per):
    print(f'         ["{role}"] = {per[role]}')

total = sum(per.values())
print("sum    ", total)

dup = [g for g in grants if grants.count(g) > 1]
print("dup    ", sorted(set(dup)) if dup else "لا تكرارَ")
