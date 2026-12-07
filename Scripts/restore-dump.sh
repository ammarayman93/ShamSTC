#!/usr/bin/env bash
# ============================================================================
# استعادةُ قاعدةِ بياناتٍ من ملفٍّ بيدِك (#162) — على هذا الجهازِ أو على السيرفر.
#
# الاستخدام (من جذرِ المستودع):
#   bash Scripts/restore-dump.sh نسخة.sql.gz              # فحصٌ وخطةٌ: لا يلمسُ شيئاً (افتراضياً)
#   bash Scripts/restore-dump.sh نسخة.sql.gz --apply      # نفّذ: أمانٌ ثم استيرادٌ ثم مقارنةٌ
#   bash Scripts/restore-dump.sh نسخة.sql --db isp_system --apply
#
# الترتيبُ لا اجتهادَ فيه: لا استيرادَ قبل أن يرى المرءُ ما في الملفِّ وما في
# القاعدةِ الآن، ولا استيرادَ بلا نسخةِ أمانٍ تُرجِعُ ما كان قبلَه (§9.1 في DEPLOY-AR.md).
#
# ما لا يفعلُه السكربتُ إطلاقاً: لا يمسُ قاعدةً غيرَ المسماةِ بـ --db، لا يحذفُ
# جداولَ، لا يوقِفُ حاوياتٍ، ولا يقرأُ كلمةَ المرورِ من سطرِ الأوامر (MYSQL_PWD فقط).
# النسخُ المشفّرةُ (.enc) ليست من هنا: لها لوحةُ الاستعادةِ أو restore-encrypted.
#
# pipefail هو ما يجعلُ «نسخةَ الأمانِ» وعداً لا أمنيةً: mysqldump | gzip ينجحُ
# بنجاحِ gzip وحدَها، فموتُ الضحطِ في منتصفِ القاعدةِ يتركُ ملفاً ناقصاً يُظنُّ
# أنه التراجعُ، ثم يُستورَدُ فوقَ الهدفِ الحيِّ.
# ============================================================================
set -uo pipefail
FILE="${1:-}"
[ $# -gt 0 ] && shift
APPLY=0
DB="${DB_NAME:-}"
SAFE_DIR="${SAFE_DIR:-Backups/pre-restore}"
while [ $# -gt 0 ]; do
  case "$1" in
    --apply)  APPLY=1 ;;
    --db)     DB="${2:-}"; shift ;;
    --to)     SAFE_DIR="${2:-Backups/pre-restore}"; shift ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "؟ خيارٌ غيرُ معروف: $1 (انظر --help)"; exit 2 ;;
  esac
  shift
done

FAILS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
head2(){ printf '\n\033[1m%s\033[0m\n' "$1"; }

[ -n "$FILE" ] || { sed -n '2,20p' "$0"; exit 2; }
[ -f "$FILE" ] || { bad "لا ملفّ: $FILE"; exit 1; }
case "$FILE" in
  *.enc) bad "$FILE مشفَّرٌ — لا يُفتحُ بالأمرِ اليدويّ: ارفَعهُ في /backup من اللوحة أو POST /api/backup/restore-encrypted، أو تحقّقْ منه بـ bash Scripts/drive-setup.sh --check"; exit 1 ;;
esac
# البيئةُ أولاً ثم اسمُ الهدفِ: .env قد يحملُ DB_NAME وMYSQL_* معاً، ومنطقُ
# «الوصولُ إلى سيرفرِ المتصفِّحِ لا حاويةِ رَميَّةٍ» يعتمدُ على تلك القيمِ لا على افتراضاتٍ.
if [ -f .env ]; then
  set -a; . ./.env 2>/dev/null; set +a
  [ -z "$DB" ] && [ -n "${DB_NAME:-}" ] && { DB="$DB_NAME"; ok "قاعدةُ الهدفِ من .env: $DB"; }
fi
case "${DB:-}" in
  ""|*[!A-Za-z0-9_]*) bad "اسمُ القاعدةِ المستهدَفةِ غيرُ مضبوطٍ أو غيرُ صالح: '$DB' — اضبطْ DB_NAME في .env أو مرِّرْ --db isp_system"; exit 1 ;;
