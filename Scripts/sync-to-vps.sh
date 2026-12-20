#!/usr/bin/env bash
# ============================================================================
# نقلُ الشجرةِ العاملةِ إلى سيرفرٍ جديد (#157) — حينَ لا يكونُ ما على GitHub
# هو ما على جهازِك.
#
#   bash Scripts/sync-to-vps.sh root@203.0.113.9              # فحصٌ وخطةٌ (افتراضي)
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --apply      # نفّذ
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --dir /srv/ShamSTC --apply
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --apply --setup
#   bash Scripts/sync-to-vps.sh root@203.0.113.9 --apply --setup --seed نسخة.sql.gz
#
# --setup: بعدَ النقلِ مباشرةً ينفّذُ على السيرفرِ new-env.sh ثم vps-setup.sh
#          --apply --drive — أي قاعدةٌ + راديوس + نسخةٌ يوميةٌ إلى Drive بأمرٍ واحد.
# --seed:  ملفُ نسخةٍ (sql/sql.gz) بيدِك يُرفَعُ إلى السيرفرِ ويُستعادُ بعدَ الإقلاعِ
#          بـ restore-dump.sh --apply، ثم يُعادُ تشغيلُ التطبيقِ حتى تجريَ ترقيةُ المخطط.
#          لا يُرفَعُ تلقائياً مع النقلِ العاديّ (النسخُ مستثناةٌ منه قصداً).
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
# بديلٌ أخفُّ عندَما يكونُ commit مدفوعاً ولا عملَ غيرَ مدفوع:
#
#   git archive --format=tar.gz <commit> > /tmp/deploy.tar.gz
#   scp /tmp/deploy.tar.gz root@IP:/tmp/
#   ssh root@IP 'cd /root/ShamSTC && tar xzf /tmp/deploy.tar.gz'
#
# تحذير: أعضاءُ git archive في هذا المستودعِ بلا بادئةٍ (Controllers/X.cs لا
# ShamSTC/Controllers/X.cs)، فيُستخرجونَ بـ tar xzf بلا --strip-components.
# استعمالُ --strip-components=1 يقطعُ أولَ جزءٍ من كلِّ مسارٍ فيُفسدُ الشجرة:
#   • tests/ISPSystem.Tests/X.cs → ISPSystem.Tests/X.cs في الجذر
#     (يتداخلُ مع ISPSystem.csproj فيفشلُ dotnet publish)
#   • Dockerfile → يُمحى (يتحوّلُ البناءُ إلى جسرِ واتساب)
#   • Services/X.cs → X.cs في الجذر (أنواعٌ مكررة)
# إن حصلَ هذا: استخراجٌ إلى مجلدٍ نظيفٍ بلا --strip-components ثم تبديلُ
# /root/ShamSTC بالكامل مع حفظِ .env و infra/wireguard/config/.
# ============================================================================
set -u
TARGET="${1:-}"
# --help قبلَ أيِّ شيءٍ: وإلا صارَ نصَّ الـ TARGET وفشلَ بفحصِ الصيغة
case "$TARGET" in -h|--help) sed -n '2,30p' "$0"; exit 0 ;; esac
[ $# -gt 0 ] && shift
APPLY=0
DIR="/root/ShamSTC"
SETUP=0
SEED=""
while [ $# -gt 0 ]; do
  case "$1" in
    --apply) APPLY=1 ;;
    --dir)   DIR="${2:-/root/ShamSTC}"; shift ;;
    --setup) SETUP=1 ;;
    --seed)  SEED="${2:-}"; shift ;;
    -h|--help) sed -n '2,30p' "$0"; exit 0 ;;
    *) echo "؟ خيارٌ غيرُ معروف: $1 (انظر --help)"; exit 2 ;;
  esac
  shift
done

FAILS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
head2(){ printf '\n\033[1m%s\033[0m\n' "$1"; }

[ -n "$TARGET" ] || { sed -n '2,30p' "$0"; exit 2; }
if [ -n "$SEED" ] && [ "$SETUP" = 0 ]; then
  bad "--seed بلا معنى دون --setup (الاستعادةُ تجري بعدَ إقلاعِ القاعدةِ على السيرفر)"
  exit 2
