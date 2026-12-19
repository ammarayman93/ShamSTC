#!/usr/bin/env bash
# نقطةُ الدخولِ الواحدةِ لاختباراتِ المشروعِ.
#   qa/run-tests.sh quick     # الطبقةُ الخاليةُ من القاعدةِ (تصنيفٌ لا وسومٌ)
#   qa/run-tests.sh unit      # نفسُها: كلُّ ما لا يلمسُ MySQL
#   qa/run-tests.sh db        # يقيمُ القاعدةَ المعزولةَ أولاً ثم طبقةَ القاعدةِ فقط
#   qa/run-tests.sh backend   # المجموعةُ الخلفيّةُ كاملةً
#   qa/run-tests.sh frontend  # اختباراتُ الواجهةِ
#   qa/run-tests.sh all       # الخلفيّةُ ثم الواجهةُ
#   qa/run-tests.sh census    # يعيدُ توليدَ qa/tiers.json
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
QA="$ROOT/qa"
LOGS="$QA/logs"
PORT="${QA_MYSQL_PORT:-3316}"
mkdir -p "$LOGS"

tier="${1:-all}"
ts="$(date +%Y%m%d-%H%M%S)"

start_isolated() {
  if python "$QA/isolated_mysql.py" status 2>/dev/null | grep -q '"reachable": true'; then
    echo "isolated mysql already reachable on $PORT"
  else
    echo "starting isolated mysql on 127.0.0.1:$PORT"
    python "$QA/isolated_mysql.py" start "$PORT"
  fi
  # سقفُ الانتظارِ صريحٌ لا افتراضيٌّ: قياسُ هذا الخادمِ تحتَ عاصفةِ DDL اصطناعيةٍ (12 عاملًا
  # يخلقونَ 120 جدولاً مع حِملِ معالِجٍ) أعطى اتصالاً أقصاهُ 0.214 ثانيةً، والافتراضيُّ في
  # MySqlConnector 15 ثانيةً. المقيسُ في التشغيلِ الكاملِ أنَّ الضغطَ داخلُ عمليةِ الاختبارِ
  # نفسها لا في الردِّ على الشبكةِ، فتُترَكُ للمهلةِ فسحةٌ لا تُغيّرُ حكماً ولا تُطفئُ فحصاً.
  export SHAMSTC_TEST_MYSQL="Server=127.0.0.1;Port=$PORT;Uid=root;Pwd=;Connect Timeout=60"
  echo "SHAMSTC_TEST_MYSQL=$SHAMSTC_TEST_MYSQL"
  prepare_legacy_copy
}

prepare_legacy_copy() {
  # البندُ ١٩: الترقيةُ على نسخةٍ قديمةٍ قياسٌ لا تخطٍّ. تُبنى اللقطةُ من مخططٍ فقط
  # (بلا صفوفَ حقيقيّةٍ) ثم تُسقَطُ وتُعادُ قبلَ كلِّ تشغيلٍ، لأنَّ الاختبارَ يرقّيها
  # فتصبحُ المرةُ الثانيةُ فوقَ مخططٍ مُرقّى. فشلُ البناءِ يُطبعُ تحذيراً صريحاً:
  # تخطٍّ واحدٌ بلا سبب مكتوبٍ = بوابةٌ لم تُقَسْ، لا بوابةٌ خضراءُ.
  local log="$LOGS/legacy-snapshot-$ts.log"
  if python "$QA/legacy_snapshot.py" build >"$log" 2>&1; then
    export SHAMSTC_LEGACY_UPGRADE_MYSQL="Server=127.0.0.1;Port=$PORT;Uid=root;Pwd=;Database=shamstc_legacy_snap"
    echo "SHAMSTC_LEGACY_UPGRADE_MYSQL=<loopback isolated server>/shamstc_legacy_snap"
    tail -1 "$log"
  else
    echo "LEGACY_SNAPSHOT_BUILD=FAILED — اختبارُ الترقيةِ سيتخطّى؛ انظرْ $log" >&2
  fi
}

tier_filter() {
  # الجردُ مشتقٌّ لا موصولٌ باليدِ: tiers.json متجاهَلٌ في git، فمن كُتِبَ بعدَهُ صنفُ
  # اختبارٍ وجرى السلّمُ بلا إعادةِ تسويةٍ، استُبعِدَ الصنفُ من الفلترِ ولا فشلَ يصرخُ.
  # العبرةُ بأحدثِ ملفِ اختبارٍ لا بوجودِ الملفِ: غائبٌ أو قديمٌ حدَّهُ يعيدُ التوليدَ.
  if [ ! -f "$QA/tiers.json" ] || [ -n "$(find "$ROOT/tests/ISPSystem.Tests" -name '*.cs' \
      -not -path '*/bin/*' -not -path '*/obj/*' -newer "$QA/tiers.json" -print -quit 2>/dev/null)" ]; then
    # كلُّ الكلامِ إلى stderr: الدالةُ تُستدعى داخلَ "$( )"، فما يُطبعُ في stdout
    # يدخلُ نصَّ الفلترِ نفسِهِ ويُفسِدُهُ.
    echo "tiers.json stale or absent -> regenerating census" >&2
    python "$QA/tier_census.py" >&2 2>&1
  fi
  python "$QA/tier_query.py" "$1"
}

run_backend() {
  local name="$1"; shift
  local log="$LOGS/backend-$name-$ts.log" trx="$LOGS/backend-$name-$ts.trx"
  local args=(dotnet test tests/ISPSystem.Tests/ISPSystem.Tests.csproj -c Release --nologo)
  if [ "$#" -gt 0 ] && [ -n "$1" ]; then
    args+=(--filter "$1")
    echo "backend tier=$name filter=<class-list of ${#1} chars> log=$log"
  else
    echo "backend tier=$name filter=<none> log=$log"
  fi
  args+=(--logger "trx;LogFileName=$(basename "$trx")" --results-directory "$LOGS")
  ( cd "$ROOT" && "${args[@]}" ) 2>&1 | tee "$log"
}

case "$tier" in
  quick)   run_backend "quick" "$(tier_filter unit)" ;;
  unit)    run_backend "unit" "$(tier_filter unit)" ;;
  db)      start_isolated; run_backend "db" "$(tier_filter db)" ;;
  backend) start_isolated; run_backend "all" "" ;;
  frontend)
    echo "frontend tier -> frontend-$ts.log"
    ( cd "$ROOT/frontend" && npm run test -- --run ) 2>&1 | tee "$LOGS/frontend-$ts.log"
    ;;
  all)
    start_isolated
    run_backend "all" ""
    ( cd "$ROOT/frontend" && npm run test -- --run ) 2>&1 | tee "$LOGS/frontend-$ts.log"
    ;;
  census)  python "$QA/tier_census.py" ;;
  *) echo "tier must be one of: quick | unit | db | backend | frontend | all | census" >&2; exit 2 ;;
esac

echo "logs under $LOGS"
