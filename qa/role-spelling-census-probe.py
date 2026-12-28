"""إثباتٌ تنفيذيٌّ لاستطلاعِ الأدوارِ: يُجري عباراتِ «database/role-spelling-census.sql»
على صفوفٍ صناعيةٍ جوابُها معروفٌ سلفاً، ويحكمُ على العدّاداتِ لا على النصِّ.

لا يكتبُ في قاعدةٍ ولا في جدولٍ دائمٍ: كلُّ ما يُنشَأُ طاولاتُ «TEMPORARY» تُولَدُ وتموتُ
معَ الاتصالِ، فما يُقاسُ هو ميزانُ القرصِ لا محتواهُ. يحتاجُ الصحنَ العازلَ قائماً
(«python qa/run-tests.sh db» تُقيمُهُ، أو «python qa/isolated_mysql.py start» ثمَّ لقطةُ المخططِ).

والمحارفُ الخفيَّةُ مكتوبةٌ بتسلسلِ «escape» لا حرفاً مرئياً: قرصٌ صناعيٌّ يُقامُ على
محرفٍ لا تُراهُ عينٌ لا يحتملُ أن يفسدَهُ محرِّرٌ يحذفُ ما لا يراهُ — فالملفُ يقرؤُ نفسَهُ
بعدَ كلِّ حفظٍ، والعدّاداتُ لا تتحرَّكُ.
"""
import io
import os
import re
import sys

import pymysql

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="backslashreplace")

BASE = os.path.dirname(os.path.abspath(__file__))
CENSUS = os.path.join(BASE, "..", "database", "role-spelling-census.sql")

with open(CENSUS, encoding="utf-8") as fh:
    sql = fh.read()

stmts = []
for chunk in re.split(r";\s*\n", sql):
    body = "\n".join(ln for ln in chunk.splitlines() if not ln.strip().startswith("--")).strip()
    if body:
        stmts.append(body)
print(f"PARSE_STATEMENTS={len(stmts)}")
for i, s in enumerate(stmts):
    print(f"  [{i}] {s.splitlines()[0][:60]!r}")


def pick(*tokens):
    """كلُّ عبارةٍ تُلتقَطُ ببصمتِها لا برتبتِها: إضافةُ سؤالٍ في الملفِ لا تُبدِّلُ المقيسَ."""
    hits = [s for s in stmts if all(t in s for t in tokens)]
    if len(hits) != 1:
        raise SystemExit(f"PICK_FAILED {tokens} -> {len(hits)} matches")
    return hits[0]


D1 = pick("role_spelling", "FROM Users")
D2 = pick("stamp_fate")
D3 = pick("'invisible_present'")
D4A = pick("rp.Role AS BINARY", "GROUP BY")
D4B = pick("grants_off_catalogue_bytes")
D6 = pick("enforcement_fate")


def plate():
    """الصحنُ من بيئةِ البوابةِ إن كانتْ، وإلّا من ثوابتِ الحلقةِ الراجعةِ المعزولةِ."""
    env = os.environ.get("SHAMSTC_LEGACY_UPGRADE_MYSQL", "")
    got = dict(re.findall(r"(\w+)\s*=\s*([^;]*)", env))
    return dict(
        host=got.get("Server", "127.0.0.1"),
        port=int(got.get("Port", "3316")),
        user=got.get("Uid", "root"),
        password=got.get("Pwd", ""),
        database=got.get("Database", "shamstc_legacy_snap"),
    )


conn = pymysql.connect(charset="utf8mb4", **plate())
cur = conn.cursor()

# طاولتان عابرتانِ في الجلسةِ نفسِها: لا كتابةَ على قرصٍ ولا قاعدةَ جديدةً،
# فما يُنشَأُ ويزولُ معَ الاتصالِ لا يمسُّ تشغيلَ البوابةِ الجاريَ عليها.
cur.execute("DROP TEMPORARY TABLE IF EXISTS Users")
cur.execute("DROP TEMPORARY TABLE IF EXISTS RolePermissions")
cur.execute("CREATE TEMPORARY TABLE Users (Id INT PRIMARY KEY, Role VARCHAR(191), Status VARCHAR(32)) "
            "DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci")
cur.execute("CREATE TEMPORARY TABLE RolePermissions (Id INT PRIMARY KEY, Role VARCHAR(191)) "
            "DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci")

ZWSP = "\u200b"  # محرفُ تنسيقٍ لا يراهُ «Trim»
NBSP = "\u00a0"  # «Trim» يحذفُهُ من الطَّرفِ ولا يحذفُهُ من القلبِ
BOM = "\ufeff"