esac

H="${MYSQL_HOST:-127.0.0.1}"; P="${MYSQL_PORT:-3306}"; U="${MYSQL_USER:-root}"
[ -n "${MYSQL_PASSWORD:-}" ] && export MYSQL_PWD="$MYSQL_PASSWORD"
my()   { mysql --protocol=TCP --default-character-set=utf8mb4 -h "$H" -P "$P" -u "$U" "$@"; }
mine() { mysql --protocol=TCP --default-character-set=utf8mb4 -h "$H" -P "$P" -u "$U" -N -B "$@"; }
# ماذا كانَ في الجدولِ قبلَ الاستيرادِ؟ («?» يعني لم يكن جدولاً أصلاً)
PREV=""
prev_of() { local kv; for kv in $PREV; do case "$kv" in "$1="*) printf '%s' "${kv#*=}"; return ;; esac; done; printf '?'; }
CAT="cat"; case "$FILE" in *.gz) CAT="gzip -dc" ;; esac

printf '\033[1mاستعادةٌ إلى %s@%s:%s/%s — %s\033[0m\n' "$U" "$H" "$P" "$DB" \
  "$( [ "$APPLY" = 1 ] && printf 'سأنفّذُ' || printf 'فحصٌ فقط (أضِف --apply)' )"

# ---------------------------------------------------------------------------
head2 "1) ما في الملفِّ (لا تُصدّقْ حجمَه)"
# ---------------------------------------------------------------------------
if [ -f Scripts/dump-check.sh ]; then
  bash Scripts/dump-check.sh "$FILE" 2>/dev/null | sed 's/^/  /'
else
  warn "لا Scripts/dump-check.sh بجانبِكَ — الفحصُ الداخليُّ للملفِّ مُتجاوَزٌ؛ نفّذْهُ من جذرِ المستودعِ المطبوعِ"
fi
DUMP_DB="$($CAT "$FILE" 2>/dev/null | grep -m1 -oE '^(USE|CREATE DATABASE)[^`;]*`[A-Za-z0-9_$]+`' | grep -oE '`[A-Za-z0-9_$]+`$' | tr -d '`')"
if [ -n "${DUMP_DB:-}" ] && [ "$DUMP_DB" != "$DB" ]; then
  bad "الملفُ مكتوبٌ لقاعدةٍ اسمُها \"$DUMP_DB\" والهدفُ \"$DB\": استيرادُهُ بـ USE يكتبُ في \"$DUMP_DB\" ويتركُ هذه كما هي. مرِّرْ --db \"$DUMP_DB\" أو احذفْ سطرَ USE من الملفِّ أولاً."
else
  [ -n "${DUMP_DB:-}" ] && ok "الملفُ يشيرُ إلى نفسِ الهدفِ ($DUMP_DB)" || ok "الملفُ بلا USE — يكتبُ في القاعدةِ المتَّصلِ بها وحدَها"
fi

# ---------------------------------------------------------------------------
head2 "2) ما في القاعدةِ الهدفِ الآن"
# ---------------------------------------------------------------------------
if ! my -e 'select 1' >/dev/null 2>&1; then
  bad "لا وصولَ إلى mysql على $H:$P بالمستخدمِ $U — اضبطِ البيئةَ (MYSQL_HOST/MYSQL_PORT/MYSQL_USER/MYSQL_PASSWORD)"
  exit 1
fi
ok "السيرفرُ يستجيب ($(mine -e 'select version()' 2>/dev/null))"
EXISTS="$(mine -e "select count(*) from information_schema.schemata where schema_name='$DB'")"
if [ "${EXISTS:-0}" = "0" ]; then
  warn "لا قاعدةَ باسمِ $DB بعدُ على هذا السيرفر — الاستيرادُ سينشئُها إن سمحَ المستخدمُ، وإلا أنشئْها بـ create database قبلَ الإقلاعِ ثم أعدِ المحاولة"
