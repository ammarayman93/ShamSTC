#!/usr/bin/env python3
"""مسردُ أساسِ المخزونِ: قراءةٌ فقط (SELECT) تُجيبُ عن «من أينَ جاءَ هذا الرفُّ؟» قبلَ أيِّ اعتمادٍ.

البندُ ٢ من التكليفِ (تصحيحُ فهمِ تاريخِ الجردِ): الرصيدُ دُخِّلَ في 30/11، وصاحبُ العملِ
يقولُ إنَّ العدَّ كانَ في 18/11 — قولٌ لا ورقةَ تُشهَدُ لهُ، واستيرادُ ShamTechPOS تركَ
في السجلِّ حركاتٍ باسمِهِ لا وثيقةَ وراءَها. هذا المخبرُ لا يُصلِحُ
شيئاً ولا يخترعُ رقماً: يَعدُّ، ويقارنُ السجلَّ بالرفِّ، ويسمِّي كلَّ فارقٍ، ويكتبُ النتيجةَ
ملفاً يكونُ شاهداً على الورقةِ المقترَحةِ — ولا تُنسَبُ حركةٌ ولا تُعتمَدُ ورقةٌ إلّا بعدَ
قراءتِهِ على نسخةٍ معزولةٍ ومراجعتِها بشرياً.

الاستعمالُ:
    export SHAMSTC_STOCK_BASELINE_MYSQL='Server=…;Port=…;Database=…;Uid=…;Pwd=…'
    python qa/stock-baseline-probe.py --out docs/stock-baseline-20261229.md

بلا المتغيّرِ يرفضُ ولا يطبعُ صفراتٍ: قياسٌ مُختلَقٌ أخطرُ من قياسٍ لم يُقَسْ.
نصُّ الاتصالِ لا يُطبعُ أبداً — ولا اسمُ مستخدمٍ ولا كلمةُ مرورٍ — لأنَّ الشاهدَ هو الأرقامُ.
"""
import argparse
import datetime
import os
import re
import sys

try:
    import pymysql
except ImportError:  # بوابةُ الاختبارِ تستعملُها، فمن لا يملكُها لا يُشغِّلُ المخبرَ
    sys.stderr.write("يحتاجُ المخبرُ مكتبةَ pymysql: pip install pymysql\n")
    raise SystemExit(3)

ENV_VAR = "SHAMSTC_STOCK_BASELINE_MYSQL"
WRITE_WORDS = re.compile(r"\b(insert|update|delete|drop|alter|create|truncate|replace|grant)\b", re.I)
KEY_MAP = {"server": "host", "host": "host", "port": "port", "database": "database",
           "uid": "user", "user": "user", "pwd": "password", "password": "password"}

CENSUS = [
    ("عددُ الحركاتِ كلِّها وأطولُ مدىً زمنيٍّ",
     "SELECT COUNT(*), MIN(Date), MAX(Date) FROM MaterialMovements", ("n", "min", "max")),
    ("عددُ بطاقاتِ الموادِ",
     "SELECT COUNT(*) FROM Products", ("n",)),
    ("عددُ صفوفِ الرفِّ غيرِ الصفريةِ",
     "SELECT COUNT(*) FROM ProductStocks WHERE Quantity <> 0", ("n",)),
]

IMPORT = [
    ("عددُ الاستيرادِ ومجموعُ ما دخلَ ومجموعُ ما خرجَ",
     "SELECT COUNT(*), "
     "COALESCE(SUM(CASE WHEN Direction = 'In' THEN Quantity ELSE 0 END), 0), "
     "COALESCE(SUM(CASE WHEN Direction = 'Out' THEN Quantity ELSE 0 END), 0) "
     "FROM MaterialMovements WHERE ReferenceType = 'Import'", ("n", "in", "out")),
    ("مداها الزمنيُّ وعددُ أزواجِ (مادةٍ، رفٍّ) التي تَمسُّها",
     "SELECT MIN(Date), MAX(Date), COUNT(DISTINCT ProductId, WarehouseId) "
     "FROM MaterialMovements WHERE ReferenceType = 'Import'", ("min", "max", "pairs")),
    ("توزيعُها بتاريخِ الإدخالِ (كم يوماً وُطِّنَتْ فيهِ)",
     "SELECT DATE(Date), COUNT(*), SUM(Quantity) FROM MaterialMovements "
     "WHERE ReferenceType = 'Import' GROUP BY DATE(Date) ORDER BY DATE(Date)",
     ("date", "n", "qty")),
    ("كم واحدةٍ منها منسوبةٌ إلى وثيقةٍ (ReferenceId أو SourceLineId)",
     "SELECT COALESCE(SUM(ReferenceId IS NOT NULL), 0), COALESCE(SUM(SourceLineId IS NOT NULL), 0) "
     "FROM MaterialMovements WHERE ReferenceType = 'Import'", ("ref", "line")),
    ("تكلفتُها: كم بلا ثمنٍ، وكم بثمنٍ صفرٍ، وكم بثمنٍ موجبٍ",
     "SELECT COALESCE(SUM(UnitCost IS NULL), 0), COALESCE(SUM(UnitCost = 0), 0), "
     "COALESCE(SUM(UnitCost > 0), 0) FROM MaterialMovements WHERE ReferenceType = 'Import'",
     ("null", "zero", "priced")),
    ("مجموعاتٌ فيها أكثرُ من حركةِ استيرادٍ (لا تُنسَبُ إلى سطرٍ واحدٍ)",
     "SELECT COUNT(*) FROM (SELECT ProductId, WarehouseId FROM MaterialMovements "
     "WHERE ReferenceType = 'Import' GROUP BY ProductId, WarehouseId HAVING COUNT(*) > 1) t",
     ("n",)),
]

