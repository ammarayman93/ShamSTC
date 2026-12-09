#!/usr/bin/env bash
# ============================================================================
# رفعُ ShamSTC كاملًا على سيرفر VPS (#157) — من الصفرِ إلى رابطٍ يعمل.
#
# الاستخدام على السيرفر (Debian/Ubuntu)، من جذر المستودع:
#   bash Scripts/vps-setup.sh                 # فحصٌ وخطةٌ: لا يلمسُ شيئاً (افتراضياً)
#   bash Scripts/vps-setup.sh --apply         # نفّذ: أسرارٌ ثم إقلاعٌ ثم تحقّقٌ
#   bash Scripts/vps-setup.sh --apply --drive # مع طبقةِ الرفعِ اليوميِّ إلى Google Drive
#   bash Scripts/vps-setup.sh --domain isp.مثال.net   # للطباعةِ فقط (DNS وHTTPS بيدِك)
#
# الترتيبُ هو ترتيبُ §9 في DEPLOY-AR.md، لا اجتهاداً: أدواتٌ ← أسرارٌ ← فحصٌ ←
# إقلاعٌ ← تحقّقٌ. كلُّ خطوةٍ تُسمّي ما ينقصُها بأمرٍ واحدٍ يُنسخُ ويلصق.
#
# ما لا يفعله السكربتُ إطلاقاً: لا يحذفُ حجماً (down -v)، لا يمسُ .env موجوداً،
# لا يفتحُ منفذاً على الإنترنت، ولا يُعيدُ تشغيلَ دوكر. الإقلاعُ من جديدٍ وحدهُ
# ما يلمسُ الحاويات، فكنْ متأكداً أنك على السيرفرِ لا على جهازِك.
# ============================================================================
set -u
APPLY=0
DOMAIN=""
WITH_DRIVE=0
WHERE="$(pwd)"

while [ $# -gt 0 ]; do
  case "$1" in
    --apply)  APPLY=1 ;;
    --domain) DOMAIN="${2:-}"; shift ;;
    --drive)  WITH_DRIVE=1 ;;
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
run()  { if [ "$APPLY" = 1 ]; then "$@"; else printf '  \033[36m➜\033[0m %s\n' "$*"; fi; }

[ "$APPLY" = 1 ] && say_mode="سأنفّذُ" || say_mode="فحصٌ فقط (أضِف --apply للتنفيذ)"
printf '\033[1mرفعُ ShamSTC على هذا السيرفر — %s\033[0m\n' "$say_mode"

# ============================================================================
head2 "1) المكانُ والأدواتُ"
# ============================================================================
if [ ! -f docker-compose.yml ] || [ ! -f ISPSystem.csproj ]; then
  bad "لستَ في جذرِ المستودع (لا docker-compose.yml ولا ISPSystem.csproj هنا: $WHERE)"
  echo "   إن كان الكودُ غيرَ منسوخٍ بعد: git clone <عنوانُ المستودع> && cd ShamSTC"
  exit 1
fi
ok "جذرُ المستودعِ صحيح"

if command -v docker >/dev/null 2>&1; then
  ok "docker $(docker --version 2>/dev/null | sed -E 's/^Docker version ([0-9.]+).*/\1/')"
else
  warn "docker غيرُ مثبتة — التثبيتُ من مستودعاتِ دوكر الرسمية (apt-get exists على Debian/Ubuntu)"
  run sh -c 'apt-get update -y && apt-get install -y ca-certificates curl gnupg'
  run sh -c 'install -m 0755 -d /etc/apt/keyrings && curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc'
  run sh -c 'echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian $(. /etc/os-release && echo $VERSION_CODENAME) stable" > /etc/apt/sources.list.d/docker.list'
  run sh -c 'apt-get update -y && apt-get install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin'
fi
if command -v docker >/dev/null 2>&1; then
  if docker compose version >/dev/null 2>&1; then ok "docker compose (v2) موجود"; else bad "إضافة docker compose مفقودة — بلاهاب لا يُقرأ docker-compose.yml"; fi
  if docker info >/dev/null 2>&1; then ok "المحرّكُ يستجيب"; else bad "المحرّكُ لا يستجيب (docker info فشل) — لا تُعِدْ تشغيلَهُ قبلَ معرفةِ السبب"; fi
fi

# كودٌ منسوخٌ بلا تاريخٍ؟ البناءُ يعملُ، والترقيةُ لاحقاً لا تعملُ بـ git pull.
if [ ! -d .git ]; then
  warn ".git مفقود: انسخَ المستودعُ بـ git clone لا بنقلِ ملفٍّ مضغوط، وإلا بقيتَ بلا ترقيةٍ ولا مرجعٍ لما تغيّر"
fi

# ============================================================================
head2 "2) الأسرارُ (لا تُخترعُ هنا، وتُولَّدُ في Scripts/new-env.sh)"
# ============================================================================
if [ -f .env ]; then
  ok ".env موجودة ($(stat -c '%a' .env 2>/dev/null || echo '?') صلاحيات)"