else
  NTAB="$(mine -e "select count(*) from information_schema.tables where table_schema='$DB'")"
  ok "$NTAB جدولاً موجوداً في $DB"
  PREV=""
  for t in clients users products invoices subscriptions payments; do
    n="$(mine -e "select count(*) from \`$DB\`.\`$t\`" 2>/dev/null)" || n=""
    if [ -z "$n" ]; then
      printf '    %-14s لا جدولَ بهِذا الاسم\n' "$t"
    else
      PREV="$PREV $t=$n"
      printf '    %-14s %s صفاً الآن\n' "$t" "$n"
    fi
  done
  [ "${NTAB:-0}" != "0" ] && warn "الهدفُ غيرُ فارغٍ: الاستيرادُ يُمسكُ DROP/recreate لكلِّ جدولٍ في الملفِ، فالبدايةُ دائماً بنسخةِ أمانٍ (§3)"
fi

# ---------------------------------------------------------------------------
head2 "3) الخطةُ"
# ---------------------------------------------------------------------------
mkdir -p "$SAFE_DIR" 2>/dev/null
SAFE="$SAFE_DIR/pre_restore_$(date +%Y%m%d_%H%M%S).sql.gz"
printf '  أ) نسخةُ أمانٍ للهدفِ:  mysqldump %s → %s\n' "$DB" "$SAFE"
printf '  ب) الاستيرادُ:         %s "%s" | mysql -h %s -P %s -u %s %s\n' "$CAT" "$FILE" "$H" "$P" "$U" "$DB"
printf '  ج) المقارنةُ بعدَها:    عدٌّ لكلِّ جدولٍ مفصليٍّ ورسالةُ زادَ/نقصَ\n'
printf '  د) إن لم تُعجبْكَ النتيجةُ: gunzip -c "%s" | mysql ... %s  (تراجعٌ كاملٌ لحظتِها)\n' "$SAFE" "$DB"

if [ "$APPLY" != 1 ]; then
  printf '\n\033[36m➜\033[0m لا شيءَ نُفِّذَ. للتنفيذِ: bash Scripts/restore-dump.sh %s --apply --db %s\n' "$FILE" "$DB"
  [ "$FAILS" = "0" ] || { printf '\033[31m✗ %s حاجزٌ أعلاه يُصلَحُ أولاً.\033[0m\n' "$FAILS"; exit 1; }
  exit 0
fi

if [ "$FAILS" != "0" ]; then
  printf '\n\033[31m✗ لا تنفيذَ مع %s حاجزٍ أعلاه.\033[0m\n' "$FAILS"; exit 1
fi

# ---------------------------------------------------------------------------
head2 "4) التنفيذُ"
# ---------------------------------------------------------------------------
if [ "${EXISTS:-0}" != "0" ]; then
  if mysqldump --protocol=TCP --default-character-set=utf8mb4 -h "$H" -P "$P" -u "$U" --single-transaction --routines --triggers "$DB" | gzip >"$SAFE"; then
    # الختمُ لا الضغطُ: gzip -t يصدّقُ ملفاً نصفَ قاعدةٍ ما دامَ آخرُ بايتٍ فيه سليماً،
    # و«Dump completed» هو السطرُ الذي كتبَهُ mysqldump بعدَ أن فرغَ من كلِّ جدولٍ.
    if gzip -dc "$SAFE" 2>/dev/null | tail -n 5 | grep -q 'Dump completed'; then
      ok "نسخةُ الأمانِ جاهزةٌ ومختومةٌ ($(wc -c <"$SAFE" | tr -d ' ') بايت)"
    else
      bad "نسخةُ الأمانِ بلا ختمِ «Dump completed» — ملفٌّ ناقصٌ لا تراجعَ عليه؛ لا استيرادَ فوقَ هدفٍ حيٍّ"; exit 1
    fi
  else
    bad "تعذّرَ mysqldump للهدفِ — لا استيرادَ بلا أمان"; exit 1
  fi
else
  my -e "create database \`$DB\` character set utf8mb4 collate utf8mb4_unicode_ci" \
    && ok "أُنشئتِ القاعدةُ الهدفُ (كانت مفقودةً)" || { bad "لم يُنشأْ $DB — الصلاحياتُ؟"; exit 1; }
fi

ERR="${TMPDIR:-/tmp}/restoredump_err_$$.log"
if $CAT "$FILE" | my "$DB" 2>"$ERR"; then
  ok "استُوردَ الملفُّ بلا أخطاء"
else
  bad "الاستيرادُ ردّد أخطاءً ($(wc -l <"$ERR" | tr -d ' ') سطر) — تراجعُكَ جاهزٌ في $SAFE"
  head -n 8 "$ERR" | sed 's/^/      /'
  rm -f "$ERR"
  exit 1
fi
rm -f "$ERR"

head2 "5) بعدَ الاستعادةِ: عدٌّ لا انطباعٌ"
for t in clients users products invoices subscriptions payments; do
  n="$(mine -e "select count(*) from \`$DB\`.\`$t\`" 2>/dev/null)" || n=""
  [ -z "$n" ] && continue
  p="$(prev_of "$t")"
  if [ "$p" = "?" ]; then
    printf '    %-14s %s صفاً (لم يكن الجدولُ موجوداً)\n' "$t" "$n"
  elif [ "$p" = "$n" ]; then
    printf '    %-14s %s صفاً (لا تغيّرَ عمّا كانَ)\n' "$t" "$n"
  else
    d=$(( n - p ))
    if [ "$d" -gt 0 ]; then printf '    %-14s %s صفاً (زادَ %s)\n' "$t" "$n" "$d"
    else printf '    %-14s %s صفاً (نقصَ %s)\n' "$t" "$n" "$(( -d ))"; fi
  fi
done
#ASCIIٌ محضٌ: regexp مع binary يردُّ 3995 على mysql 8، والاسمُ دائماً ascii.
NUP="$(mine -e "select count(*) from information_schema.tables where table_schema='$DB' and ascii(left(table_name,1)) between 65 and 90")"
NLW="$(mine -e "select count(*) from information_schema.tables where table_schema='$DB' and ascii(left(table_name,1)) between 97 and 122")"
printf '    الجداولُ: %s صغيرةَ الاسمِ و %s كبيرةَ البداية\n' "${NLW:-0}" "${NUP:-0}"
if [ "${NUP:-0}" != "0" ] && [ "${NLW:-0}" != "0" ]; then
  warn "نصفُ المخططِ صغيرٌ ونصفُهُ كبيرٌ (dump ويندوزيّ فوقَ تهيئةِ EF لينكسيّة) — الكودُ سيبحثُ عن جدولٍ فلا يجدَ نصفَ بياناتِهِ: §9.1 وScripts/preflight.sh §8"
fi
ok "انتهتِ الاستعادةُ. أبقِ نسخةَ الأمانِ حتى تختبرَ الدخولَ والفوترةَ: $SAFE"
if [ "${NUP:-0}" = "0" ] && [ "${NLW:-0}" = "0" ]; then
  warn "لا جداولَ تُعَدُّ بعدُ؟ راجعْ رسالةَ الأخطاءِ أعلاه قبلَ أيِّ إعادةِ تشغيلٍ"
fi
printf '  ملاحظةٌ من الاختبارِ لا من الظنِّ: نسخةٌ أقدمُ من الكودِ تتركُ الجداولَ بلا أعمدةٍ جديدةٍ\n'
printf '  (مثلَ Users.BranchId)، والترقيةُ تجري عندَ الإقلاعِ — فابدأِ التطبيقَ ثم ادخلْ، لا العكسَ.\n'

printf '\n\033[32m✓ التالي بيدِك: أشعلِ التطبيقَ ثم افتِح لوحةِ العملاءِ، وراجعْ scripts/preflight.sh §8 إن كانَ نصفُ الأسماءِ كبيراً.\033[0m\n'
[ "$FAILS" = "0" ] || exit 1