TRAIL = [
    ("مجموعاتُ الاستيرادِ: كم متطابقةٍ وكم منحرفةٍ عن الرفِّ",
     "SELECT SUM(diff = 0), SUM(diff <> 0), COUNT(*) FROM ("
     "  SELECT m.ProductId, m.WarehouseId, "
     "    SUM(CASE WHEN m.Direction = 'Out' THEN -m.Quantity ELSE m.Quantity END) - "
     "    COALESCE(MAX(s.Quantity), 0) AS diff "
     "  FROM MaterialMovements m "
     "  LEFT JOIN ProductStocks s ON s.ProductId = m.ProductId "
     "    AND s.WarehouseId = m.WarehouseId "
     "  WHERE m.ReferenceType = 'Import' "
     "  GROUP BY m.ProductId, m.WarehouseId"
     ") t", ("match", "skew", "all")),
    ("أرففٌ فيها كمّيَةٌ لا حركةَ لها إطلاقاً (رصيدٌ بلا مصدرٍ)",
     "SELECT COUNT(*), COALESCE(SUM(s.Quantity), 0) FROM ProductStocks s "
     "WHERE s.Quantity <> 0 AND NOT EXISTS ("
     "  SELECT 1 FROM MaterialMovements m "
     "  WHERE m.ProductId = s.ProductId AND m.WarehouseId = s.WarehouseId)",
     ("n", "qty")),
    ("بطاقاتٌ على رفٍّ غيرِ صفريٍّ ثمنُها صفرٌ (مسردُ التكلفةِ المجهولةِ)",
     "SELECT COUNT(*), COALESCE(SUM(s.Quantity), 0) FROM ProductStocks s "
     "JOIN Products p ON p.Id = s.ProductId WHERE s.Quantity <> 0 AND p.CostPrice = 0",
     ("n", "qty")),
    ("الفارقاتُ مسمّاةٌ: عيّناتٌ بأكبرِ انحرافٍ (٢٠ سطراً)",
     "SELECT p.Code, p.Name, w.Name, "
     "  SUM(CASE WHEN m.Direction = 'Out' THEN -m.Quantity ELSE m.Quantity END) AS ledger, "
     "  COALESCE(MAX(s.Quantity), 0) AS shelf, "
     "  SUM(CASE WHEN m.Direction = 'Out' THEN -m.Quantity ELSE m.Quantity END) - "
     "    COALESCE(MAX(s.Quantity), 0) AS diff, "
     "  COUNT(*) AS moves "
     "FROM MaterialMovements m "
     "JOIN Products p ON p.Id = m.ProductId "
     "JOIN Warehouses w ON w.Id = m.WarehouseId "
     "LEFT JOIN ProductStocks s ON s.ProductId = m.ProductId AND s.WarehouseId = m.WarehouseId "
     "WHERE m.ReferenceType = 'Import' "
     "GROUP BY p.Code, p.Name, w.Name "
     "HAVING diff <> 0 ORDER BY ABS(diff) DESC LIMIT 20",
     ("code", "name", "wh", "ledger", "shelf", "diff", "moves")),
]

SECTIONS = [("حصارٌ عامٌّ", CENSUS), ("حركاتُ الاستيرادِ", IMPORT),
            ("تطابقُ السجلِّ معَ الرفِّ", TRAIL)]


def parse_dsn(raw):
    args = {}
    for piece in raw.split(";"):
        if "=" not in piece:
            continue
        key, value = piece.split("=", 1)
        name = KEY_MAP.get(key.strip().lower())
        if not name or not value.strip():
            continue
        args[name] = int(value) if name == "port" else value.strip()
    if "host" not in args or "user" not in args:
        raise RuntimeError("نصُّ الاتصالِ ناقصٌ: المطلوبُ Server وUid على الأقلِّ.")
    return args


def run(cur, sql):
    if WRITE_WORDS.search(sql):
        raise RuntimeError("عبارةٌ ليست قراءةً صرفةً — المخبرُ يرفضُها.")
    cur.execute(sql)
    return cur.fetchall()


