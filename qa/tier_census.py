"""يُحصّي ملفاتِ الاختبارِ تصنيفيّاً: الطبقةُ تُقرأ من الأسماءِ لا من الوسومِ،
لأنَّ ثمانيةَ ملفاتٍ محميّةٍ لا يُسمحُ بتعديلِها لإضافةِ [Trait].
المُخرجاتُ qa/tiers.json: قائمةُ أسماءِ Classes كاملةً لكلِّ طبقةٍ.

الجردُ لا يذكرُ إلا صنفًا يحملُ في جسمِهِ وسمَ مطالبةِ اختبارٍ، وباسمِهِ كما تعرفُهُ
الجامعةُ (المتداخِلُ بنقطتِهِ الزائدةِ): صنفُ خدمةٍ داخلَ ملفِ اختبارٍ لا تُجرى عليهِ
مطالبةٌ، فمن ذكرتَهُ الطبقةُ باسمٍ لا نوعَ لهُ انقلبَ الجردُ كاذباً — و«Plate» المتداخِلُ
في GoodsLedgerFoundationTests هوَ الشاهدُ.
"""
import json
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEST_DIR = os.path.join(REPO, "tests", "ISPSystem.Tests")
OUT = os.path.join(REPO, "qa", "tiers.json")

ns_re = re.compile(r"^\s*namespace\s+([A-Za-z0-9_.]+)\s*;?", re.M)
fact_re = re.compile(r"\[\s*(Fact|Theory)\b")
bracketed_mysql_re = re.compile(r"\[\s*MySql(?:Fact|Theory)\b")
mysql_attr_re = re.compile(r"\bMySqlFact\b|\bMySqlTheory\b|SHAMSTC_TEST_MYSQL")
http_re = re.compile(r"\bWebApplicationFactory\b|IClassFixture|IClassCollection")

# الجولانُ على الشيفرةِ بعدَ محوِ الشروحِ والنصوصِ: قوسٌ في حرفيٍّ ليسَ قوسَ بناءٍ،
# ومن عدَّهُ بنى أصنافاً لا وجودَ لها وأضاعَ أخرى من الطبقتينِ معاً.
decl_re = re.compile(r"\b(namespace|class|struct|record)\s+([A-Za-z0-9_]+)")
attr_re = re.compile(r"\[\s*([A-Za-z0-9_]*(?:Fact|Theory)[A-Za-z0-9_]*)")
scope_re = re.compile(r"[{};]")


def blank_noise(text):
    """يُبدلُ كلَّ ما ليسَ شيفرةً بمسافاتٍ من طولِهِ، فلا تتحرّكَ مواضعُ الأقواسِ."""
    out = list(text)
    n = len(text)

    def wipe(start, stop):
        for k in range(start, min(stop, n)):
            if out[k] != "\n":
                out[k] = " "

    i = 0
    while i < n:
        ch = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if ch == "/" and nxt == "/":
            j = i
            while j < n and text[j] != "\n":
                j += 1
            wipe(i, j)
            i = j
        elif ch == "/" and nxt == "*":
            end = text.find("*/", i + 2)
            j = n if end < 0 else end + 2
            wipe(i, j)
            i = j
        elif text.startswith('"""', i):
            end = text.find('"""', i + 3)
            j = n if end < 0 else end + 3
            wipe(i, j)
            i = j
        elif ch == "@" and nxt == '"':
            j = i + 2
            while j < n:
                if text[j] != '"':
                    j += 1
                elif j + 1 < n and text[j + 1] == '"':
                    j += 2
                else:
                    j += 1
                    break
            wipe(i, j)
            i = j
        elif ch in ('"', "'"):
            j = i + 1
            while j < n:
                if text[j] == "\\":
                    j += 2
                elif text[j] == ch:
                    j += 1
                    break
                else:
                    j += 1
            wipe(i, j)
            i = j
        else:
            i += 1
    return "".join(out)


def test_bearing_types(text):
    """أسماءُ الأصنافِ الحاملةِ مطالبةَ اختبارٍ في جسمِها، كما تعرفُها الجامعةُ.

    النطاقُ يُتتبّعُ بقوسِهِ لا بإزاحةِ السطرِ: ملفاتُ هذا المستودعِ على أسلوبينِ — نطاقٌ
    بفقرةٍ وأصنافٌ بلا إزاحةٍ، ونطاقٌ بأقواسٍ وأصنافٌ مُزاحةٌ أربعةَ أحرفٍ — فالإزاحةُ
    وحدَها تُخرجُ صنفَ اختبارٍ أساسيًّا من الطبقةِ أو ترفعُ صنفَ خدمةٍ وهوَ داخلٌ.
    """
    code = blank_noise(text)
    tokens = [(m.start(), "decl", m.group(1), m.group(2)) for m in decl_re.finditer(code)]
    tokens += [(m.start(), "attr", m.group(1), "") for m in attr_re.finditer(code)]
    tokens += [(m.start(), "scope", m.group(0), "") for m in scope_re.finditer(code)]
    tokens.sort(key=lambda t: t[0])

    stack = []       # كلُّ قوسٍ مفتوحٍ: (النطاقُ، الاسمُ) — «type» للصنفِ و«block» لغيرِهِ
    pending = None   # تصريحٌ ينتظرُ قوسَ فتحِهِ
    listed = set()

    for _, kind, first, second in tokens:
        if kind == "decl":
            pending = (first, second)
        elif kind == "attr":
            chain = [name for scope, name in stack if scope == "type"]
            if chain:
                listed.add("+".join(chain))
        elif first == "{":
            if pending:
                declared, name = pending
                stack.append(("type" if declared != "namespace" else "namespace", name))
                pending = None
            else:
                stack.append(("block", ""))
        elif first == "}":
            if stack:
                stack.pop()
            pending = None
        else:  # فاصلةٌ منهيّةٌ: نطاقٌ بفقرةٍ أو تصريحٌ بلا جسمٍ فلا يُعلَّقُ
            pending = None

    return sorted(listed)

