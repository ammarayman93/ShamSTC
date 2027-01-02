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
mkdir -p "$LOGS"

tier="${1:-all}"
ts="$(date +%Y%m%d-%H%M%S)"

isolated() { python "$QA/isolated_mysql.py" "$@"; }

# المنفذُ ملكيةٌ لا رقمٌ (#423): كانَ 3316 مكتوباً هنا حرفياً فإذا بهِ خادمُ شجرةِ عملٍ
# أخرى، والكتابةُ عليهِ تُجرّي صلاحياتِ هذا الفرعِ على قاعدةِ البضائعِ. الآنَ يشتقُّ
# qa/isolated_mysql.py لكلِّ شجرةٍ منفذَها، ولا تخرجُ سلسلةُ اتصالٍ إلا بعدَ برهانٍ
# حيٍّ من الخادمِ نفسِهِ (`@@port` و`@@datadir` وقاعدةُ علامةٍ).
PORT="$(isolated port)"

publish_connection() {
  # المخرجُ الوحيدُ لمتغيّراتِ القاعدةِ: اسمُ العلامةِ قراءَةٌ بعدَ برهانٍ، لا بناءٌ على
  # افتراضٍ. الفشلُ هنا نهايةُ السلّمِ لا تحذيرٌ في وسطِ السجلِ.
  local db
  db="$(isolated owner-db "$PORT")" || {
    echo "مرفوضٌ: لا علامةَ ملكيةً مقروءةً على المنفذِ $PORT. إن كانَ خادمَ هذهِ الشجرةِ" \
         "فاكتبِ العلامةَ: python qa/isolated_mysql.py claim $PORT" >&2
    return 1
  }
  if [ -z "$db" ]; then
    echo "مرفوضٌ: owner-db أعادَ اسماً فارغاً على المنفذِ $PORT" >&2
    return 1
  fi
  case "$db" in
    shamstc_qa_owner_*) : ;;
    *) echo "مرفوضٌ: اسمُ العلامةِ «$db» لا يبدأُ بـshamstc_qa_owner_" >&2; return 1 ;;
  esac
  export SHAMSTC_QA_PORT="$PORT" SHAMSTC_QA_OWNER_DB="$db"
  echo "SHAMSTC_QA_PORT=$PORT SHAMSTC_QA_OWNER_DB=$db"
}

