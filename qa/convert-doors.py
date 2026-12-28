#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
الطورُ ٤ب (من #15): نزْعُ القوائمِ النصيَّةِ عن الأبوابِ التي يقرؤُها رمزٌ واقفٌ على البابِ
نفسِهِ بتكافؤٍ قائمٍ — فالحذفُ لا يُوسّعُ ولا يُضيّقُ، لأنَّ الحاكمَ فعليًّا هو تقاطعُ
الحاجزينِ، والرمزُ هو الأضيقُ أو المساوي.

الأداةُ محكوميةٌ بثلاثةِ قيودٍ:
  ١) كلُّ سطرٍ يُسمّى برقمِهِ الأصليِّ ونصِّهِ الحرفيِّ، وأيُّ اختلافٍ يوقفُ العملَ كلَّهُ.
  ٢) كلُّ بابٍ يجبُ أن يحملَ `[HasPermission("<code>")]` في أسطرِ الوسومِ ذاتِها، وإلا
     فالحذفُ يفتحُ البابَ لكلِّ موظفٍ — وهوَ ما يمنعُهُ حارسُ السجلِّ نصيًّا وحيًّا.
  ٣) المعالجةُ من آخرِ ملفٍ إلى أولِهِ، لأنَّ الأرقامَ الأصليَّةَ تتزحزحُ مع كلِّ حذفٍ.

قراءةٌ ثم كتابةٌ في الملفاتِ المحسوبةِ فقط؛ لا شيءَ في قاعدةٍ ولا في الإنتاجِ.
المفتاحُ «--check» يقيسُ الشروطَ كلَّها ويطبعُ الحكمَ بلا أن تُمَسَّ شجرةٌ، وهوَ ما يُشغَّلُ
قبلَ النافذةِ لأنَّ الرقمَ الأصليَّ يتزحزحُ مع كلِّ التزامٍ سابقٍ، فلا يُقبَلُ تحويلٌ على
جدولٍ لم يُطابِقْ حرفيًّا في اللحظةِ نفسِها.

