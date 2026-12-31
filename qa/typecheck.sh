#!/usr/bin/env bash
# حارسُ أنواعِ الواجهةِ وحدَهُ، مستقلاً عن qa/run-tests.sh.
#
#   qa/typecheck.sh          # يفحصُ ويكتبُ السجلَّ في qa/logs/
#
# سببُ الاستقلالِ: طبقةُ «frontend» في run-tests.sh تُشغّلُ vitest، وvitest يحوّلُ
# TypeScriptَ تحويلًا عرضيًّا بلا فحصِ أنواعٍ، فبناءٌ مكسورٌ بالٌ يمرُّ تحتَ بوابةٍ
# خضراءَ. لذا يُطلَبُ الفحصُ أمرًا قائمًا بنفسِهِ لا طبقةً داخلَ البوابةِ — حتى لا
# يتّسِعَ سطحُ تعارضِ «qa/run-tests.sh» قبلَ قرارِ الدمجِ.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
FRONT="$ROOT/frontend"
LOGS="$ROOT/qa/logs"
mkdir -p "$LOGS"

ts="$(date +%Y%m%d-%H%M%S)"
log="$LOGS/typecheck-$ts.log"

cd "$FRONT"
rc=0
npx tsc --noEmit -p tsconfig.app.json >"$log" 2>&1 || rc=$?

errors="$(grep -c 'error TS' "$log" || true)"
echo "log=$log"
echo "tsc_exit=$rc"
echo "error_lines=$errors"
grep 'error TS' "$log" || true

if [ "$rc" -eq 0 ]; then
  echo "RESULT=clean"
else
  echo "RESULT=type-errors"
fi
exit "$rc"
