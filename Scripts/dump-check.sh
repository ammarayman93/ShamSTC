#!/usr/bin/env bash
# ============================================================================
# فحصُ ملفٍّ نسخٍ قبلَ أن تُصدّقَه (#158) — يجيبُ عن ثلاثةٍ بأسطرٍ قليلة:
#   من أين جاءَ هذا الملف؟ وهل فيه مشتركون فعلاً أم قاعدةٌ فارغةٌ بحجمٍ كبير؟
#   وهل يستوردُ بلا أخطاء؟
#
# الاستخدام:
#   bash Scripts/dump-check.sh backup.sql              # قراءةٌ فقط (لا سيرفر)
#   bash Scripts/dump-check.sh backup.sql.gz           # نفسُه مع gzip
#   bash Scripts/dump-check.sh backup.sql --import     # استيرادٌ لحجمٍ رميٍّ وعدٌّ دقيق
#   bash Scripts/dump-check.sh backup.sql --import --db isp_check
#   bash Scripts/dump-check.sh --grab isp_portal       # انسحبِ القاعدةَ من سيرفرٍ ثم افحصها
#   bash Scripts/dump-check.sh --grab isp_portal --to /e/Backups
#
# السيرفرُ للسحبِ وللاستيرادِ من البيئة (لا أسرارَ في السكربت ولا في سطرِ الأمر):
#   MYSQL_HOST (127.0.0.1)  MYSQL_PORT (3306)  MYSQL_USER (root)  MYSQL_PASSWORD
# بلا MYSQL_PASSWORD يسألُكَ mysql نفسُه عن كلمةِ المرورِ على الطرفية — لا تكتبها
# في ملفٍ ولا في المحادثة.
#
# لا يكتبُ في القاعدةِ الحاليةِ إطلاقاً: الاستيرادُ في قاعدةٍ جديدةٍ يخلقُها هو
# ويحذفُها في آخرِه إلا بـ --keep. نسخةُ الإنتاجِ الحقيقية لا تُلمسُ من هنا.
#
# pipefail ليسَ زينةً: «mysqldump | gzip» بلا أنبوبٍ صارمٍ ينجحُ متى نجحَ gzip
# وحده، فنظنُّ أن النسخةَ كاملةٌ وهي مقطوعةٌ في منتصفِها.
# ============================================================================
set -uo pipefail

FAILS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
head2(){ printf '\n\033[1m%s\033[0m\n' "$1"; }

FILE="${1:-}"
[ $# -gt 0 ] && shift
case "$FILE" in
  -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
esac
IMPORT=0
KEEP=0
GRAB=0
DB="dump_check"
GRAB_DB=""
TO_DIR="${HOME}/Downloads"
if [ "$FILE" = "--grab" ]; then
  GRAB=1; GRAB_DB="${1:-}"; [ $# -gt 0 ] && shift; FILE=""
fi
while [ $# -gt 0 ]; do
  case "$1" in
    --import) IMPORT=1 ;;
    --keep)   KEEP=1 ;;
    --to)     TO_DIR="${2:-$HOME/Downloads}"; shift ;;
    --db)     DB="${2:-dump_check}"; shift ;;
    -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
    *) echo "؟ خيارٌ غيرُ معروف: $1 (انظر --help)"; exit 2 ;;
  esac
  shift
done

# اسمُ القاعدةِ الرميَّةِ يصلُ إلى drop database كما هو، فلا يُترَكُ حرفٌ فيه للهواء:
# --db isp_portal خطأً كان يُمحو القاعدةَ الحيَّةَ كلَّها قبلَ أن تُصدّقَ أنه فحصٌ.
case "$DB" in
  ""|*[!A-Za-z0-9_]*) bad "اسمُ القاعدةِ الرميَّةِ غيرُ صالح: '$DB' — الحروفُ والأرقامُ و_ فقط (مثال: --db dump_check)"; exit 2 ;;
esac
case "$DB" in
  mysql|sys|information_schema|performance_schema) bad "«$DB» قاعدةُ النظامِ — لا تُلمسُ من هنا"; exit 2 ;;
