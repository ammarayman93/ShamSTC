#!/usr/bin/env bash
# ============================================================================
# تجهيز رفع النسخ إلى Google Drive (#159) — مرة واحدة على السيرفر.
#
# الاستخدام، من جذر المستودع:
#   bash Scripts/drive-setup.sh                 # فحصٌ فقط: ماذا ينقص؟
#   bash Scripts/drive-setup.sh --install       # ثبّت rclone إن غاب
#   bash Scripts/drive-setup.sh --apply         # اضبط مفاتيح .env غير السرّية
#   bash Scripts/drive-setup.sh --test          # ارفع ملفاً التجريبية واحذفه
#
# الخلفية تفعل الباقي وحدها: نسخة كل 24 ساعة (BackupMaintenanceService) ← تشفير
# ← تحقق ← `rclone copyto` إلى BACKUP_OFFSITE_REMOTE ← احتفاظ بـ BACKUP_OFFSITE_KEEP.
# لا cron ولا systemd هنا: الجدولةُ في التطبيق، وهذا السكربتُ يهيّئ الوجهة فقط.
#
# لا شيءَ هنا يرفع قاعدةً صريحة: الدفعُ الخارجي مشفوطٌ بالتشفير في الكود
# (EncryptedBackupService.OffsiteEnabled)، فمن أطفأ BACKUP_ENCRYPT لا يُرفع له شيء
# ويقول له الإقلاعُ ذلك. الأسرارُ تُقرأ من .env ولا تُكتب في مستودع.
# ============================================================================
set -u
cd "$(dirname "$0")/.."

REMOTE="${RCLONE_REMOTE:-drive}"           # اسمُ الوجهة عند rclone
DIR="${BACKUP_OFFSITE_FOLDER:-shamstc-backups}"  # المجلدُ داخل Drive
ENV_FILE="${ENV_FILE:-.env}"
TARGET="$REMOTE:$DIR"

INSTALL=0; APPLY=0; TEST=0
for a in "$@"; do
  case "$a" in
    --install) INSTALL=1 ;;
    --apply)   APPLY=1 ;;
    --test)    TEST=1 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "⛔ خيار غير معروف: $a  (انسخ السطر أعلاه كما هو)"; exit 1 ;;
  esac
done

say()  { printf '%s\n' "$*"; }
good() { printf '  \033[32m✓\033[0m %s\n' "$*"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$*"; }
note() { printf '  \033[33m!\033[0m %s\n' "$*"; }

FAILS=0
env_get() { sed -nE "s/^[[:space:]]*$1=//p" "$ENV_FILE" 2>/dev/null | tail -n1 | sed -E 's/^[[:space:]]+//; s/[[:space:]]+$//'; }

# ============================================================================
say "== 1) الأداة =="
if command -v rclone >/dev/null 2>&1; then
  good "rclone $(rclone version 2>/dev/null | head -1 | awk '{print $2}')"
else
  if [ "$INSTALL" = 1 ]; then
    say "  التثبيت الرسمي (يأخذ rclone إلى /usr/local/bin/rclone):"
    curl -fsSL https://rclone.org/install.sh | bash || { bad "فشل التثبيت"; FAILS=$((FAILS+1)); }
    command -v rclone >/dev/null 2>&1 && good "ثُبّتت" || { bad "ما زالت غائبة بعد التثبيت"; FAILS=$((FAILS+1)); }
  else
    bad "rclone غير مثبتة على المضيف — أعد بالـ --install أو: apt-get install -y rclone"
    FAILS=$((FAILS+1))
  fi
fi

# ============================================================================
say "== 2) الوجهة ($REMOTE) =="
if command -v rclone >/dev/null 2>&1; then
  if rclone lsf "$REMOTE:" >/dev/null 2>&1; then
    good "الوجهة تُجاوب"
    t="$(rclone config dump 2>/dev/null | sed -nE "s/.*\"$REMOTE\":\{[^}]*\"type\": \"([a-z_]+)\".*/\1/p")"
    [ -z "$t" ] && t="$(awk -v rs="\\[$REMOTE\\]" 'BEGIN{f=0} $0==rs{f=1;next} /^\[/{f=0} f&&/^type/{print $3}' \
        "${RCLONE_CONFIG:-$HOME/.config/rclone/rclone.conf}" 2>/dev/null)"
    [ -z "$t" ] && t="(من البيئة)"
    say "  النوع: $t"
    [ "$t" = "drive" ] || note "ليست drive: الرفعُ يعمل، لكن مقصدك كان Google Drive على ما طلبت"
  else
    bad "لا وجهَة باسم '$REMOTE' تعمل — Drive يحتاج توثيقاً مرةً واحدة. على سيرفرَ بلا متصفح:"
    say "     1) على جهازك الشخصي (فيه متصفح):  rclone authorize \"drive\""
    say "        فيعطيك blockٌ كاملاً بين \"...\" — انسخه كما هو."
    say "     2) على السيرفر:  rclone config create $REMOTE drive scope drive"
    say "        ثم  rclone config connect $REMOTE   والصق الـ block حين يُطلب."
    say "     أو بلا متصفحٍ إطلاقاً: مفاتيحُ الوجهة من البيئة (rclone يقرأها قبل الملف):"
    say "        RCLONE_CONFIG_${REMOTE^^}_TYPE=drive"
    say "        RCLONE_CONFIG_${REMOTE^^}_SCOPE=drive"
    say "        RCLONE_CONFIG_${REMOTE^^}_TOKEN=<الblock من rclone authorize>"
    say "     أو بحساب خدمة Google: RCLONE_CONFIG_${REMOTE^^}_SERVICE_ACCOUNT_FILE=/root/gdrive-sa.json"
    note "النطاقُ drive أوسعُ ما يلزم (drive.file يكفي إن أنشأت المجلدَ بنفسك في Drive)"
    FAILS=$((FAILS+1))
  fi