no_namespace = []
rows = []
unclassified = []
SKIP_DIRS = {"bin", "obj", "TestResults"}
found = []
for dirpath, dirnames, filenames in os.walk(TEST_DIR):
    dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
    for fn in filenames:
        if fn.endswith(".cs"):
            found.append(os.path.join(dirpath, fn))
for path in sorted(found):
    name = os.path.basename(path)
    text = open(path, encoding="utf-8-sig", errors="replace").read()
    ns = ns_re.search(text)
    classes = test_bearing_types(text)
    if not classes:
        if fact_re.search(text) or bracketed_mysql_re.search(text):
            # ملفٌّ فيه مطالباتُ اختبارٍ موصولةٌ بقوسٍ بلا صنفٍ تحملُهُ: الصمتُ هنا يعني
            # أصنافاً لا يجري أحدٌ عليها، فلا بدَّ أن تُطبعَ لا أن تُتجاهَلَ. أمّا اسمُ
            # متغيّرِ البيئةِ في ملفِ خدمةٍ فذكرٌ لا مطالبةٌ، فلا يُنبَّهُ لهُ.
            unclassified.append(name)
        continue
    facts = len(fact_re.findall(text))
    if ns:
        # الاسمُ الكاملُ يُقرأُ من تصريحِ النطاقِ في الملفِ نفسِهِ: الفلترُ يسألُ dotnet
        # عن سلسلةٍ حرفيّةٍ، فاسمُ نطاقٍ مكتوبٌ ولا نظيرَ لهُ في الشيفرةِ يُخرجُ الصنفَ
        # من الطبقتينِ معاً ولا فشلَ يصرخُ.
        fqns = ["%s.%s" % (ns.group(1), c) for c in classes]
    else:
        fqns = list(classes)
        no_namespace.append(name)
    mysql = len(mysql_attr_re.findall(text))
    needs_db = mysql > 0
    tier = "db" if needs_db else "unit"
    rows.append({
        "file": name, "tier": tier, "facts": facts,
        "mysql_markers": mysql, "classes": fqns,
        "protected": name in {
            "BranchScopeServiceTests.cs", "CustodyBehaviorTests.cs", "CustodyContractTests.cs",
            "CustodyHandoverTests.cs", "CustodyVisibilityBehaviorTests.cs", "HrFridayGrantTests.cs",
        },
    })

db_files = [r for r in rows if r["tier"] == "db"]
unit_files = [r for r in rows if r["tier"] == "unit"]
payload = {
    "generated_by": "qa/tier_census.py",
    "rule": "db = الملفُ يستدعي MySqlFact/SHAMSTC_TEST_MYSQL؛ unit = لا يلمسُ القاعدةَ",
    "files": rows,
    "db_classes": sorted({c for r in db_files for c in r["classes"]}),
    "unit_classes": sorted({c for r in unit_files for c in r["classes"]}),
}
with open(OUT, "w", encoding="utf-8") as fh:
    json.dump(payload, fh, ensure_ascii=False, indent=1)

sys.stdout.write("FILES=%d db_files=%d unit_files=%d db_classes=%d unit_classes=%d facts_total=%d\n" % (
    len(rows), len(db_files), len(unit_files),
    len(payload["db_classes"]), len(payload["unit_classes"]),
    sum(r["facts"] for r in rows),
))
sys.stdout.write("UNIT_TIER_FILES=%s\n" % ",".join(r["file"] for r in unit_files))
sys.stdout.write("PROTECTED_DB=%s\n" % ",".join(r["file"] for r in db_files if r["protected"]))
if unclassified:
    sys.stdout.write("UNCLASSIFIED_TEST_FILES=%s\n" % ",".join(unclassified))
if no_namespace:
    # صنفٌ بلا تصريحِ نطاقٍ اسمُهُ في الفلترِ مجرَّدٌ من النطاقِ، فتُطبعُ قائمةُ
    # أولئك هنا: الاسمُ الوهميُّ يُخرجُ الحارسَ من الطبقتينِ ولا فشلَ يصرخُ.
    sys.stdout.write("NO_NAMESPACE_TEST_FILES=%s\n" % ",".join(no_namespace))
