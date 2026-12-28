#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""آلةُ تحويلِ السطرِ إلى مرساةٍ: لكلِّ بابٍ في جدولِ التحويلِ تقرأُ نسخةَ HEADِ لا
الشجرةَ العاملةَ، لأنَّ الحذفَ زحزقَ الأرقامَ، والمرساةُ اسمُ الفعلِ لا رقمُهُ — وهي
البُنيةُ التي يقرؤُها حارسُ السجلِّ. تطبعُ سطورَ «LedgerDoors» بترتيبِ الجدولِ، وتُذيلُ
بأبوابٍ ثلاثةٍ مبقاةٍ لتدخلَ «DoubleGuardedDoors» لا السجلَّ.
قراءةٌ فقط، ولا تكتبُ شيئاً — والجدولُ منسوخٌ هنا لا مستوردٌ، لأنَّ استيرادَ
«convert-doors.py» كانَ سينفّذُ الحذفَ نفسَهُ."""
import io
import os
import re
import subprocess
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(ROOT, ".."))

# جدولُ الطورِ ٤ب كما التزَمَهُ «convert-doors.py»: (الملفُ، السطرُ الأصليُّ، القائمةُ، الرمزُ).
DOORS = [
    ("CashBoxesController.cs", 105, "Admin,Accountant", "cashboxes.manage"),
    ("CashBoxesController.cs", 140, "Admin,Accountant", "cashboxes.manage"),
    ("CashBoxesController.cs", 188, "Admin,Accountant", "cashboxes.manage"),
    ("CashBoxesController.cs", 227, "Admin,Accountant", "cashboxes.manage"),
    ("ClientIdentityController.cs", 136, "Admin", "clients.merge"),
    ("ClientIdentityController.cs", 196, "Admin", "clients.merge"),
    ("ClientsController.cs", 698, "Admin,Employee", "clients.create"),
    ("ClientsController.cs", 2245, "Admin", "clients.delete"),
    ("InvoicesController.cs", 180, "Admin,Accountant", "invoices.create"),
    ("InvoicesController.cs", 200, "Admin,Accountant", "invoices.pay"),
    ("PaymentsController.cs", 35, "Admin,Accountant,Employee,Support", "payments.create"),
    ("QuotationsController.cs", 59, "Admin,Accountant,Employee", "quotations.manage"),
    ("QuotationsController.cs", 76, "Admin,Accountant,Employee", "quotations.manage"),
    ("QuotationsController.cs", 95, "Admin,Accountant,Employee", "quotations.manage"),
    ("QuotationsController.cs", 115, "Admin,Accountant", "quotations.manage"),
    ("SettlementsController.cs", 158, "Admin,Accountant", "settlements.manage"),
    ("SettlementsController.cs", 185, "Admin,Accountant", "settlements.manage"),
    ("SettlementsController.cs", 209, "Admin,Accountant", "settlements.manage"),
    ("SettlementsController.cs", 232, "Admin,Accountant", "settlements.manage"),
    ("SubscriptionsController.cs", 61, "Admin,Support,SalesPerson,Employee", "subscriptions.create"),
    ("SubscriptionsController.cs", 247, "Admin", "subscriptions.edit"),
    ("SubscriptionsController.cs", 354, "Admin,Support", "subscriptions.edit"),
]

KEEP = {
    ("PaymentsController.cs", 35),
    ("QuotationsController.cs", 115),
    ("SubscriptionsController.cs", 247),
}

LIST_RE = re.compile(r'^\s*\[Authorize\(\s*Roles\s*=\s*"([^"]*)"\s*\)\]\s*$')
CODE_RE = re.compile(r'\[HasPermission\(\s*"([^"]+)"')
METHOD = re.compile(r"\b(?:Task<[^>]*>|IActionResult|ActionResult<[^>]*>|string|object|int|bool|void|HttpResponse)\s+(\w+)\s*\(")
CLASS = re.compile(r"^\s*public\s+(?:sealed\s+)?(?:abstract\s+)?class\s+(\w+)")


def declaration_index(lines, list_index):
    i = list_index + 1
    while i < len(lines):
        t = lines[i].strip()
        if t.startswith("[") or t == "":
            i += 1
            continue
        return i
    return -1


def guard_block(lines, decl_index):
    out = []
    i = decl_index - 1
    while i >= 0:
        t = lines[i].strip()
        if t.startswith("["):
            out.insert(0, t)
            i -= 1
            continue
        break
    return out


rows, kept_rows, problems = [], [], []
for fname, lineno, roles, code in DOORS:
    raw = subprocess.run(["git", "show", f"HEAD:Controllers/{fname}"],
                         cwd=REPO, capture_output=True).stdout.decode("utf-8-sig")
    lines = raw.split("\n")
    idx = lineno - 1
    m = LIST_RE.match(lines[idx])
    if not m or m.group(1) != roles:
        problems.append(f"{fname}:{lineno} لم تُطابِقْ قائمتَهُ في HEAD: «{lines[idx].strip()}»")
        continue
    decl = declaration_index(lines, idx)
    if decl < 0:
        problems.append(f"{fname}:{lineno} لا إعلانَ بعدَ القائمةِ.")
        continue
    block = guard_block(lines, decl)
    codes = CODE_RE.findall("\n".join(block))
    if code not in codes:
        problems.append(f"{fname}:{lineno} الرمزُ «{code}» ليسَ في وسومِ البابِ: {codes}")
        continue

    c = CLASS.match(lines[decl].strip())
    if c:
        anchor, name = "class:" + c.group(1), "(class " + c.group(1) + ")"
    else:
        mm = METHOD.search(lines[decl])
        if not mm:
            problems.append(f"{fname}:{lineno} الإعلانُ لا اسمَ فعلٍ فيهِ: «{lines[decl].strip()}»")
            continue
        anchor, name = "method:" + mm.group(1), mm.group(1)

    verb = ""
    for j in range(max(0, decl - 14), decl + 1):
        v = re.search(r"\[\s*Http(Get|Post|Put|Delete|Patch)\b", lines[j], re.I)
        if v:
            verb = v.group(1).upper()
    row = (fname, anchor, name, verb, roles, code)
    (kept_rows if (fname, lineno) in KEEP else rows).append(row)

print("=== سجلُّ التحويلِ (LedgerDoors) ===")
for fname, anchor, _n, verb, roles, code in rows:
    print(f'        new("{fname}", "{anchor}", "{roles}", "{code}"),   # {verb}')
print()
print("=== مبقاةٌ مزدوجةُ الحرسِ (DoubleGuardedDoors) ===")
for fname, _anchor, name, verb, roles, code in kept_rows:
    print(f'        ("{fname}", "{name}", "Admin", "{code}"),   # قائمةٌ «{roles}»')
print()
print(f"المجموعُ: مُحوَّلٌ {len(rows)} + مبقًى {len(kept_rows)} = {len(rows) + len(kept_rows)}")
if problems:
    print("!!! القياسُ يرفضُ:")
    for p in problems:
        print("   ", p)
