#!/usr/bin/env bash
# ============================================================================
# نقلُ الشجرةِ العاملةِ إلى سيرفرٍ جديد (#157) — حينَ لا يكونُ ما على GitHub
# هو ما على جهازِك.
#
#   bash Scripts/sync-to-vps.sh root@203.0.113.9              # فحصٌ وخطةٌ (افتراضي)
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --apply      # نفّذ
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --dir /srv/ShamSTC --apply
#
# لماذا لا «git clone»؟ لأنَّ clone يأخذُ آخرَ commitٍ لا عملَك الجاري. قبلَ أيِّ
# نشرٍ قارنْ: git -C . status --short | wc -l — إن كانَ أكبرَ من صفرٍ فالتنزيلُ
# من المستودعِ سينشرُ شيفرةً أقدمَ مما اختبرتَه، والفرقُ لا يظهرُ في الشاشةِ بل
# في سلوكٍ قديمٍ يعودُ من حيث لا تدري.
#
# الأمانُ في الاتجاهين:
#   - لا يُرسلُ .env ولا نسخَ القاعدةِ ولا node_modules ولا مخارجِ البناءِ ولا .git.
#   - لا يحذفُ شيئاً على السيرفر: فكُّ tar يكتبُ فوقَ المتشابهِ ويتركُ ما لا يعرفُه
#     (حجمُ النسخِ على السيرفرِ وقواعدُ البياناتِ لا يمسُّها أحدٌ من هنا).
#   - لا ولمسةَ على خدمتِك المحليّةِ إطلاقاً: الأمرُ كلُّه ssh جهةَ السيرفر.
# ============================================================================
set -u
TARGET="${1:-}"
[ $# -gt 0 ] && shift
APPLY=0
DIR="/root/ShamSTC"
while [ $# -gt 0 ]; do
  case "$1" in
    --apply) APPLY=1 ;;
    --dir)   DIR="${2:-/root/ShamSTC}"; shift ;;
    -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
    *) echo "؟ خيارٌ غيرُ معروف: $1 (انظر --help)"; exit 2 ;;
  esac
  shift
done

FAILS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
head2(){ printf '\n\033[1m%s\033[0m\n' "$1"; }

[ -n "$TARGET" ] || { sed -n '2,22p' "$0"; exit 2; }
case "$TARGET" in
  *@*) : ;;
  *) bad "الصيغةُ user@host (مثال: root@203.0.113.9)"; exit 2 ;;
esac
case "$DIR" in
  /*) : ;;
  *) bad "--dir يجبُ أن يكونَ مطلقاً (/root/ShamSTC)"; exit 2 ;;
esac

[ -f docker-compose.yml ] && [ -f ISPSystem.csproj ] \
  || { bad "لستَ في جذرِ المستودع ($(pwd))"; exit 1; }
ok "المصدرُ جذرُ المستودع: $(pwd)"

# لا *.sql عموماً: radius/database/radius_schema.sql جزءٌ من صورة الراديوس، ومجلد
# database/ فيه ترقياتٍ يدوية مرجعٌ لها — المستثنى هنا نسخُ البياناتِ لا ملفاتُ المخطط.
EXCLUDES="--exclude=./.env --exclude=./.env.local --exclude=.git \
--exclude=node_modules --exclude=bin --exclude=obj --exclude=Backups --exclude=dist \
--exclude=.vs --exclude=.idea \
--exclude=__pycache__ --exclude=.pytest_cache --exclude=.venv --exclude=venv \
--exclude=TestResults --exclude=backup_*.sql --exclude=*.sql.gz \
--exclude=*.enc --exclude=*.log --exclude=logs --exclude=android/app/build \
--exclude=*.user --exclude=*.pem --exclude=*.key --exclude=*.p12 --exclude=*.db --exclude=*.sqlite"

# ============================================================================
head2 "1) ما الذي سيُرسَلُ فعلاً"
# ---------------------------------------------------------------------------
DIRTY="$(git status --short 2>/dev/null | wc -l | tr -d ' ')"
if [ "${DIRTY:-0}" != "0" ]; then
  warn "عليك $DIRTY ملفّاً معدّلاً غيرَ مدفوعٍ إلى origin — هذا سببُ النقلِ لا clone: \
السيرفرُ سيأخذُ الشجرةَ كما هيَ الآن"
else
  ok "لا شيءَ غيرَ مدفوعٍ في الشجرة (git clean)"
fi

BYTES="$(find . \( -name node_modules -o -name .git -o -name bin -o -name obj -o \
-name Backups -o -name dist -o -name logs -o -name .next -o -name __pycache__ -o \
-name .pytest_cache -o -name .venv -o -name .idea -o -name .vs \) -prune -o \
-type f ! -name '.env*' ! -name '*.sql.gz' ! -name '*.enc' ! -name '*.log' ! -name '*.db' \
-printf '%s\n' 2>/dev/null | awk '{s+=$1} END{printf "%.1f", s/1048576}')"
if [ -n "${BYTES:-}" ]; then
  ok "~${BYTES} ميغابايت نصّاً (بعدَ الاستثناءاتِ، وقبلَ الضغطِ الذي يُنقصُها كثيراً)"
else
  warn "تعذّرَ تقديرُ الحجمِ على هذه الأداة — لا بأس، النقلُ يعمل"
fi
[ -f .env ] && warn "لن يُرسلَ .env المحليّ: الأسرارُ تُولَّدُ على السيرفرِ بـ Scripts/new-env.sh (§2 في vps-setup.sh)"

head2 "2) الأمرُ"
CMD="tar czf - $EXCLUDES -C . . | ssh $TARGET \"mkdir -p $DIR && tar xzf - -C $DIR && echo نقلٌ تمّ\""
if [ "$APPLY" = 1 ]; then
  printf '  … أرسلُ الآنَ إلى %s:%s\n' "$TARGET" "$DIR"
  if tar czf - $EXCLUDES -C . . | ssh "$TARGET" "mkdir -p $DIR && tar xzf - -C $DIR && echo 'نقلٌ تمّ'"; then
    ok "فُكَّ الضغطُ على السيرفرِ في $DIR"
  else
    bad "فشلَ النقلُ — جرّبْ أوّلاً: ssh $TARGET echo ok (منفذُ 22؟ مفتاحٌ؟ سورٌ؟)"
  fi
else
  printf '  \033[36m➜\033[0m %s\n' "$CMD"
  printf '\n  للتنفيذِ: bash Scripts/sync-to-vps.sh %s --apply\n' "$TARGET"
fi

printf '\n'
if [ "$FAILS" -gt 0 ]; then printf '\033[31m✗ %s حاجز.\033[0m\n' "$FAILS"; exit 1; fi
if [ "$APPLY" = 1 ]; then
  printf '\033[32m✓ نُقلتِ الشجرةُ. التالي على السيرفر:\033[0m\n'
  printf "   ssh %s 'cd %s && bash Scripts/new-env.sh && bash Scripts/vps-setup.sh --apply --drive'\n" "$TARGET" "$DIR"
else
  printf '\033[32m✓ الفحصُ نظيف. هذا خطةٌ لا تنفيذ — أضِف --apply للنقل.\033[0m\n'
fi
