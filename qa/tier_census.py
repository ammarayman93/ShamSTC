"""يُحصّي ملفاتِ الاختبارِ تصنيفيّاً: الطبقةُ تُقرأ من الأسماءِ لا من الوسومِ،
لأنَّ ثمانيةَ ملفاتٍ محميّةٍ لا يُسمحُ بتعديلِها لإضافةِ [Trait].
المُخرجاتُ qa/tiers.json: قائمةُ أسماءِ Classes كاملةً لكلِّ طبقةٍ.
"""
import json
import os
import re
import sys

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEST_DIR = os.path.join(REPO, "tests", "ISPSystem.Tests")
OUT = os.path.join(REPO, "qa", "tiers.json")

ns_re = re.compile(r"^\s*namespace\s+([A-Za-z0-9_.]+)\s*;?", re.M)
class_re = re.compile(r"^\s*(?:public|internal)\s+(?:sealed\s+|static\s+|abstract\s+|partial\s+)*class\s+([A-Za-z0-9_]+)", re.M)
fact_re = re.compile(r"\[\s*(Fact|Theory)\b")
mysql_attr_re = re.compile(r"\bMySqlFact\b|\bMySqlTheory\b|SHAMSTC_TEST_MYSQL")
http_re = re.compile(r"\bWebApplicationFactory\b|IClassFixture|IClassCollection")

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
    classes = class_re.findall(text)
    if not classes:
        if fact_re.search(text) or mysql_attr_re.search(text):
            # ملفٌّ فيه مطالباتُ اختبارٍ بلا صنفٍ مألوفٍ: الصمتُ هنا يعني أصنافاً لا يجري
            # أحدٌ عليها، فلا بدَّ أن تُطبعَ لا أن تُتجاهَلَ.
            unclassified.append(name)
        continue
    nspace = ns.group(1) if ns else "ISPSystem.Tests"
    facts = len(fact_re.findall(text))
    mysql = len(mysql_attr_re.findall(text))
    needs_db = mysql > 0
    tier = "db" if needs_db else "unit"
    fqns = ["%s.%s" % (nspace, c) for c in classes]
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