truth = [
    ("Admin", "Active", "keeps"),
    ("Accountant", "Active", "keeps"),
    ("employee", "Active", "moves"),
    ("EMPLOYEE", "Suspended", "moves"),
    (" ADMIN\t", "Active", "moves"),
    ("Admin" + ZWSP, "Active", "moves"),
    ("Employee" + BOM, "Suspended", "moves"),
    ("  Support  ", "Active", "keeps"),
    ("   ", "Active", "keeps"),
    (None, "Active", "keeps"),
    ("", "Active", "keeps"),
    ("manager", "Active", "keeps"),
    ("man" + ZWSP + "ager", "Active", "moves"),
    ("Technician", "Active", "keeps"),
    # البياضُ الداخليُّ لا يُحذَفُ في الصيغتَينِ: من حذفَهُ من القلبِ جمعَ الحروفَ
    # فصنعَ مطابقَةً لـ«SalesPerson» أو «Technician» لا تراها الشيفرةُ، فعدَّ سطرًا
    # يبقى ختمُهُ مكانَهُ متحرِّكاً. هذهِ الأربعةُ مسمارُ ذلكَ الحُكمِ.
    ("sales person", "Active", "keeps"),
    ("techni cian", "Active", "keeps"),
    ("Support" + NBSP + NBSP, "Active", "keeps"),
    ("Employee" + ZWSP + " ", "Active", "moves"),
]
for i, (role, status, _fate) in enumerate(truth, start=1):
    cur.execute("INSERT INTO Users (Id, Role, Status) VALUES (%s, %s, %s)", (i, role, status))
cur.executemany("INSERT INTO RolePermissions (Id, Role) VALUES (%s, %s)",
                [(1, "Employee"), (2, "employee"), (3, "Admin"), (4, "Technician ")])
conn.commit()

exp_keeps = sum(1 for t in truth if t[2] == "keeps")
exp_moves = sum(1 for t in truth if t[2] == "moves")
exp_active_moves = sum(1 for t in truth if t[2] == "moves" and t[1] == "Active")

# Populationُ الكتالوجيُّ في د٦ ثابتٌ مهما كانتِ التسويةُ: من يُطابِقُ رسمُهُ المجرَّدُ
# اسمَ الدورِ، يتوزَّعُ بينَ «gains» و«unchanged» بحسبِ ما يراهُ ميزانُ العمودِ في
# الرسمِ الخامِ — فالثابتُ مجموعُهما، لا نصيبُ كلٍّ منهما.
INVISIBLE = ZWSP + "\u200c\u200d" + BOM  # محارفُ التنسيقِ الأربعةُ التي تحذفُها حدودُ الكتالوجِ ولا يحذفُها «Trim»


def w_new(raw):
    """الرسمُ بعدَ حدودِ الكتالوجِ: تُحذَفُ الخفيَّةُ ثمَّ بياضُ الطَّرفينِ وحدَهُ كما يفعلُ «Trim»."""
    s = raw or ""
    for ch in INVISIBLE:
        s = s.replace(ch, "")
    return s.replace(NBSP, " ").strip()


lowered = [c.lower() for c in ("Admin", "Accountant", "Employee", "Support", "Technician", "SalesPerson")]
cat_hit_rows = sum(1 for t in truth if w_new(t[0]).lower() in lowered)
print(f"EXPECT keeps={exp_keeps} moves={exp_moves} active_moves={exp_active_moves} catalogue_shaped={cat_hit_rows}")

cur.execute(D1)
print("D1_SPELLINGS", [ascii(r) for r in cur.fetchall()])
cur.execute(D2)
fate = {r[0]: (r[1], r[2]) for r in cur.fetchall()}
print("D2_FATE", {k: v for k, v in fate.items()})
cur.execute(D3)
reason = {r[0]: (r[1], r[2]) for r in cur.fetchall()}
print("D3_REASON", {k: v for k, v in reason.items()})
cur.execute(D4A)
print("D4_GRANT_SPELLINGS", [ascii(r) for r in cur.fetchall()])
cur.execute(D4B)
print("D5_OFF_CATALOGUE_BYTES", [ascii(r) for r in cur.fetchall()])
cur.execute(D6)
enforce = {r[0]: (r[1], r[2]) for r in cur.fetchall()}
print("D6_ENFORCEMENT", enforce)

# ثابتٌ لا يراهُ الميزانُ في القرصِ: كلُّ صفٍّ يُطابِقُ بعدَ الحدودِ لا قبلَها يرجعُ
# من د٦ ممتلئَ اليدينِ، فلا صلاحيةَ تُنسَبُ لدورٍ لا يُعرَفُ اسمُهُ.
ok = (fate.get("keeps_the_stamp", (0, 0))[0] == exp_keeps
      and fate.get("moves_the_stamp", (0, 0))[0] == exp_moves
      and fate.get("moves_the_stamp", (0, 0))[1] == exp_active_moves
      and reason.get("invisible_present", (0, 0))[0] == 4
      and reason.get("case_only", (0, 0))[0] == 3
      and sum(v[0] for v in reason.values()) == len(truth)
      and sum(v[0] for v in enforce.values()) == len(truth)
      and (enforce.get("enforcement_gains_the_template", (0, 0))[0]
           + enforce.get("enforcement_unchanged", (0, 0))[0]) == cat_hit_rows
      and enforce.get("no_template_to_gain", (0, 0))[0] == len(truth) - cat_hit_rows)
print("BUCKET_MATCHES_TRUTH=", "YES" if ok else f"NO fate={fate} reason={reason} enforce={enforce}")

cur.execute("DROP TEMPORARY TABLE Users")
cur.execute("DROP TEMPORARY TABLE RolePermissions")
cur.close()
conn.close()
sys.exit(0 if ok else 1)