esac

# سيرفرُ القراءةِ والكتابةِ كلُّه من البيئة؛ كلمةُ المرورِ عبرَ MYSQL_PWD فلا تظهرُ
# في سطرِ الأمرِ ولا في قائمةِ العمليات.
MYHOST="${MYSQL_HOST:-127.0.0.1}"; MYPORT="${MYSQL_PORT:-3306}"; MYUSER="${MYSQL_USER:-root}"
[ -n "${MYSQL_PASSWORD:-}" ] && export MYSQL_PWD="$MYSQL_PASSWORD"
my()  { mysql --protocol=TCP -h "$MYHOST" -P "$MYPORT" -u "$MYUSER" "$@"; }
mine() { mysql --protocol=TCP -h "$MYHOST" -P "$MYPORT" -u "$MYUSER" -N -B "$@"; }

if [ "$GRAB" = 1 ]; then
  case "$GRAB_DB" in
    ""|*[!A-Za-z0-9_]*) bad "اسمُ القاعدةِ للمسحوبِ غيرُ صالح: '$GRAB_DB' — مثال: bash Scripts/dump-check.sh --grab isp_portal"; exit 1 ;;
  esac
  head2 "سحبُ \"$GRAB_DB\" من $MYHOST:$MYPORT"
  if ! my -e 'select 1' >/dev/null 2>&1; then
    bad "لا وصولَ إلى mysql على $MYHOST:$MYPORT بالمستخدمِ $MYUSER — اضبطِ البيئةَ (أو اكتبْ كلمةَ المرورِ حينَ يسألُكَ mysql)"
    exit 1
  fi
  NT=$(mine -e "select count(*) from information_schema.tables where table_schema='$GRAB_DB'" 2>/dev/null)
  if [ "${NT:-0}" = "0" ]; then
    bad "لا قاعدةَ باسمِ $GRAB_DB على هذا السيرفر (صفرَ جدول)"; exit 1
  fi
  ok "$NT جدولاً في $GRAB_DB"
  mkdir -p "$TO_DIR" 2>/dev/null
  FILE="${TO_DIR}/local_${GRAB_DB}_$(date +%Y%m%d_%H%M%S).sql.gz"
  if mysqldump --protocol=TCP -h "$MYHOST" -P "$MYPORT" -u "$MYUSER" \
       --single-transaction --routines --triggers --default-character-set=utf8mb4 \
       "$GRAB_DB" | gzip >"$FILE"; then
    ok "نُسخَ إلى $FILE ($(wc -c <"$FILE" | tr -d ' ') بايت)"
    gzip -t "$FILE" && ok "الملفُ سليمُ الضغط" || bad "الملفُ تالفٌ بعدَ الضغط"
  else
    bad "فشلَ mysqldump — راجعْ صلاحياتِ المستخدمِ على $GRAB_DB"; exit 1
  fi
  printf '\n'
fi

[ -n "$FILE" ] || { sed -n '2,22p' "$0"; exit 2; }
[ -f "$FILE" ] || { printf '\033[31m✗ لا ملفّ: %s\033[0m\n' "$FILE"; exit 1; }

case "$FILE" in
  *.gz)       CAT="gzip -dc" ;;
  *.enc)      printf '\033[31m✗ %s ملفٌّ مشفَّر — لا يُقرأ منه شيءٌ قبل فكِّ التشفيرِ بـ POST /api/backup/restore-encrypted أو GET /api/backup/verify/{file}، أو: bash Scripts/drive-setup.sh --check\033[0m\n' "$FILE"; exit 1 ;;
  *)          CAT="cat" ;;
esac

printf '\033[1mفحصُ نسخةٍ: %s (%s)\033[0m\n' "$FILE" "$(wc -c <"$FILE" | tr -d ' ') بايت"