fi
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

# ---------------------------------------------------------------------------
# بوابةٌ قبلَ الإرسال: ما يُكسَرُ هنا يصلُ مكسوراً إلى السيرفرِ لأنَّ النقلَ
# شجرةٌ عاملةٌ لا commit، ولا شيءَ على الجهةِ الأخرى يفحصُهُ قبلَ الإقلاع.
#   • bash -n على كلِّ سكربت: سطرٌ ناقصٌ في vps-setup.sh كان سيُنفَّذُ على
#     الإنتاجِ لا على جهازِك، ونصّفُ أمرٍ مكسورٍ أخطرُ من أمرٍ لا يعمل.
#   • كلُّ include في nginx.conf يجبُ أن يكونَ ملفاً موجوداً ومنسوخاً في
#     الصورة: nginx لا يبدأُ أصلاً حينَ يفتقدُ include، فالحاويةُ تبقى
#     «restarting» بلا صفحةِ خطأٍ تقولُ السببّ — قِيست على security-headers.conf.
# ---------------------------------------------------------------------------
SH_BAD=0
while IFS= read -r f; do
  [ -n "$f" ] || continue
  if ! bash -n "$f" >/dev/null 2>&1; then
    bad "بناءُ السكربتِ مكسورٌ: $f  (bash -n: $(bash -n "$f" 2>&1 | head -n1 | cut -c1-120))"
    SH_BAD=$((SH_BAD + 1))
  fi
done < <(find Scripts infra -name '*.sh' -type f 2>/dev/null)
[ "$SH_BAD" = 0 ] && ok "بُنيَ فحصُ الصيغةِ لكلِّ سكربتاتِ Scripts وinfra ($(find Scripts infra -name '*.sh' -type f 2>/dev/null | wc -l | tr -d ' ') ملفّاً)"

if [ -f frontend/nginx.conf ]; then
  MISSES=""
  while IFS= read -r inc; do
    base="$(basename "$inc")"
    [ -f "frontend/$base" ] || MISSES="$MISSES $base"
    grep -q "COPY .*$base" frontend/Dockerfile || MISSES="$MISSES $base(غيرُ منسوخٍ في الصورة)"
  done < <(grep -oE 'include[[:space:]]+/etc/nginx/[a-zA-Z0-9._-]+\.conf' frontend/nginx.conf | awk '{print $2}')
  if [ -n "$MISSES" ]; then
    bad "include في nginx.conf بلا ملفٍ أو بلا COPY في frontend/Dockerfile:$MISSES — nginx سيرفضُ الإقلاعَ وستبقى الحاويةُ restarting"
  else
    ok "كلُّ include في nginx.conf موجودٌ ومنسوخٌ في الصورةِ"
  fi
fi

if [ -f docker-compose.yml ]; then
  # المرسيُّ القديمُ يقبلُ x-* ويتجاهلُها؛ التكرارُ في المراجعِ لا في التعريفِ هو
  # ما كان سيُبطئُ الإقلاعَ برسالةٍ لاتينيةٍ لا يفهمُها أحدٌ على الشاشةِ البعيدة.
  if grep -q '^\*default-logging\|&default-logging' docker-compose.yml; then
    ok "مرساةُ السجلِّ مشتركةٌ بينَ الخدماتِ (x-logging)"
  else
    warn "لا مرساةَ x-logging في compose: السجلُّ بلا سقفٍ فيمتلئُ القرصُ بعدَ أسابيع"
  fi
fi

