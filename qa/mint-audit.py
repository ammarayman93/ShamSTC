"""جيبُ التحويلِ (الطورُ ٤ من #15): لكلِّ رمزٍ يُرادُ تحويلُ أبوابٍ إليهِ، تُعرضُ ثلاثُ حقائقَ:

  ١) حاملوهُ في قالبِ المنحِ اليومَ (`PermissionSeed.DesiredRoleGrants`).
  ٢) كلُّ بابٍ يقرؤُهُ في `Controllers/` مع قائمتِهِ النصّيةِ إن كانَتْ — لأنَّ المنحَ الجديدَ
     يفتحُ البابَ كلَّ بابٍ يحملُ الرمزَ بلا قائمةٍ، لا البابَ الذي يُحوَّلُ الآنَ وحدَهُ.
  ٣) كلُّ قراءةٍ في الشيفرةِ الحيِّ (`Services/`, `Helpers/`, ...) خارجَ الوسومِ.

الحكمُ يُطرَأُ في آخرِ سطرٍ لكلِّ رمزٍ: «آمنٌ» أم «يوسِّعُ» أم «لا يحتاجُ منحاً».
قراءةٌ فقط، ولا يكتُبُ شيئاً.

الاستعمالُ: python qa/mint-audit.py [code ...]
"""
import io
import os
import re
import sys
from collections import defaultdict

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

CODES = sys.argv[1:] or [
    "cashboxes.manage", "clients.merge", "clients.create", "clients.delete",
    "invoices.create", "invoices.pay", "payments.create", "quotations.manage",
    "settlements.manage", "subscriptions.create", "subscriptions.edit",
]

ROLES = ("Employee", "Support", "Accountant", "Technician", "SalesPerson")

seed_raw = open(os.path.join(ROOT, "PermissionSeed.cs"), encoding="utf-8-sig").read()
start = seed_raw.index("DesiredRoleGrants()")
blk = seed_raw[start:seed_raw.index("};", start)]
marks = [(m.group(1), m.start()) for m in
         re.finditer(r'\["(' + "|".join(ROLES) + r')"\]\s*=\s*new', blk)]
grants = {}
for i, (role, at) in enumerate(marks):
    end = marks[i + 1][1] if i + 1 < len(marks) else len(blk)
    grants[role] = set(re.findall(r'"([a-z][a-z.]+)"', blk[at:end]))

holders = {c: {r for r in ROLES if c in grants.get(r, set())} for c in CODES}

METHOD = re.compile(r"\[\s*Http(Get|Post|Put|Delete|Patch)\b", re.I)
ACTION = re.compile(r"public\s+(?:async\s+)?(?:Task<[^>]*>|IActionResult|string|object)\s+(\w+)\s*\(")
CLASS = re.compile(r"^\s*public\s+(?:sealed\s+)?class\s+(\w+)")

doors = defaultdict(list)
for path in sorted(os.listdir(os.path.join(ROOT, "Controllers"))):
    if not path.endswith(".cs"):
        continue
    lines = open(os.path.join(ROOT, "Controllers", path), encoding="utf-8-sig").read().split("\n")
    class_at = [n for n in range(len(lines)) if CLASS.match(lines[n])]
    head = class_at[0] if class_at else 0
    cls_lit = ""
    for n in range(head):
        m = re.search(r'Authorize\(\s*Roles\s*=\s*"([^"]*)"', lines[n])
        if m:
            cls_lit = m.group(1)
    cur_class = CLASS.match(lines[head]).group(1) if class_at else "?"
    for i, ln in enumerate(lines):
        if "HasPermission(" not in ln:
            continue
        on_door = set(re.findall(r'"([^"]+)"', ln[ln.index("HasPermission("):]))
        hit = [code for code in CODES if code in on_door]
        for code in hit:
            # قائمةُ الأدوارِ في كتلةِ الوسومِ السابقةِ لإعلانِ الفعلِ
            j = i
            names, lits = "?", []
            while j < len(lines) and j < i + 16:
                a = ACTION.search(lines[j])
                if a:
                    names = a.group(1)
                    k = j - 1
                    while k >= 0:
                        t = lines[k].strip()
                        if t.startswith("[") or t == "":
                            m = re.search(r'Authorize\(\s*Roles\s*=\s*"([^"]*)"', t)
                            if m:
                                lits.insert(0, m.group(1))
                            k -= 1
                            continue
                        break
                    break
                j += 1
            verb = ""
            for k in range(max(0, i - 14), j + 1):
                v = METHOD.search(lines[k])
                if v:
                    verb = v.group(1).upper()
            doors[code].append(dict(file=path, line=i + 1, cls=cur_class, name=names,
                                    verb=verb, lits=lits, cls_lit=cls_lit))

reads = defaultdict(list)
for folder in ("Services", "Helpers", "Middleware", "Hubs", "Workers", "Data"):
    d = os.path.join(ROOT, folder)
    if not os.path.isdir(d):
        continue
    for dirpath, _dirs, files in os.walk(d):
        for f in sorted(files):
            if not f.endswith(".cs"):
                continue
            for n, ln in enumerate(open(os.path.join(dirpath, f), encoding="utf-8-sig"), 1):
                for code in CODES:
                    if re.search(r'"' + re.escape(code) + r'"', ln) and "HasPermission" not in ln:
                        reads[code].append(f"{folder}/{f}:{n}")

for code in CODES:
    h = holders[code]
    print(f"=== {code} ===")
    print(f"  حاملوهُ اليومَ: {', '.join(sorted(h)) or '(لا أحد)'}  → العبورُ = {{{', '.join(sorted(h | {'Admin'}))}}}")
    for d in doors[code]:
        lit = " + ".join(d["lits"]) if d["lits"] else "(بلا قائمةٍ نصّيةٍ — الرمزُ وحدَهُ حارسٌ)"
        print(f"  بابٌ  {d['file']}:{d['line']:<5} {d['verb']:<6} {d['name']:<22} {lit}"
              + (f"   [صنفٌ: {d['cls_lit']}]" if d["cls_lit"] else ""))
    for r in reads[code]:
        print(f"  قراءةٌ {r}")
    wanted = set()
    for d in doors[code]:
        for l in d["lits"]:
            wanted |= {x.strip() for x in l.split(",") if x.strip()}
    wanted.discard("Admin")
    extra = sorted(wanted - h)
    naked = [f"{d['file']}:{d['line']} {d['name']}" for d in doors[code] if not d["lits"]]
    if not extra and not naked:
        verdict = "لا يحتاجُ منحاً جديداً: حاملوهُ يغطّونَ كلَّ قائمةٍ، ولا بابَ عارٍ عن القائمةِ."
    elif naked and extra:
        verdict = (f"يوسِّعُ: منحٌ جديدةٌ {extra} ستفتحُ الأبوابَ العاريةَ {naked}")
    elif extra:
        verdict = f"منحٌ لازمٌ: {extra} — كلُّ الأبوابِ تحملُ قائمةً، فلا بابَ عارياً يتّسعُ."
    else:
        verdict = "منحٌ زائدٌ غيرُ لازمٍ: القوائمُ أوسعُ من الحاملينَ؟ (راجعْ)"
    print(f"  الحكمُ: {verdict}")
    print()
