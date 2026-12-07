#!/bin/bash
# كنسُ ملفات .js الظلَّةِ عن مصادر الواجهةِ React (#27).
#
# بلا جذرٍ ثابتٍ كانَ السكربتُ يعملُ من مجلدِ المنادِي: rm -rf frontend/dist
# ثم find pages -delete تسقطُ في أيِّ مجلدٍ آخرَ فيه pages، فتُمحو شيفرةٌ لا ظلَّ لها.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/frontend/src"

echo "جاري تنظيف الملفات المكررة في Frontend..."
[ -f "$ROOT/frontend/package.json" ] || { echo "خطأ: لا frontend/package.json تحت $ROOT — نفّذْهُ من المستودعِ المطبوعِ" >&2; exit 1; }
[ -d "$SRC" ] || { echo "خطأ: لا مجلد $SRC" >&2; exit 1; }

rm -rf "$ROOT/frontend/dist"

cd "$SRC"
REMOVED=0
for dir in pages components context services api; do
  [ -d "$dir" ] || continue
  n="$(find "$dir" -name "*.js" -type f -print -delete | wc -l | tr -d ' ')"
  REMOVED=$((REMOVED + n))
done

echo "تم التنظيف بنجاح! ($REMOVED ملفًّا محذوف)"