# ---------------------------------------------------------------------------
# حاجزُ نهاياتِ الأسطرِ (#245، قِيستِ الحالةُ 2026-12-20):
#
# وصلتْ شجرةُ السيرفرِ كلُّها بـ CRLF — 726 سطراً في docker-compose.yml و197 في
# radius/entrypoint.sh و296 في infra/nftables/apply.sh، مع أنَّ المستودعَ نظيفٌ
# LF تماماً (قِيسَ: صفرُ CR في كلِّ blobٍ في HEAD). السببُ أنَّ هذه الأداةَ تنقلُ
# الشجرةَ العاملةَ بـ tar لا commit بنسخةٍ من المستودعِ، ومن يستعملُ git archive
# يواجهُ النتيجةَ نفسَها: core.autocrlf=true يقلبُ \n إلى \r\n وقتَ التصديرِ.
# لا خطأَ في أيِّ مكانٍ ولا رسالةَ فشلٍ — الملفُّ يُنقلُ ويُبنى ويقرأُهُ التطبيقُ،
# ثم ينفجرُ حينَ يقرؤُهُ مفسّرٌ لينكسيٌّ:
#   السطرُ الأولُ من سكربت  → #!/bin/sh\r = «bad interpreter»
#   logrotate               → «lines must begin with a keyword or a filename»
#   nftables                → سطرٌ مكسورٌ = قاعدةٌ ناقصةٌ في جدارٍ حيّ
# .gitattributes (eol=lf) يُصلحُ جهةَ git وحدَها؛ وهذا الفحصُ يُصلحُ الجهةَ التي
# ينقلُها هذا السكربتُ فعلاً، وهي الشجرةُ العاملةُ — فملفٌ CRLF في يدِك يصلُ ولو
# صحَّتْ قواعدُ المستودعِ، لأنَّ tar لا يمرُّ بأيِّ مرشِّحٍ من مرشِّحاتِ git.
#
# الكشفُ بأمرِ file لا بـ grep: grep وawk هنا يضعانِ النصَّ في وضعٍ نصيٍّ فيبتلانِ
# CR قبلَ المطابقةِ، وقد رجعا بصفرٍ على ملفٍ فيه 726 منها (قِيسَ على هذا الملفِ).
# واستُثنيَ UTF-16/32 لأنَّ كلَّ حرفٍ ASCIIٍّ فيهما يُمثَّلُ باثنينِ بايتٍ أحدهما
# صفرٌ، فسطرٌ واحدٌ فيهما يحملُ CR حرفيّاً دونَ أن يكونَ خطأَ نهاياتِ أسطرٍ؛
# قِيسَ هذا على database/migration.sql (UTF-16 LE، 292 سطراً، سليمةٌ تماماً)،
# وحذفُ CR منها بالـsed يقلبُها إلى «data» بلا معنى — فالتصفيةُ جزءٌ من الصحةِ.
# ---------------------------------------------------------------------------
CRLF_LIST="$(find . \( -name .git -o -name node_modules -o -name bin -o -name obj \
  -o -name dist -o -name logs -o -name __pycache__ -o -name .next -o -name .venv \
  -o -name TestResults -o -name Backups \) -prune -o -type f -print0 2>/dev/null \
  | xargs -0 file -N 2>/dev/null | grep 'with CRLF' \
  | grep -v -e 'UTF-16' -e 'UTF-32' | cut -d: -f1 | sed 's|^\./||')"
CRLF_N=0
[ -n "$CRLF_LIST" ] && CRLF_N="$(printf '%s\n' "$CRLF_LIST" | grep -c .)"
if [ "$CRLF_N" = "0" ]; then
  ok "الشجرةُ المنقولةُ نظيفةٌ من نهاياتِ CRLF"
elif [ -f .gitattributes ] && grep -q 'eol=lf' .gitattributes; then
  warn "$CRLF_N ملفّاً في الشجرةِ العاملةِ ما زالَ CRLF رغمَ .gitattributes — النقلُ بها ينشرُها مكسورةً"
  bad "أعدِ الكتابةَ من الفهرسِ قبلَ --apply:  git add --renormalize . && git commit -m … && git checkout-index -a -f"
else
  bad "$CRLF_N ملفّاً CRLF ولا .gitattributes في الجذرِ: أضِف «* text=auto eol=lf» ثم أعدِ الكتابةَ من الفهرسِ"
fi
if [ "$CRLF_N" != "0" ]; then
  printf '%s\n' "$CRLF_LIST" | grep . | head -8 | sed 's/^/      · /'
  [ "$CRLF_N" -gt 8 ] && printf '      … و%s ملفّاً أخرى\n' "$((CRLF_N - 8))"
