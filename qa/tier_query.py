"""يطبعُ فلترَ dotnet test لطبقةٍ من qa/tiers.json.
الطبقةُ تُشتَقُّ من تصنيفِ الملفاتِ لا من [Trait]: الملفاتُ المحميّةُ لا تُعدَّلُ لإضافةِ وسومٍ.
"""
import json
import os
import sys

QA = os.path.dirname(os.path.abspath(__file__))
tiers = json.load(open(os.path.join(QA, "tiers.json"), encoding="utf-8"))
tier = (sys.argv[1] if len(sys.argv) > 1 else "unit").strip().lower()

key = {"unit": "unit_classes", "db": "db_classes", "quick": "unit_classes"}.get(tier)
if key is None:
    sys.stderr.write("unknown tier: %s\n" % tier)
    raise SystemExit(2)

classes = tiers.get(key) or []
if not classes:
    sys.stderr.write("tiers.json has no %s entries; run qa/tier_census.py\n" % key)
    raise SystemExit(3)

sys.stdout.write("(" + "|".join("FullyQualifiedName~%s" % c for c in classes) + ")")