else
  bad ".env غيرُ موجودة — أنشئها بـ bash Scripts/new-env.sh ثم املأ ما يطلبه"
  run bash Scripts/new-env.sh
fi

# ============================================================================
head2 "3) الفحصُ قبلَ الإقلاعِ"
# ============================================================================
if [ -f .env ]; then
  run bash Scripts/preflight.sh
  run docker compose config --quiet
fi

# ============================================================================
head2 "4) المنافذُ والسورُ"
# ============================================================================
# لا 3309 ولا 5000 ولا 1812 على الإنترنتِ العامّةِ بلا سببٍ: القاعدةُ والباكندُ
# مطبوعتانِ على 127.0.0.1 في compose، والراديوسُ يُفتحُ من شبكاتِ الراوتراتِ حصراً.
if command -v ufw >/dev/null 2>&1; then
  ufw status 2>/dev/null | head -n 6 | sed 's/^/    /'
  ok "ufw موجود — تحقق: 22 (بمفتاحٍ لا بكلمةِ مرورٍ)، 80، 443، و1812/1813 udp من الراوتراتِ"
elif command -v firewall-cmd >/dev/null 2>&1; then
  ok "firewalld موجود — نفسُ القاعدةِ بأمرِ firewall-cmd"
else
  warn "لا جدارَ حريقٍ محليٌّ مقروء — لوحةُ Hostinger هي الحاجزُ، فافتَح فيها 22/80/443 فقط"
fi
if [ -s /root/.ssh/authorized_keys ]; then
  ok "في authorized_keys $(grep -cE '^(ssh-|ecdsa-|sk-)' /root/.ssh/authorized_keys 2>/dev/null) مفتاحٌ مقبولٌ"
else
  warn "لا مفتاحَ SSH في authorized_keys — لا تُقفلْ دخولَك على كلمةِ مرورٍ فقط، فالبابُ يبقى مفتوحاً للتخمين"
fi
sed -nE 's/^PasswordAuthentication[[:space:]]+//p' /etc/ssh/sshd_config 2>/dev/null | tail -n1 | grep -qi '^yes' \
  && warn "PasswordAuthentication yes: سيرفرٌ على الإنترنتِ يُقذفُ بكلماتِ مرورٍ حتى يسقط (§9 بند 2 في DEPLOY-AR.md)" \
  || ok "الدخولُ بكلمةِ مرورٍ وحدَهُ غيرُ مفتوح"

# حواجزُ nftables الخاصّةُ بالمشروعِ (RADIUS على 1812/1813 + المنافذُ المطبوعةُ
# على الحلقةِ المحليّةِ). لا تُترَكُ للأمرِ اليدويّ: قِيستِ الحالةُ على سيرفرٍ حيٍّ
# (2026-12-09) أنّ الجدولَ قائمٌ في الذاكرةِ وnftables.service معطّلةٌ — فإعادةُ
# تشغيلٍ واحدةٍ للـVPS تُغلِقُ الحارسَ وتُبقي اللوحةَ تقولُ إنَّ كلَّ شيءٍ بخير.
if command -v nft >/dev/null 2>&1; then
  if [ -f infra/nftables/apply.sh ]; then
    run bash infra/nftables/apply.sh --check
    if [ "$APPLY" = 1 ]; then
      bash infra/nftables/apply.sh --boot \
        && ok "حواجزُ RADIUS مطبّقةٌ ومُثبتةٌ معَ الإقلاعِ (systemctl status shamstc-nftables)" \
        || bad "لم يُثبَّتِ الحاجزُ — انظرْ ما طبعَ apply.sh أعلاه؛ المنافذُ 1812/1813 قد تكونُ مكشوفةً الآن"
    fi
  else
    warn "لا infra/nftables/apply.sh في الشجرةِ — الحارسُ يُطبَّقُ يدوياً ولا يقومُ بعدَ إعادةِ التشغيل"
  fi
else
  warn "أمرُ nft غيرُ مثبتٍ — جدارُ Hostinger هو الحاجزُ الوحيدُ لـ 1812/1813 عندئذٍ"
fi

# ============================================================================
head2 "5) الإقلاعُ"
# ============================================================================
FILES="-f docker-compose.yml"
if [ "$WITH_DRIVE" = 1 ]; then
  FILES="$FILES -f infra/rclone/docker-compose.offsite.yml"
  ok "طبقةُ الدفعِ الخارجيِّ مركّبةٌ (نسخةٌ كلَّ 24 ساعةٍ إلى Google Drive)"
else
  warn "بلا --drive: النسخُ محليةٌ فقط. للرفعِ اليوميِّ إلى Drive: bash Scripts/drive-setup.sh ثم أعدِ السكربتَ بـ --drive"
fi
if [ "$APPLY" = 1 ] && command -v docker >/dev/null 2>&1; then
  docker compose $FILES up -d --build && ok "docker compose up -d --build اكتمل" || bad "الإقلاعُ فشل — docker compose logs --tail=80 backend"
  docker compose ps
else
  run docker compose $FILES up -d --build
fi