fi

# ============================================================================
say "== 3) المجلد ($TARGET) =="
if command -v rclone >/dev/null 2>&1 && rclone lsf "$REMOTE:" >/dev/null 2>&1; then
  if rclone lsf "$TARGET" >/dev/null 2>&1; then
    good "موجود"
  elif rclone mkdir "$TARGET" 2>/dev/null; then
    good "أُنشئ"
  else
    bad "لم يُنشأ — Drive لا يسمح بمجلدٍ مكرّر الاسم، أو النطاقُ لا يكفي. أنشئه من الموقع ثم أعد"
    FAILS=$((FAILS+1))
  fi
else
  note "مؤجّل حتى تعمل الوجهة"
fi

# ============================================================================
say "== 4) .env =="
if [ ! -f "$ENV_FILE" ]; then
  bad "$ENV_FILE غير موجود: bash Scripts/new-env.sh أولاً"
  FAILS=$((FAILS+1))
else
  enc="$(env_get BACKUP_ENCRYPT)"; off="$(env_get BACKUP_OFFSITE)"
  rem="$(env_get BACKUP_OFFSITE_REMOTE)"; pass="$(env_get BACKUP_ENCRYPTION_PASSPHRASE)"
  pfile="$(env_get BACKUP_ENCRYPTION_PASSPHRASE_FILE)"

  if [ "$APPLY" = 1 ]; then
    # المفاتيحُ غيرُ السرّية فقط — لا كلمةِ تشفيرٍ ولا توكنٍ يُولَّد هنا ولا يُنسخ.
    for kv in "BACKUP_ENCRYPT=true" "BACKUP_OFFSITE=true" "BACKUP_OFFSITE_REMOTE=$TARGET" "BACKUP_CREATE_DAILY=true"; do
      k="${kv%%=*}"; v="${kv#*=}"
      if grep -qE "^$k=" "$ENV_FILE"; then sed -i "s|^$k=.*|$k=$v|" "$ENV_FILE"; else printf '%s\n' "$kv" >>"$ENV_FILE"; fi
      good "$k=$v"
    done
    chmod 600 "$ENV_FILE"
    enc=true; off=true; rem="$TARGET"
    note "بقيت كلمةُ التشفيرِ عليك: اكتبها في .env ولا تُودعها في السيرفر وحدَه"
  fi

  [ "$enc" = "true" ] && good "BACKUP_ENCRYPT=true" || { bad "BACKUP_ENCRYPT=$enc — بلا تشفير لا يُدفع شيءٌ أبداً"; FAILS=$((FAILS+1)); }
  [ "$off" = "true" ] && good "BACKUP_OFFSITE=true" || { bad "BACKUP_OFFSITE=$off — الدفعُ الخارجي مطفي"; FAILS=$((FAILS+1)); }
  case "$rem" in
    "$REMOTE":*) good "BACKUP_OFFSITE_REMOTE=$rem" ;;
    "") bad "BACKUP_OFFSITE_REMOTE فارغ — اضبطه على $TARGET"; FAILS=$((FAILS+1)) ;;
    *) bad "BACKUP_OFFSITE_REMOTE=$rem لا يبدأ بـ '$REMOTE:' — الاسمُ لا يطابق الوجهةَ المهيّأة هنا"; FAILS=$((FAILS+1)) ;;
  esac
  if [ -n "$pass" ] || [ -n "$pfile" ]; then good "كلمةُ التشفير مضبوطة"
  else bad "لا BACKUP_ENCRYPTION_PASSPHRASE ولا ..._PASSPHRASE_FILE — النسخةُ تُترك صريحةً بلا رفع"; FAILS=$((FAILS+1)); fi
  [ "$(env_get BACKUP_CREATE_DAILY)" = "true" ] && good "نسخةٌ كل 24 ساعة مجدولة" \
    || note "BACKUP_CREATE_DAILY=$(env_get BACKUP_CREATE_DAILY): لا نسخةَ ليليةَ تلقائية، فالرفعُ لا يعمل إلا عند POST /api/backup/run"