الحاكمُ فعليًّا في بابٍ مزدوجِ الحرسِ هو تقاطعُ الحاجزينِ، فإن كانَ الرمزُ مساويًا للقائمةِ
أو أضيقَ منها كانَ الحذفُ بلا أثرٍ على من يقرَعُ البابَ؛ وإن كانتْ أضيقَ تُرِكَتْ قائمةً.
"""
import io
import os
import re
import sys

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CHECK = "--check" in sys.argv[1:]

# (الملفُ، رقمُ سطرِ القائمةِ الأصليُّ، نصُّها الحرفيُّ، رمزُ البابِ، الأيديُ الفاعلةُ قبلَ الحذفِ)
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

# ثلاثةُ أبوابٍ تُبقي قائمتَها لأنَّ القياسَ منعَ الحذفَ، لا لأنَّ القياسَ لم يقرأْها:
#  • PaymentsController.cs:35 — رمزُهُ «payments.create» تحمِلُهُ كذلكَ بوابةٌ في
#    ShamCashPaymentsController بلا قائمةٍ نصيَّةٍ، فنزْعُ القائمةِ هنا يُوسّعُ البابَ
#    للموظفِ والدعمِ على مسارٍ لا يسمّي أيدِيَهُ.
#  • QuotationsController.cs:115 — بعدَ توليدِ «quotations.manage» للموظفِ صارَ الرمزُ
#    أوسعَ من القائمةِ (الحذفُ كانَ يفتحُ الحذفَ للموظفِ).
#  • SubscriptionsController.cs:247 — الرمزُ أوسعَ من «Admin» بعدَ توليدِهِ للدعمِ.
# الحارسُ النصيُّ يقرؤُها في «DoubleGuardedDoors» لا في سجلِّ التحويلِ، فلا تُنزَعُ في
# «تنظيفٍ» قادمٍ اعتمادًا على أنَّ الرمزَ «يقفُ عليهِ».
KEEP = {
    ("PaymentsController.cs", 35),
    ("QuotationsController.cs", 115),
    ("SubscriptionsController.cs", 247),
}

LIST_RE = re.compile(r'^\s*\[Authorize\(\s*Roles\s*=\s*"([^"]*)"\s*\)\]\s*$')
CODE_RE = r'\[HasPermission\(\s*"{0}"\s*\)\]'


def guard_block(lines, decl_index):
    """أسطرُ الوسومِ المتّصلةُ التي تسبقُ إعلانَ الفعلِ، كما يقرؤُها حارسُ السجلِّ."""
    out = []
    i = decl_index - 1
    while i >= 0:
        t = lines[i].strip()
        if t.startswith("["):
            out.insert(0, t)
            i -= 1
            continue
        if t == "":
            break
        break
    return out


def declaration_index(lines, list_index):
    """أوّلُ سطرِ إعلانٍ بعدَ القائمةِ المحذوفةِ (تُتجاهَلُ وسومٌ و أسطرٌ فارغةٌ)."""
    i = list_index + 1
    while i < len(lines):
        t = lines[i].strip()
        if t.startswith("[") or t == "":
            i += 1
            continue
        return i
    return -1


plan = {}
for fname, lineno, roles, code in DOORS:
    plan.setdefault(fname, []).append((lineno, roles, code))

changed = []
problems = []
kept = []
kept_per_file = {}
removed_per_file = {}

for fname, entries in plan.items():
    path = os.path.join(ROOT, "Controllers", fname)
    # البومُ حالةٌ من حالاتِ الملفِ لا تفصيلٌ تجميليٌّ: «utf-8-sig» عندَ الكتابةِ تضيفُهُ
    # ولو لم يكنْ في الأصلِ، فيخرجُ البابُ المُبْقى (Payments:35) في الفرقِ سطرًا زائدًا.
    with open(path, "rb") as fh:
        blob = fh.read()
    had_bom = blob.startswith(b"\xef\xbb\xbf")
    raw = blob.decode("utf-8-sig")
    newline_at_end = raw.endswith("\n")
    lines = raw.split("\n")

    for lineno, roles, code in sorted(entries, reverse=True):
        idx = lineno - 1
        if idx < 0 or idx >= len(lines):
            problems.append(f"{fname}:{lineno} سطرٌ خارجُ الملفِ.")
            continue
        m = LIST_RE.match(lines[idx])
        if not m:
            problems.append(f'{fname}:{lineno} ليسَ قائمةَ أدوارٍ: «{lines[idx].strip()}»')
            continue
        if m.group(1) != roles:
            problems.append(f'{fname}:{lineno} القائمةُ «{m.group(1)}» لا «{roles}».')
            continue

        decl = declaration_index(lines, idx)
        if decl < 0:
            problems.append(f"{fname}:{lineno} لا إعلانَ بعدَ القائمةِ.")
            continue
        block = guard_block(lines, decl) + [lines[decl].strip()]
        if not re.search(CODE_RE.format(re.escape(code)), "\n".join(block)):
            problems.append(f"{fname}:{lineno} الرمزُ «{code}» ليسَ على البابِ — الحذفُ يفتحُهُ.")
            continue

        if (fname, lineno) in KEEP:
            kept.append(f"{fname}:{lineno} ← «{code}»")
            kept_per_file[fname] = kept_per_file.get(fname, 0) + 1
            continue

        del lines[idx]
        removed_per_file[fname] = removed_per_file.get(fname, 0) + 1

    if CHECK:
        continue

    if not problems and removed_per_file.get(fname):
        out = "\n".join(lines)
        if newline_at_end and not out.endswith("\n"):
            out += "\n"
        body = out.encode("utf-8")
        with open(path, "wb") as fh:
            fh.write((b"\xef\xbb\xbf" + body) if had_bom else body)
        changed.append((fname, removed_per_file[fname]))

if CHECK:
    if problems:
        print(f"!!! القياسُ يرفضُ التحويلَ في {len(problems)} باباً (لم تُمَسَّ شجرةٌ):")
        for p in problems:
            print("   ", p)
        sys.exit(1)
    print(f"مطابقٌ: {len(DOORS)} باباً أرقامُها وقوائمُها ورموزُها كما في الجدولِ — الشجرةُ سليمةٌ.")
    for fname in sorted({d[0] for d in DOORS}):
        n = sum(1 for d in DOORS if d[0] == fname)
        print(f"  {fname}: {n} ({n - kept_per_file.get(fname, 0)} تُنزَعُ، "
              f"{kept_per_file.get(fname, 0)} تُبقي قائمتَها)")
    print(f"المقيسُ: {len(DOORS) - len(KEEP)} قائمةً تُنزَعُ و{len(KEEP)} تبقى مزدوجةَ الحرسِ.")
    sys.exit(0)

if problems:
    print("!!! توقّفَ العملُ، لم تُكتَبْ أيُّ شجرةٍ:")
    for p in problems:
        print("   ", p)
    sys.exit(1)

total = sum(n for _, n in changed)
for fname, n in sorted(changed):
    print(f"  {fname}: {n} قائمةٌ")
print(f"المجموعُ: {total} قائمةً نصيَّةً نزعتْ، بلا رمزٍ جديدٍ وبلا منحٍ جديدٍ.")
print(f"وبقيَتْ {len(kept)} أبوابًا مزدوجةَ الحرسِ (الرمزُ فيها أوسعُ من القائمةِ):")
for k in sorted(kept):
    print("   ", k)