start_isolated() {
  # بوابةُ CI (البندُ 3.1): وعاءٌ حلقيٌّ جاهزٌ لا «mysqld.exe» تُقيمُهُ هذهِ الشجرةُ، فبرهانُ
  # مجلدِ البياناتِ مستحيلٌ من هناك. التصريحُ شرطتانِ لا واحدةٌ: QA_MYSQL_EXTERNAL تُسمّي
  # الخادمَ، وQA_EXTERNAL_OWNED=1 تقولُ عنهُ «رَمِيٌّ» — وعندها تُكتَبُ علامةٌ حيّةٌ داخلَهُ
  # فتصيرُ كلُّ كتابةٍ وكلُّ إطفاءٍ محكومَينِ بالعلامةِ لا بالتصريحِ. لا متغيّرُ بيئةٍ يُرخي
  # الحارسَ: من بلا تصريحٍ يفشلُ السلّمُ بصوتٍ عالٍ ولا يكتبُ على خادمِ غيرِهِ.
  if [ -n "${QA_MYSQL_EXTERNAL:-}" ]; then
    local ext_port
    ext_port="$(printf '%s' "$QA_MYSQL_EXTERNAL" | sed -n 's/.*[Pp][Oo][Rr][Tt]=\([0-9]\{1,5\}\).*/\1/p')"
    PORT="${ext_port:-3306}"
    if [ "${QA_EXTERNAL_OWNED:-}" != "1" ]; then
      echo "QA_MYSQL_EXTERNAL مضبوطٌ بلا QA_EXTERNAL_OWNED=1 على المنفذِ $PORT:" >&2
      echo "لا تُكتَبُ قاعدةُ اختبارٍ على خادمٍ لم يصرّحْ أحدٌ بأنَّهُ رَمِيٌّ. في CI تُضافُ" >&2
      echo "QA_EXTERNAL_OWNED: \"1\" إلى env خطوةِ القاعدةِ (وعاءُ mysql:8.0 وحدَهُ)." >&2
      exit 2
    fi
    isolated claim "$PORT" external
    export SHAMSTC_TEST_MYSQL="$QA_MYSQL_EXTERNAL"
    echo "QA_MYSQL_EXTERNAL=declared-throwaway (port $PORT) -> $SHAMSTC_TEST_MYSQL"
    publish_connection || exit 2
    prepare_legacy_copy
    return
  fi
  local rc=0
  isolated assert-owned "$PORT" || rc=$?
  case "$rc" in
    0) echo "isolated mysql owned by this worktree on 127.0.0.1:$PORT" ;;
    1) echo "starting isolated mysql on 127.0.0.1:$PORT"
       isolated start "$PORT" ;;
    *) echo "مرفوضٌ: $PORT يخدمُ خادماً لا تملِكُهُ هذهِ الشجرةُ — لا نزوحَ إلى منفذٍ آخرَ" \
            "خلفَ ظهرِ الحاجزِ ولا مسَّ لهُ. الحكمُ مطبوعٌ أعلاه." >&2
       exit 2 ;;
  esac
  publish_connection || exit 2
  # سقفُ الانتظارِ صريحٌ لا افتراضيٌّ: قياسُ هذا الخادمِ تحتَ عاصفةِ DDL اصطناعيةٍ (12 عاملاً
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
  # فتصبحُ المرةُ الثانيةُ فوقَ مخططٍ مُرقّى. الفشلُ هنا نهايةُ السلّمِ: تخطٍّ واحدٌ
  # بلا سببٍ مكتوبٍ = بوابةٌ لم تُقَسْ، لا بوابةٌ خضراءُ.
  local log="$LOGS/legacy-snapshot-$ts.log"
  if python "$QA/legacy_snapshot.py" build >"$log" 2>&1; then
    export SHAMSTC_LEGACY_UPGRADE_MYSQL="Server=127.0.0.1;Port=$PORT;Uid=root;Pwd=;Database=shamstc_legacy_snap"
    echo "SHAMSTC_LEGACY_UPGRADE_MYSQL=<proved loopback server>/shamstc_legacy_snap"
    tail -1 "$log"
  else
    echo "LEGACY_SNAPSHOT_BUILD=FAILED — لا تُصدَّرُ سلسلةُ الترقيةِ؛ انظرْ $log" >&2
    tail -5 "$log" >&2
    exit 3
  fi
}

census_fresh() {
  # الجردُ مشتقٌّ لا موصولٌ باليدِ: tiers.json متجاهَلٌ في git، فمن كُتِبَ بعدَهُ صنفُ
  # اختبارٍ وجرى السلّمُ بلا إعادةِ تسويةٍ، استُبعِدَ الصنفُ من الفلترِ ولا فشلَ يصرخُ.
  # العبرةُ بأحدثِ ملفِ اختبارٍ لا بوجودِ الملفِ: غائبٌ أو قديمٌ حدَّهُ يعيدُ التوليدَ.
  # وسلّمُ «backend» بلا فلترٍ يسألُ الجردَ في حارسِ الطبقاتِ، فهوَ الآخرُ لا يجوزُ أن
  # يُجري أصنافاً على تسويةٍ قديمةٍ ترمي بالفشلِ على الملفِ لا على الشيفرةِ.
  if [ ! -f "$QA/tiers.json" ] || [ -n "$(find "$ROOT/tests/ISPSystem.Tests" -name '*.cs' \
      -not -path '*/bin/*' -not -path '*/obj/*' -newer "$QA/tiers.json" -print -quit 2>/dev/null)" ]; then
    # كلُّ الكلامِ إلى stderr: الدالةُ تُستدعى داخلَ "$( )"، فما يُطبعُ في stdout
    # يدخلُ نصَّ الفلترِ نفسِهِ ويُفسِدُهُ.
    echo "tiers.json stale or absent -> regenerating census" >&2
    python "$QA/tier_census.py" >&2 || { echo "مرفوضٌ: فشلَ توليدُ الجردِ" >&2; exit 3; }
  fi
}