fi

# ============================================================================
say "== 5) التجربة =="
if [ "$TEST" = 1 ]; then
  if command -v rclone >/dev/null 2>&1 && rclone lsf "$TARGET" >/dev/null 2>&1; then
    probe="$TARGET/selftest_$(date +%s).txt"
    tmp="$(mktemp)"
    printf 'shamstc drive setup selftest — لا بيانات هنا\n' >"$tmp"
    if rclone copyto "$tmp" "$probe" 2>&1 | tail -2 && rclone lsf "$TARGET" | grep -q 'selftest_'; then
      good "رفعٌ وحيدٌ نجح وتبيّن في السرد"
      rclone deletefile "$probe" 2>/dev/null && good "حُذف ملفُ التجربة بـ deletefile (نفس مسار التنظيف في الخلفية)" || \
        { bad "لم يُحذف — تنظيفُ الوجهة سيفشل صامتاً"; FAILS=$((FAILS+1)); }
    else
      bad "الرفعُ التجريبي فشل — لا فائدةَ من انتظار دورةٍ كاملة"
      FAILS=$((FAILS+1))
    fi
    rm -f "$tmp"
  else
    note "تخطّيت التجربة: الوجهةُ أو المجلدُ لم يجهّزا بعد"
  fi
else
  say "  (أضف --test لرفعٍ وحيدٍ وتجربةِ حذفٍ الآن بدلَ انتظار دورة النسخة)"
fi

# ============================================================================
say "== 6) التشغيل =="
if [ "$FAILS" -gt 0 ]; then
  say ""
  bad "$FAILS حاجزٌ أعلاه. لا تُقلاع بالطبقة قبل أن تُصلَح — الرفعُ بعدها لا يعمل ولا يصيح."
  exit 1
fi
say ""
good "الوجهةُ جاهزة. أشعل بالطبقة الخارجية (سطرٌ واحد، لا فتح ملفٍ يدوياً):"
say "  docker compose -f docker-compose.yml -f infra/rclone/docker-compose.offsite.yml up -d --build"
say "وتأكّد بعد أول نسخةٍ أنها وصلت:"
say "  curl -s -H \"Authorization: Bearer <token>\" http://127.0.0.1:5000/api/backup/status"
say "  rclone lsf $TARGET | tail -3"
say "وبُكرةً ذاتَ صباحٍ لن تحتاج أمراً: الخلفيةُ تنسخ كل 24 ساعة وتدفع بعد كل نسخة."