# ============================================================================
head2 "6) التحقّقُ ممّا يعملُ فعلاً"
# ============================================================================
if [ "$APPLY" = 1 ] && command -v docker >/dev/null 2>&1; then
  for i in $(seq 1 30); do
    if curl -fsS http://127.0.0.1:5000/health >/dev/null 2>&1; then break; fi
    sleep 4
  done
  if curl -fsS http://127.0.0.1:5000/health >/dev/null 2>&1; then
    ok "/health على الباكند يستجيب"
    curl -fsS http://127.0.0.1:5000/health 2>/dev/null | head -c 400; printf '\n'
    # الواجهةُ الآنَ تمرّرُ /health إلى الباكندِ لا تُجيبُ عنهُ بنفسِها: خضرتُها
    # من 8080 هي الدليلُ على أنَّ الوكيلَ والرؤوسَ معاً يعملانِ على الإنتاجِ.
    if curl -fsS http://127.0.0.1:8080/health >/dev/null 2>&1; then
      ok "/health عبرَ الواجهةِ (8080) يمرُّ إلى الباكندِ"
    else
      bad "/health على 8080 لا يمرُّ — وكالتُ nginx معطّلةٌ وإن كانَ الباكندُ حيّاً (docker compose logs --tail=40 frontend)"
    fi
    hdrs="$(curl -sI http://127.0.0.1:8080/ 2>/dev/null | tr -d '\r')"
    printf '%s' "$hdrs" | grep -qi '^content-security-policy:' \
      && ok "رؤوسُ الأمانِ تُخدَّمُ معَ الصفحةِ (CSP حاضرة)" \
      || bad "لا Content-Security-Policy في الردِّ — security-headers.conf لم يُضمَّنْ أو لم يُنسَخْ في الصورة"
    printf '%s' "$hdrs" | grep -qi '^server: nginx/' \
      && warn "ترويسةُ server ما تزالُ تكشفُ إصدارَ nginx (server_tokens off لم يسرِ بعدَ)"
    warns="$(docker compose logs --tail=200 backend 2>/dev/null | grep -iE 'warn|⛔|DatabaseUpgrader' | tail -n 12)"
    if [ -n "$warns" ]; then
      printf '%s\n' "$warns" | sed 's/^/      /'
      warn "اقرأ تحذيراتِ الإقلاعِ أعلاه قبلَ أن تفتحَ الشاشة (§9 بند 6 في DEPLOY-AR.md)"
    else
      ok "لا تحذيراتِ إقلاعٍ ظاهرةٍ في آخرِ 200 سطر"
    fi
  else
    bad "/health لا يستجيب بعدَ دقيقتينِ — docker compose ps و docker compose logs --tail=80 backend"
  fi
else
  run curl -fsS http://127.0.0.1:5000/health
fi

# ============================================================================
head2 "7) التالي بيدِك (لا يقدرُ عليهِ السكربتُ عن بُعد)"
# ============================================================================
printf '  أ) أولُ مديرٍ — ما دامَ جدولُ Users فاضيًا يقبلُ register مرةً واحدةً:\n'
printf '     curl -X POST http://127.0.0.1:5000/api/auth/register \\\n'
printf '       -H "content-type: application/json" \\\n'
printf "       -d '{\"username\":\"admin\",\"password\":\"<كلمة-قوية>\",\"fullName\":\"مديرُ النظام\"}'\n\n"
printf '  ب) النطاقُ وHTTPS: نقطةُ DNS A نحو %s ثم §7 في DEPLOY-AR.md (caddy بلا إعادةِ بناءٍ للصورة)\n' "${DOMAIN:-IPُ هذا السيرفر}"
printf '  ج) الراوتراتُ: سرُّ RADIUS_SHARED_SECRET نفسُهُ حرفيّاً في كلِّ مايكروتيك، والمنافذُ 1812/1813 من شبكتِها فقط\n'
printf '  د) النسخُ: §9.1 و§9.2 و§9.3 في DEPLOY-AR.md (Drive كلَّ 24 ساعةٍ، والاستعادةُ من .enc،\n'
printf '     وسحبُ نسخةِ سيرفرٍ قديمٍ إلى الجهازِ بـ bash Scripts/hostinger-pull.sh --dump root@IP)\n'

printf '\n'
if [ "$FAILS" -gt 0 ]; then
  printf '\033[31m✗ %s حاجزٌ — أصلحْها ثم أعدِ السكربتَ بـ --apply.\033[0m\n' "$FAILS"
  exit 1
fi
if [ "$APPLY" != 1 ]; then
  printf '\033[32m✓ لا حواجزَ في الفحصِ. للتنفيذِ: bash Scripts/vps-setup.sh --apply%s\033[0m\n' \
    "$( [ "$WITH_DRIVE" = 1 ] && printf ' --drive' )"
else
  printf '\033[32m✓ الرفعُ اكتملَ — افتَح http://%s:8080 ثم أضِف النطاقَ وHTTPS (§7).\033[0m\n' \
    "${DOMAIN:-IPُ هذا السيرفر}"
fi