# ---------------------------------------------------------------------------
head2 "1) من أين جاءَ هذا الملف؟"
# ---------------------------------------------------------------------------
SRC="$($CAT "$FILE" 2>/dev/null | grep -m1 -E '^-- Host: ')"
if [ -n "$SRC" ]; then
  printf '    %s\n' "$SRC"
  case "$SRC" in
    *"Host: 127.0.0.1"*|*"Host: localhost"*)
      warn "المصدرُ محليٌّ (127.0.0.1) — هذه نسخةٌ من جهازٍ أو من حاويةٍ على نفسِ الجهاز، لا من سيرفرٍ بعيد. إن كنتَ تظنُّها نسخةَ الإنتاجِ فراجعْ من أين نزّلتَها." ;;
    *) ok "المصدرُ مضيفٌ خارجيٌّ — يبدو أنها نسخةُ السيرفر." ;;
  esac
else
  warn "لا سطرَ «-- Host» في الرأس (ملفٌّ مقطوعٌ أو مُصدَّرٌ من أداةٍ أخرى كـ phpMyAdmin؟)"
fi
$CAT "$FILE" 2>/dev/null | grep -m1 -E '^-- Server version' | sed 's/^/    /'

# ---------------------------------------------------------------------------
head2 "2) الجداولُ وما فيها من صفوف (عدٌّ من نصِّ الـ INSERT)"
# ---------------------------------------------------------------------------
# mysqldump يكتبُ كلَّ عبارة INSERT في سطرٍ واحد، فعددُ السطورِ = عباراتٍ،
# وعددُ "),(" داخلَها + 1 = الصفوف. لا سيرفرَ يلزمُ لهذا التقدير.
TSV="${TMPDIR:-/tmp}/dumpcheck_$$.tsv"
$CAT "$FILE" 2>/dev/null | awk '
  /^CREATE TABLE/ { t=$3; gsub(/[`(^]/,"",t); tables[t]=1 }
  /^INSERT INTO/  { t=$3;   gsub(/[`(]/,"",t)
                    r=gsub(/\),\(/,"),(") + 1
                    rows[t]+=r }
  END {
    for (x in tables) printf "%s\t%d\n", x, (x in rows ? rows[x] : 0)
    for (x in rows)   if (!(x in tables)) printf "%s\t%d\n", x, rows[x]
  }' | sort >"$TSV"

NTAB=$(wc -l <"$TSV" | tr -d ' ')
TOTAL=$(awk -F'\t' '{s+=$2} END{print s+0}' "$TSV")
ok "$NTAB جدولاً، ~$TOTAL صفاً في الـ dump كلِّه"

# ما يهمُّنا بالاسم: إن كانت فارغةً فالنسخةُ لا تُرجِعَ عملاً
for t in clients users subscriptions invoices payments tickets products materials; do
  n=$(awk -F'\t' -v k="$t" 'tolower($1)==k {print $2; exit}' "$TSV")
  [ -n "$n" ] || n="-"
  printf '    %-14s %s\n' "$t" "$n"
  [ "$n" = "0" ] && case "$t" in clients|subscriptions|invoices) warn "$t: صفرٌ — لا مشتركَ في هذه النسخة" ;; esac
done
head -n 12 "$TSV" | awk -F'\t' '$2>0 {printf "    %-24s %s صف\n", $1, $2}'

# ---------------------------------------------------------------------------
head2 "3) سلامةُ النصِّ قبلَ الاستيراد"
# ---------------------------------------------------------------------------
$CAT "$FILE" 2>/dev/null | grep -q 'Dump completed' \
  && ok "الـ dump مختومٌ بـ Dump completed (غيرُ مقطوع)" \
  || warn "لا سطرَ «Dump completed» — قد يكونُ الرفعُ انقطعَ في منتصفِه، فاستوردْه على قاعدةٍ رميَّةٍ أولاً"
$CAT "$FILE" 2>/dev/null | grep -qi 'DEFINER=' \
  && warn "فيه DEFINER (رُؤية/مُحفِّزاتٌ بصاحبِ قاعدةٍ محدّد) — على سيرفرٍ جديدٍ استبدلْه بـ DEFINER=\`root\`@\`%\` أو احذفْه" \
  || ok "بلا DEFINER"