tier_filter() {
  census_fresh
  # وفوقَ ذلكَ كلِّهِ: الفلترُ الفارغُ كانَ يمرُّ صامتاً فيُشغَّلَ المجموعَةُ كلُّها، والآنَ
  # فشلٌ يسمّي الطبقةَ. تُقرأُ النتيجةُ في إسنادٍ خارجَ "$()" مباشرةً لأنَّ الفاشلَ داخلَ
  # الإسنادِ يُنهي السكربتَ تحتَ set -e، أما داخلَ وسطيْ الدالةِ فلا.
  local out
  out="$(python "$QA/tier_query.py" "$1")" || { echo "مرفوضٌ: tier_query '$1' فشلَ" >&2; exit 3; }
  if [ -z "$out" ]; then
    echo "مرفوضٌ: طبقةُ '$1' بلا أصنافٍ في qa/tiers.json — شغّلْ qa/run-tests.sh census" >&2
    exit 3
  fi
  printf '%s' "$out"
}

run_backend() {
  local name="$1" filter="${2:-}"
  local log="$LOGS/backend-$name-$ts.log" trx="$LOGS/backend-$name-$ts.trx"
  local args=(dotnet test tests/ISPSystem.Tests/ISPSystem.Tests.csproj -c Release --nologo)
  if [ -n "$filter" ]; then
    args+=(--filter "$filter")
    echo "backend tier=$name filter=<class-list of ${#filter} chars> log=$log"
  elif [ "$name" = "all" ]; then
    # «بلا فلترَ» مقصودةٌ في backend/all وحدَهما: المجموعَةُ كلُّها هي الطبقةُ المطلوبةُ.
    echo "backend tier=$name filter=<whole assembly, by request> log=$log"
  else
    echo "مرفوضٌ: طبقةُ '$name' مسماةٌ وتُطلَبُ بلا فلترٍ — هذا تشغيلُ كلِّ شيءٍ بلبوسِ طبقةٍ." >&2
    exit 2
  fi
  args+=(--logger "trx;LogFileName=$(basename "$trx")" --results-directory "$LOGS")
  ( cd "$ROOT" && "${args[@]}" ) 2>&1 | tee "$log"
}

case "$tier" in
  quick)   filter="$(tier_filter unit)";  run_backend "quick" "$filter" ;;
  unit)    filter="$(tier_filter unit)";  run_backend "unit" "$filter" ;;
  db)      start_isolated; filter="$(tier_filter db)"; run_backend "db" "$filter" ;;
  backend) start_isolated; census_fresh; run_backend "all" "" ;;
  frontend)
    echo "frontend tier -> frontend-$ts.log"
    ( cd "$ROOT/frontend" && npm run test -- --run ) 2>&1 | tee "$LOGS/frontend-$ts.log"
    ;;
  all)
    start_isolated
    # «all» بلا فلترٍ، لكنَّ حارسَ الطبقاتِ يقرَأُ tiers.json: تسويةٌ قديمةٌ تُحمِرُ السلّمَ
    # بلا عيبٍ في الشيفرةِ — وهوَ ما فعلَهُ هذا الفرعُ حتى 2026-12-30.
    census_fresh
    run_backend "all" ""
    ( cd "$ROOT/frontend" && npm run test -- --run ) 2>&1 | tee "$LOGS/frontend-$ts.log"
    ;;
  census)  python "$QA/tier_census.py" ;;
  *) echo "tier must be one of: quick | unit | db | backend | frontend | all | census" >&2; exit 2 ;;
esac

echo "logs under $LOGS"