fi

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
  printf '\033[32m✓ نُقلتِ الشجرةُ.\033[0m\n'

  if [ "$SETUP" = 1 ]; then
    head2 "3) الإعدادُ على السيرفرِ (--setup)"
    printf '  … new-env.sh ثم vps-setup.sh --apply --drive\n'
    SETUP_OK=1
    if ssh "$TARGET" "cd $DIR && bash Scripts/new-env.sh && bash Scripts/vps-setup.sh --apply --drive"; then
      ok "قُلعتِ البنيةُ على السيرفرِ (mysql + radius + backend + نسخةٌ يوميةٌ إلى Drive)"
    else
      SETUP_OK=0
      bad "لم يكتملِ الإعدادُ على السيرفرِ — راجعْ خروجهُ أعلاه، ثم أعدِ المحاولةَ من دونه: ssh $TARGET 'cd $DIR && bash Scripts/vps-setup.sh --apply'"
    fi

    if [ -n "$SEED" ] && [ "$SETUP_OK" = 1 ]; then
      head2 "4) قاعدةُ البياناتِ القديمةِ (--seed)"
      if [ ! -f "$SEED" ]; then
        bad "لا ملفَ للنسخةِ عندَ: $SEED"
      else
        SEED_NAME="$(basename "$SEED")"
        printf '  … أرفعُ %s → %s:%s/Backups/ وأستعيدُها هناك\n' "$SEED_NAME" "$TARGET" "$DIR"
        if ssh "$TARGET" "mkdir -p $DIR/Backups" \
           && scp -q "$SEED" "$TARGET:$DIR/Backups/$SEED_NAME" \
           && ssh "$TARGET" "cd $DIR && bash Scripts/restore-dump.sh 'Backups/$SEED_NAME' --apply"; then
          ok "استُعيدَتِ النسخةُ"
          if ssh "$TARGET" "cd $DIR && docker compose restart backend" >/dev/null 2>&1; then
            ok "أُعيدَ إقلاعُ الواجهةِ الخلفيةِ — جرتْ ترقيةُ المخططِ عندَ الإقلاعِ (#162)"
          else
            warn "أعدِ التشغيلَ يدوياً: ssh $TARGET 'cd $DIR && docker compose restart backend'"
          fi
          printf '  \033[36m➜\033[0m تحقّقْ بعدَ الاستعادةِ: ssh %s "cd %s && docker compose ps" ثم افتحْ شاشةَ المشتركين\n' "$TARGET" "$DIR"
        else
          bad "لم تُستعدِ النسخةُ — انظرْ ما طبعَ restore-dump.sh أعلاه؛ للخطةِ دونَ تنفيذٍ: ssh $TARGET 'cd $DIR && bash Scripts/restore-dump.sh Backups/$SEED_NAME'"
        fi
      fi
    fi

    printf '\n\033[33mبقيَ ربطُ أجهزةِ المايكروتيك (المخططُ في DEPLOY-AR.md §9): \033[0m\n'
    printf '   1) نفقٌ (L2TP/WireGuard) بينَ كلِّ راوترٍ والسيرفرِ — MULTI_MIKROTIK_L2TP.md\n'
    printf '   2) في الشاشةِ: أضفْ كلَّ راوترٍ بعنوانِ النفقِ وسرِّه، ثم «افحص» ثم «تسجيلٌ في nas»\n'
    exit 0
  fi

  printf '\033[32mالتالي على السيرفر:\033[0m\n'
  printf "   ssh %s 'cd %s && bash Scripts/new-env.sh && bash Scripts/vps-setup.sh --apply --drive'\n" "$TARGET" "$DIR"
  printf "   (أو أمرٌ واحدٌ من هنا: bash Scripts/sync-to-vps.sh %s --apply --setup [--seed نسخة.sql.gz])\n" "$TARGET"
else
  printf '\033[32m✓ الفحصُ نظيف. هذا خطةٌ لا تنفيذ — أضِف --apply للنقلِ، و--setup معه للإعدادِ على السيرفرِ في الجلسةِ نفسِها.\033[0m\n'
fi