NUPPER=$($CAT "$FILE" 2>/dev/null | grep -cE '^CREATE TABLE `[A-Z]')
NLOWER=$($CAT "$FILE" 2>/dev/null | grep -cE '^CREATE TABLE `[a-z]')
printf '    أسماءُ الجداولِ في الملف: %s ببدايةٍ كبيرةٍ و %s ببدايةٍ صغيرة\n' "$NUPPER" "$NLOWER"
if [ "$NLOWER" -gt "$NUPPER" ] && [ "$(uname -s)" != "Linux" ]; then
  warn "الملفُ بأسماءَ صغيرة (نُسخَ من ويندوز). على لينكس فعّلْ lower_case_table_names=1 قبلَ أولِ تهيئةٍ لحجمِ القاعدة، وإلا بحثَ الكودُ عن \`Users\` فلم يجدَ users (§9.1)"
fi

# ---------------------------------------------------------------------------
if [ "$IMPORT" = 1 ]; then
  head2 "4) استيرادٌ في قاعدةٍ رميَّةٍ وعدٌّ دقيق"
  if ! my -e 'select 1' >/dev/null 2>&1; then
    bad "لا وصولَ إلى mysql على $MYHOST:$MYPORT بالمستخدمِ $MYUSER — اضبطِ البيئةَ ثم أعدِ المحاولة"
  elif [ "$(mine -e "select count(*) from information_schema.tables where table_schema='$DB'" 2>/dev/null)" != "0" ]; then
    # قاعدةٌ فيها جداولُ ليست القاعدةَ الرميَّةَ التي يخلقُها هذا السكربتُ، فحذفُها
    # هنا محوُ عملٍ بشريٍّ بأمرِ فحصِ ملفٍ. الإبقاءُ على الاسمِ بيدِ من كتبَهُ.
    bad "«$DB» قائمةٌ وفيها جداولُ — لا نمحوها لنجعلَ منها قاعدةً رميَّةً. مرِّرْ --db dump_check أو احذفْها بيدِكَ إن كنتَ متأكّداً."
    exit 1
  else
    my -e "drop database if exists \`$DB\`; create database \`$DB\` character set utf8mb4;" \
      || bad "تعذّرَ إنشاءُ $DB"
    if $CAT "$FILE" | my "$DB" 2>"C:/tmp/dumpcheck_err_$$.log"; then
      ok "استُوردَ إلى $DB بلا أخطاء"
    else
      bad "الاستيرادُ ردّد أخطاءً ($(wc -l <"C:/tmp/dumpcheck_err_$$.log" | tr -d ' ') سطر):"
      head -n 6 "C:/tmp/dumpcheck_err_$$.log" | sed 's/^/      /'
    fi
    for t in clients users subscriptions invoices payments; do
      r=$(awk -F'\t' -v k="$t" 'tolower($1)==k {print $1; exit}' "$TSV")
      [ -n "$r" ] || continue
      n=$(mine "$DB" -e "select count(*) from \`$r\`" 2>/dev/null)
      printf '    %-14s %s صف (دقيق)\n' "$t" "${n:-؟}"
    done
    [ "$KEEP" = 1 ] || my -e "drop database if exists \`$DB\`" >/dev/null 2>&1
    [ "$KEEP" = 1 ] && ok "أُبقيَتُ $DB كما أمرتَ (--keep)" || ok "حُذفتِ القاعدةُ الرميّة"
  fi
  rm -f "C:/tmp/dumpcheck_err_$$.log" 2>/dev/null
fi

rm -f "$TSV" "C:/tmp/dumpcheck_$$.tsv" /tmp/dumpcheck_$$.tsv 2>/dev/null
printf '\n'
if [ "$FAILS" -gt 0 ]; then printf '\033[31m✗ %s حاجز.\033[0m\n' "$FAILS"; exit 1; fi
printf '\033[32m✓ الملفُ مقروء. للاستيرادِ على جهازِك راجعْ §9.1 في DEPLOY-AR.md.\033[0m\n'