def ask(cur, sql):
    """الجوابُ أو سببُ عدمِهِ: قاعدةٌ لم تُرقَّ عمودُها يسقطُ لها سؤالٌ لا المخبرُ،
    والسقوطُ الصامتُ كانَ سيُقرَأُ «صِفرٌ» حيثُ لا قياسَ. الرمزُ الرقميُّ يُذكَرُ،
    ونصُّ الخطأِ الكاملُ لا يُطبعُ لأنَّ فيهِ اسمَ القاعدةِ وقد يقعُ فيهِ غيرُهُ."""
    try:
        return run(cur, sql), None
    except Exception as exc:
        code = exc.args[0] if exc.args and isinstance(exc.args[0], int) else "?"
        return None, f"خطأُ قراءةٍ (رمزُ MySQL {code}) — عمودٌ أو جدولٌ غيرُ موجودٍ؟"


def fmt(value):
    if value is None:
        return "—"
    if isinstance(value, datetime.datetime):
        return value.strftime("%Y-%m-%d %H:%M")
    if isinstance(value, datetime.date):
        return value.isoformat()
    return str(value)


def count_documents(cur):
    cur.execute("SELECT COUNT(*) FROM information_schema.tables "
                "WHERE table_schema = DATABASE() AND table_name = 'StockCountDocuments'")
    if cur.fetchone()[0] == 0:
        return "جدولُ StockCountDocuments غيرُ موجودٍ — الترقيةُ لم تُجرَ على هذه القاعدةِ بعدَ"
    rows = run(cur, "SELECT Status, Scope, COUNT(*), MIN(CountDate) FROM StockCountDocuments "
                    "GROUP BY Status, Scope")
    if not rows:
        return "لا وثيقةَ جردٍ بعدُ"
    return "; ".join(f"{status}/{scope}: {n} ورقةً (أقدمُ عدٍّ {fmt(date)})"
                     for status, scope, n, date in rows)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", help="ملفُ الشاهدِ (markdown)")
    ap.add_argument("--dsn-env", default=ENV_VAR,
                    help="اسمُ متغيّرِ البيئةِ الحاملِ لنصِّ الاتصالِ (لا يُطبعُ أبداً)")
    args = ap.parse_args()

    raw = os.environ.get(args.dsn_env, "").strip()
    if not raw:
        sys.stderr.write(
            f"لا نصَّ اتصالٍ في {args.dsn_env}: المخبرُ لا يخترعُ قياساً. "
            "اضبطْهُ على نسخةٍ معزولةٍ من قاعدةِ الإنتاجِ أولاً.\n")
        return 2

    try:
        conn = pymysql.connect(charset="utf8mb4", **parse_dsn(raw))
    except Exception as exc:
        sys.stderr.write(f"تعذَّرَ الاتصالُ: {type(exc).__name__} — لا قيمةَ سرٍّ في الرسالةِ.\n")
        return 4

    lines = [f"# مسردُ أساسِ المخزونِ — {datetime.datetime.now():%Y-%m-%d %H:%M}", "",
             f"المصدرُ: قاعدةٌ حدَّدَها المتغيّرُ `{args.dsn_env}` (النصُّ غيرُ مطبوعٍ).",
             "الوضعُ: **قراءةٌ صرفةٌ** — كلُّ عبارةٍ SELECT، ومن تسلَّلَ فعلُ كتابةٍ رُفِضَ.",
             "لا نسبةَ حركةٍ هنا ولا اعتمادَ ورقةٍ: قياسٌ يُراجَعُ قبلَ أيِّ قرارٍ.", ""]

    with conn.cursor() as cur:
        db, ver, read_only = run(cur, "SELECT DATABASE(), VERSION(), @@read_only")[0]
        lines.append(f"- القاعدةُ: `{db}` — MySQL {ver} — `read_only={'yes' if read_only else 'no'}`")
        lines.append("")

        for title, items in SECTIONS:
            lines += [f"## {title}", "", "| السؤالُ | الجوابُ |", "|---|---|"]
            for label, sql, keys in items:
                rows, failure = ask(cur, sql)
                if failure:
                    lines.append(f"| {label} | {failure} |")
                    continue
                body = "<br>".join("; ".join(f"{k}={fmt(v)}" for k, v in zip(keys, row))
                                   for row in rows) or "لا صفوفَ"
                if len(body) > 900:
                    body = body[:900] + " …(مقطوعٌ للعرضِ)"
                lines.append(f"| {label} | {body} |")
            lines.append("")

        lines += ["## حالةُ وثائقِ الجردِ", "", "| السؤالُ | الجوابُ |", "|---|---|",
                  f"| وثائقُ الجردِ | {count_documents(cur)} |", ""]

    conn.close()

    text = "\n".join(lines)
    sys.stdout.write(text)
    if args.out:
        with open(args.out, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text + "\n")
        sys.stderr.write(f"\n[written] {args.out}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
