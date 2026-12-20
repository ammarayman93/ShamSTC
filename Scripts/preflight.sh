#!/usr/bin/env bash
# ============================================================================
# فحص ما قبل الإقلاع على السيرفر (#71) — قراءة فقط: لا يُشغّل حاوية ولا يلمس ملفاً.
#
# الاستخدام، من جذر المستودع على السيرفر:
#   bash Scripts/preflight.sh
#
# يوقف كل ما يجعل «docker compose up -d» يعمل لكن يعمل خطأ: سرّ فارغ، تعليق
# تحوّل إلى كلمة مرور، منفذ مشغول، حجم InnoDB أكبر من الرام، أو CORS يُسقط تطبيق
# APK. الفشل = رقم خروج غير صفري، والرسالة تقول المفتاح أو الأمر المعنيّ.
#
# لماذا سكربت بدل قائمة في الدليل: هذه النقاط بالذات مُقاسة سابقاً وهي التي
# تُفشل الإقلاع بصمت (KEY=   # نص تعطي القيمة "# نص" و compose يسكت لأن :? اكتفت).
# ============================================================================
set -u
cd "$(dirname "$0")/.."

FAILS=0
WARNS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; WARNS=$((WARNS + 1)); }
fail() { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
# سطرٌ لا يصرخُ ولا يطمئن: حقيقةٌ يجب أن تُقرأَ ولا تُحسبَ نقصاً (لا عدادَ لها).
info() { printf '  \033[36m·\033[0m %s\n' "$1"; }
head2() { printf '\n\033[1m%s\033[0m\n' "$1"; }

# قيمةُ مفتاحٍ كما يقرؤها compose: فراغٌ محذوفٌ من الطرفين، واقتباسٌ مفكوك،
# وتعليقٌ لاحقٌ مفصولٌ بمسافةٍ لا يدخلُ القيمة. لا نُصدر الملفَ أبداً: قد يحتوي أوامر.
env_get() {
  awk -v key="$2" '
    BEGIN { sq = sprintf("%c", 39); found = 0; value = "" }
    {
      line = $0
      sub(/^[[:space:]]+/, "", line)
      if (line !~ ("^" key "=")) next
      sub("^" key "=", "", line)
      sub(/[[:space:]]+$/, "", line)
      if (substr(line, 1, 1) == "\"") {
        sub(/^"/, "", line); sub(/".*$/, "", line); value = line
      } else if (substr(line, 1, 1) == sq) {
        sub("^" sq, "", line); sub(sq ".*$", "", line); value = line
      } else {
        sub(/[[:space:]]+#.*$/, "", line)
        sub(/[[:space:]]+$/, "", line)
        value = line
      }
      found = 1
    }
    END { if (found) print value }
  ' "$1"
}

# هل يقرؤُ الراديوس هذا النصَّ؟ نفسُ ترتيبِ المُجمِّعِ في RadiusService: الوحدةُ تُزالُ
# أولاً («2Mb/s» تحملُ شرطةً في اسمِها)، ثمَّ يُقسَمُ على «رفعٍ/تنزيلٍ»، ثمَّ رقمٌ
# بوحدةِ k أو M أو G — أو بلا وحدةٍ فتُحسَبُ ميغاً. الصفرُ رجوعُ الدالةِ = مقروءٌ.
rate_readable() {
  local text left right piece
  text="$(printf '%s' "$1" | sed -E 's/[[:space:]]//g; s#(Mbit/s|Mb/s|Mbps|Kbit/s|Kb/s|Kbps)##Ig')"
  [ -n "$text" ] || return 1
  case "$text" in
    */*) left="${text%%/*}"; right="${text#*/}"
         case "$right" in */*) return 1 ;; esac ;;
    *)   left="$text"; right="$text" ;;
  esac
  for piece in "$left" "$right"; do
    printf '%s' "$piece" | grep -Eq '^[0-9]+([.,][0-9]+)?[kKmMgG]?$' || return 1
    # صفرٌ ليسَ سرعةً: المُجمِّعُ يرفضُه (rate <= 0)، فلا تمنحْهُ المرورَ هنا.
    case "$piece" in *[1-9]*) : ;; *) return 1 ;; esac
  done
  return 0
}

# ============================================================================
head2 "1) أدوات السيرفر"
# ============================================================================
if command -v docker >/dev/null 2>&1; then
  if docker compose version >/dev/null 2>&1; then
    ok "docker compose: $(docker compose version --short 2>/dev/null)"
  else
    fail "إضافة docker compose غير مثبتة (v2) — المركّب لن يعمل"
  fi
  if docker info >/dev/null 2>&1; then
    ok "محرّك دوكر يستجيب"
  else
    fail "محرّك دوكر لا يستجيب (docker info فشل) — لا تُعِده قبل معرفة السبب، فإعادة تشغيله تُنزل RADIUS مع القاعدة"
  fi
else
  fail "docker غير موجود على هذا الجهاز — §2 و§9 في DEPLOY-AR.md"
fi
command -v openssl >/dev/null 2>&1 && ok "openssl موجود" || warn "openssl مفقود (يلزمه Scripts/new-env.sh لتوليد الأسرار)"

# ============================================================================
head2 "2) ملف .env"
# ============================================================================
ENV_FILE="${ENV_FILE:-.env}"
if [ ! -f "$ENV_FILE" ]; then
  fail "$ENV_FILE غير موجود: bash Scripts/new-env.sh"
else
  perms="$(stat -c '%a' "$ENV_FILE" 2>/dev/null || echo '?')"
  [ "$perms" = "600" ] && ok "صلاحية $ENV_FILE = 600" || warn "صلاحية $ENV_FILE = $perms (المستحسن 600: فيه أسرار)"

  # المفاتيح المعلّمة بـ ⚑ في القالب: يجب أن تكون معبّأة في الملف الحقيقي
  required="$(awk '/⚑/{flag=1;next} flag && /^[A-Z0-9_]+/{print $0; flag=0} /^[^#A-Z]/{flag=0}' .env.example | cut -d= -f1 | sort -u)"
  [ -n "$required" ] || fail "لم تُقرأ مفاتيح ⚑ من .env.example — تغيّر شكل القالب؟"
  for k in $required; do
    # مفتاحان مشروطان: لا يُسأل عنهما إلا حين يُفعَّل ما يعتمد عليهما
    case "$k" in
      BACKUP_ENCRYPTION_PASSPHRASE) [ "$(env_get "$ENV_FILE" BACKUP_ENCRYPT)" = "true" ] || continue ;;
      DP_CERT_PASSWORD) [ -n "$(env_get "$ENV_FILE" DP_CERT_PATH)" ] || continue ;;
      MESSAGING_HTTP_API_KEY) [ -n "$(env_get "$ENV_FILE" MESSAGING_HTTP_URL)" ] || continue ;;
      # طبقةُ التحليلات اختياريةٌ بالـ profile: سرّاها لا يُسأل عنهما إلا حين تُفعَّل،
      # وإلا صار كلُّ من لم يرفعها يفشل عنده الفحصُ بسبب مفتاحٍ لا يخصّه.
      ANALYTICS_INTERNAL_TOKEN|ANALYTICS_DB_PASSWORD)
        [ "$(env_get "$ENV_FILE" ANALYTICS_SERVICE_ENABLED)" = "true" ] || continue ;;
      ANALYTICS_SERVICE_ENABLED) continue ;;   # قيمةٌ لا سرّ، وawk القالب يلتقطها
    esac
    v="$(env_get "$ENV_FILE" "$k")"
    if [ -z "$v" ]; then
      fail "$k فارغ في $ENV_FILE — docker compose سيفشل عليه (أو الأسوأ: قيمة من تعليق)"
    elif [ "${v#\#}" != "$v" ]; then
      fail "$k قيمته تبدأ بـ '#' — تعليقٌ في آخر السطر صار هو السرّ. اكتب القيمة عارية بلا اقتباس وبلا تعليق في السطر"
    fi
  done

  jwt="$(env_get "$ENV_FILE" JWT_KEY)"
  if [ -n "$jwt" ] && [ "${#jwt}" -lt 32 ]; then
    fail "JWT_KEY طوله ${#jwt} حرفاً — التطبيق يرفض الأقل من 32 عند الإقلاع"
  elif [ -n "$jwt" ]; then ok "JWT_KEY بطول ${#jwt}"; fi

  # نفس الحارس الموجود في كود بايثون: أقصرُ من 32 يرفض الإقلاع، فالأفضل أن يُقال
  # هنا قبل أن يُرى حاويةٌ في restart loop وسببُها في سجلٍّ لا يفتحه أحد.
  if [ "$(env_get "$ENV_FILE" ANALYTICS_SERVICE_ENABLED)" = "true" ]; then
    at="$(env_get "$ENV_FILE" ANALYTICS_INTERNAL_TOKEN)"
    if [ "${#at}" -lt 32 ]; then
      fail "ANALYTICS_INTERNAL_TOKEN بطول ${#at} — خدمةُ التحليلات ترفض الأقل من 32 حرفاً ولا تُقلع"
    else
      ok "ANALYTICS_INTERNAL_TOKEN بطول ${#at}"
    fi
  fi
  rs="$(env_get "$ENV_FILE" RADIUS_SHARED_SECRET)"

  if [ -n "$rs" ]; then
    case "$rs" in *" "*|*'"'*|*"'"*) fail "RADIUS_SHARED_SECRET فيه مسافة أو اقتباس — الراوتر وFreeRADIUS سيختلفان على الكلمة" ;; *) ok "RADIUS_SHARED_SECRET خالٍ من الفراغات" ;; esac
  fi

  bp="$(env_get "$ENV_FILE" DB_PASSWORD)"
  case "$bp" in *" "*|*'"'*|*"'"*) [ -n "$bp" ] && warn "DB_PASSWORD فيه مسافة/اقتباس: سلسلة الاتصال قد تنكسر" ;; esac

  # القيم القديمة ما زالت في تاريخ git العام
  if git log --oneline -n1 >/dev/null 2>&1; then
    warn "أسرار هذا الملف القديمة موجودة في تاريخ git — دوّرها بعد أول إقلاع (§5 في DEPLOY-AR.md)"
  fi
fi

# ============================================================================
head2 "3) عقد المتغيّرات مع docker-compose.yml"
# ============================================================================
if [ -f "$ENV_FILE" ] && docker compose --env-file "$ENV_FILE" config --quiet 2>/dev/null; then
  ok "docker compose config: كل المفاتيح موجودة والملف يُفسَّر نظيفاً"
elif [ -f "$ENV_FILE" ]; then
  fail "docker compose config رفض الملف — هذا هو فشل الإقلاع نفسه؛ التفاصيل:"
  docker compose --env-file "$ENV_FILE" config >/dev/null
fi

cors0="$(env_get "$ENV_FILE" CORS_ORIGIN_0)"
cors1="$(env_get "$ENV_FILE" CORS_ORIGIN_1)"
if [ -n "$cors0" ] && ! printf '%s' "$cors0$cors1" | grep -q 'https://localhost'; then
  warn "CORS_ORIGIN_0 مضبوط بلا https://localhost — ضبط الأصول يستبدل قائمة localhost، فتُرفض نداءات تطبيق APK عند preflight (§8)"
fi
mit="$(env_get "$ENV_FILE" MIKROTIK_ENABLED)"
[ "$mit" = "true" ] && warn "MIKROTIK_ENABLED=true: المنصة ستكتب على الراوتر وتفصل المنتهين — بعد تسجيل أجهزته ومعاينة «من على الشبكة الآن» فقط" || ok "MIKROTIK_ENABLED=$mit (الراوتر مقفل عن الكتابة)"
rad="$(env_get "$ENV_FILE" RADIO_CONTROL_ENABLED)"
[ "$rad" = "true" ] && warn "RADIO_CONTROL_ENABLED=true: تردد وقدرة وفصل ووصل تُكتب على الهواء من شاشة أجهزة الراديو — وقت الصيانة فقط ثم أطفئه" || ok "RADIO_CONTROL_ENABLED=$rad (الشاشة تقرأ ولا تمسّ الهواء)"
lb="$(env_get "$ENV_FILE" RADIO_ALLOW_LOOPBACK_TARGETS)"
[ "$lb" = "true" ] && warn "RADIO_ALLOW_LOOPBACK_TARGETS=true: بطاقةٌ بعنوان 127.x تُقرع عندها المنصة نفسها — للتجربة على علبةٍ وهمية، لا للتشغيل" || ok "RADIO_ALLOW_LOOPBACK_TARGETS=$lb (لا بطاقاتٍ على حلقة الإرجاع)"
# التوقيعُ على الحزم: yes أمانٌ أعلى و no توافقٌ أوسع — والخطرُ في كليهما صامت.
rma="$(env_get "$ENV_FILE" RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR)"
case "$rma" in
  yes) warn "RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR=yes: حزمةٌ بلا Message-Authenticator تُرفض — راوترٌ لا يرسل التوقيع لن يُدخل أحداً؛ جرّب راوتراً حيّاً قبل الاعتماد عليه" ;;
  no|"") ok "RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR=${rma:-no} (توافقٌ مع الراوترات القديمة؛ تحذير BlastRADIUS يبقى في سجل RADIUS)" ;;
  *) fail "RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR='$rma' ليست yes ولا no — حاويةُ RADIUS ترفض الإقلاع على هذه القيمة" ;;
esac
# الأتمتةُ التي تعمل ما لم تُطفأ: أخطرها على نسخةٍ جرّبية فوق نسخةٍ من القاعدة الحيّة.
sch="$(env_get "$ENV_FILE" SCHEDULING_ENABLED)"
[ "$sch" = "false" ] && ok "SCHEDULING_ENABLED=false (لا فصلَ للمنتهين من هذه النسخة)" || warn "SCHEDULING_ENABLED=$sch: كل دورة تفصل المنتهين (radcheck + CoA) — أطفئه إن كانت هذه قاعدةً منسوخة عن الحيّة"
dem="$(env_get "$ENV_FILE" SEED_ALLOW_DEMO_ACCOUNTS)"
[ "$dem" = "true" ] && fail "SEED_ALLOW_DEMO_ACCOUNTS=true: الإقلاع سينشئ admin/admin123 وعملاءَ تجربيين — لا تُبقِه على السيرفر الحيّ" || ok "SEED_ALLOW_DEMO_ACCOUNTS=$dem (لا حساباتٍ تجريبية عند الإقلاع)"
snmpc="$(env_get "$ENV_FILE" TELEMETRY_SNMP_COMMUNITY)"
if [ "$(env_get "$ENV_FILE" TELEMETRY_ENABLED)" = "true" ] && { [ -z "$snmpc" ] || [ "$snmpc" = "public" ]; }; then
  warn "TELEMETRY_SNMP_COMMUNITY=${snmpc:-public}: مجتمع افتراضي يعرفه كل جهاز — غيّره على الأبراج أولاً ثم هنا"
fi
# بابٌ صامتٌ بخطره: إن كبر جداً صارت نسخةٌ ليليةٌ ميتةٌ لا تُنذِر أحداً.
bha="$(env_get "$ENV_FILE" BACKUP_HEALTH_MAX_AGE_HOURS)"
if [ -n "$bha" ] && [ "$bha" -gt 72 ] 2>/dev/null; then
  warn "BACKUP_HEALTH_MAX_AGE_HOURS=$bha: /health لن يشتكي قبل ثلاثة أيام من الصمت — النسخة الليلية قد تتوقّف ولا يدري أحد"
fi
# الوصلاتُ المتوازيةُ على راوترٍ واحد أثقلُ مما يبدو: كلٌّ منها انتظارٌ لشاشةٍ تنتظرها.
mtp="$(env_get "$ENV_FILE" MIKROTIK_MAX_PARALLEL)"
if [ "$mit" = "true" ] && [ -n "$mtp" ] && [ "$mtp" -gt 12 ] 2>/dev/null; then
  warn "MIKROTIK_MAX_PARALLEL=$mtp: ضغطٌ على الراوتر المركزي؛ شاشة العمليات تنتظر أبطأ وصلة"
fi

# ============================================================================
head2 "4) المنافذ على المضيف"
# ============================================================================
# RADIUS على شبكة المضيف (UDP) ومنافذ النشر من .env
if command -v ss >/dev/null 2>&1; then
  busy_tcp() { ss -ltn 2>/dev/null | awk '{print $4}' | grep -qE "[:.]$1\$"; }
  # منافذُ هذا المشروعِ نفسِهِ المشغولةُ الآن. البابُ وُضعَ للفحصِ قبلَ الإقلاعِ لكنَّهُ
  # يُشغَّلُ بعدَهُ أيضاً (§3 في DEPLOY-AR.md ودورياتُ الصيانةِ)، فالطبقةُ العاملةُ تجعلُ
  # منفذَها مشغولاً حتماً. قِيسَ 2026-12-20: أربعةُ حواجزَ كاذبةٍ (1812/1813 و8080/3309)
  # شاغلُها isp_radius وisp_backend وisp_mysql أنفسُها. التمييزُ لا الإلغاءُ: الغريبُ يبقى حاجزاً.
  # المسارُانِ معاً لأنَّ واحداً لا يكفي:
  #   docker port  ← النشرُ على الجسرِ (8080، 3309). لا يُجعَّلُ NetworkSettings هنا لأنَّ
  #                  مُجمِّعَ دوكرِ على هذا المضيفِ يرفضُ range $k,$v («unexpected , in range»).
  #   pid↔cgroup   ← شبكةُ المضيفِ: FreeRADIUS يملكُ 1812 بلا نشرٍ إطلاقاً، فجدولُ النشرِ فارغٌ.
  PROJECT_IDS="$(docker compose ps -q 2>/dev/null | tr '\n' ' ' | tr -d '\r')"
  OWN_PUB="$(for cid in $PROJECT_IDS; do docker port "$cid" 2>/dev/null; done | tr '\n' ' ' | tr -d '\r')"
  own_pub() { printf '%s' "$OWN_PUB" | grep -qE ":$1\b"; }
  own_pid() {
    [ -n "$1" ] && [ -n "$PROJECT_IDS" ] || return 1
    local cg; cg="$(tr '\0' '\n' < "/proc/$1/cgroup" 2>/dev/null | tr -d '\r')"
    [ -n "$cg" ] || return 1
    for id in $PROJECT_IDS; do
      case "$cg" in *"$id"*) return 0 ;; esac
    done
    return 1
  }
  port_pid() { ss -l${1}np 2>/dev/null | grep -E "[:.]$2\b" | sed -n 's/.*pid=\([0-9][0-9]*\).*/\1/p' | head -1; }
  for p in 1812 1813 3799; do
    if ss -lun 2>/dev/null | grep -qE "[:.]$p\b"; then
      if own_pub "$p" || own_pid "$(port_pid u "$p")"; then
        ok "UDP $p تملكُهُ طبقتُنا العاملةُ نفسها — ليس حاجزاً"
      else
        fail "UDP $p مشغولٌ بماردٍ خارجَ المشروعِ — FreeRADIUS على شبكة المضيف ولن يسمع، فلا يدخل أحد"
      fi
    else ok "UDP $p حرّ"; fi
  done
  for p in "$(env_get "$ENV_FILE" WEB_PUBLISH_PORT)" "$(env_get "$ENV_FILE" MYSQL_PUBLISH_PORT)"; do
    [ -n "$p" ] || continue
    if busy_tcp "$p"; then
      if own_pub "$p" || own_pid "$(port_pid t "$p")"; then
        ok "TCP $p تملكُهُ طبقتُنا العاملةُ نفسها — ليس حاجزاً"
      else
        fail "TCP $p مشغولٌ مسبقاً بماردٍ خارجَ المشروعِ"
      fi
    else ok "TCP $p حرّ"; fi
  done
else
  warn "ss غير موجود — تحقّق يدوياً من 1812/1813/3799 UDP و80/443 TCP"
fi
# القاعدة و Redis والباكند: لا تخرج على واجهات السيرفر العامة. أي تعديل يزيل
# 127.0.0.1 من سطر النشر يفتحها كلها على الإنترنت بلا كلمة مرور إضافية.
for k in MYSQL_PUBLISH_PORT REDIS_PUBLISH_PORT BACKEND_PUBLISH_PORT; do
  line="$(grep -m1 "$k" docker-compose.yml || true)"
  [ -n "$line" ] || continue
  case "$line" in
    *127.0.0.1*) ok "$k مربوط بالحزمة المحلية" ;;
    *) fail "سطر نشر $k ('$line') بلا 127.0.0.1 — المنفذ يخرج على كل واجهات السيرفر" ;;
  esac
done

# ============================================================================
head2 "5) الرام والقرص"
# ============================================================================
buf="$(env_get "$ENV_FILE" INNODB_BUFFER_POOL_SIZE)"
if [ -n "$buf" ] && command -v free >/dev/null 2>&1; then
  ram_kb="$(awk '/^MemTotal:/{print $2}' /proc/meminfo 2>/dev/null)"
  if [ -n "$ram_kb" ]; then
    ram_b=$((ram_kb * 1024))
    if [ "$buf" -gt "$ram_b" ]; then
      fail "INNODB_BUFFER_POOL_SIZE ($buf بايت) أكبر من الرام كلها ($ram_b بايت) — mysqld سيُقتل بـ OOM"
    elif [ "$buf" -gt $((ram_b * 7 / 10)) ]; then
      warn "حجم InnoDB ${buf} بايت من رام ${ram_b} بايت: أكثر من 70% — الباكند وFreeRADIUS يحتاجان نصيبهما (المستحسن ~50%)"
    else
      ok "InnoDB buffer = $((buf / 1024 / 1024))M من $((ram_b / 1024 / 1024))M رام"
    fi
  fi
else
  warn "لم تُقارن الرام بحجم InnoDB (free غير متاح أو المفتاح فارغ)"
fi
if command -v df >/dev/null 2>&1; then
  free_gib="$(df -BG --output=avail /var/lib/docker 2>/dev/null | tail -n1 | tr -dc '0-9')"
  [ -n "$free_gib" ] || free_gib="$(df -BG / 2>/dev/null | awk 'NR==2{print $4}' | tr -dc '0-9')"
  if [ -n "$free_gib" ]; then
    if [ "$free_gib" -lt 10 ]; then fail "متبقٍ ${free_gib}G فقط على قرص دوكر: الصور + أحجام radacct ستملأه"
    elif [ "$free_gib" -lt 40 ]; then warn "متبقٍ ${free_gib}G — يكفي اليوم، لكن radacct يكبر: راجع §6 retention"
    else ok "متبقٍ ${free_gib}G على قرص الحاويات"; fi
  fi
fi

# ============================================================================
head2 "6) HTTPS (إن استُعمل --profile tls)"
# ============================================================================
site="$(env_get "$ENV_FILE" SITE_DOMAIN)"
if [ -n "$site" ]; then
  ok "SITE_DOMAIN=$site"
  case "$site" in
    *.*|localhost) : ;;
    *) fail "SITE_DOMAIN ('$site') ليس اسماً بنقطة فيه" ;;
  esac
  [ -f infra/caddy/Caddyfile ] && ok "infra/caddy/Caddyfile موجود" || fail "SITE_DOMAIN مضبوط لكن infra/caddy/Caddyfile مفقود — حاوية caddy ترفض الإقلاع"
  for p in 80 443; do
    if command -v ss >/dev/null 2>&1 && ss -ltn 2>/dev/null | grep -qE "[:.]$p\$"; then
      fail "TCP $p مشغول — caddy لن يستطيع أخذ الشهادة (أوقف apache/nginx المضيف مؤقتاً)"
    fi
  done
  warn "أول طلب شهادة يحتاج 80 مفتوحاً للإنترنت؛ تحقّق بعد الإقلاع من: docker compose logs --tail=40 caddy"
else
  wp="$(env_get "$ENV_FILE" WEB_PUBLISH_PORT)"; [ -n "$wp" ] || wp=8080
  ok "SITE_DOMAIN فارغ → بدون HTTPS؛ الواجهة على http://<SERVER>:$wp (الشكل المقبول داخلياً فقط)"
fi

# ============================================================================
head2 "7) الدفعُ الخارجي (نسخةُ Google Drive اليومية)"
# ============================================================================
off="$(env_get "$ENV_FILE" BACKUP_OFFSITE)"
enc="$(env_get "$ENV_FILE" BACKUP_ENCRYPT)"
oremote="$(env_get "$ENV_FILE" BACKUP_OFFSITE_REMOTE)"
rname=""
if [ "$off" = "true" ]; then
  # الكودُ يربط الدفعَ بالتشفير (OffsiteEnabled = EncryptionEnabled && Offsite) —
  # فمن رفع هذا ونسي ذاك يظن أن نسخه في الخارج وهي ليست هناك، ولا رسالة في مكان.
  if [ "$enc" = "true" ]; then
    ok "التشفيرُ يعمل: الدفعُ الخارجي غيرُ معطّلٍ ضمنيّاً"
  else
    fail "BACKUP_OFFSITE=true مع BACKUP_ENCRYPT=false — لن يُرفع شيءٌ إلى الوجهة أبداً (لا تُدفع نسخةٌ صريحة). فعّل التشفير أو أطفئ Offsite"
  fi
  if [ -z "$oremote" ]; then
    fail "BACKUP_OFFSITE_REMOTE فارغ: اكتب drive:shamstc-backups (أو الاسمَ الذي أنشأته في rclone)"
  else
    case "$oremote" in
      *:*) ok "الوجهة $oremote" ;;
      *) fail "BACKUP_OFFSITE_REMOTE='$oremote' بلا اسمِ وجهةٍ ونقطة — rclone لا يفهمها" ;;
    esac
    # اسمُ الوجهةِ في rclone يجب أن يطابقَ بادئةَ المتغيّراتِ RCLONE_CONFIG_<اسم>_*
    rname="${oremote%%:*}"
    # rclone يقرأ متغيّراتِ الوجهةِ من البيئة قبل ملفّه: نُصدِّرها للفحصِ وحده،
    # وإلا قال «didn't find section» عمن تعريفُه كلُّه في .env بلا ملفّ.
    while read -r _kv; do
      _k="${_kv%%=*}"; _v="${_kv#*=}"
      _k="$(printf '%s' "$_k" | tr -d '[:space:]')"
      _v="$(printf '%s' "$_v" | sed -E 's/^[[:space:]]+//; s/[[:space:]]+$//')"
      case "$_k" in
        # لا تُصدَّر القيمةُ الفارغةُ إطلاقاً: متغيّرُ بيئةٍ فارغٌ يتقدَّمُ على rclone.conf
        # فيقولُ rclone «empty token found» ويظنُّ القارئُ أنَّ الوجهةَ ميّتة. قِيسَ على
        # الإنتاجِ 2026-12-20: RCLONE_CONFIG_DRIVE_TOKEN= فارغٌ في .env، والفحصُ يردُّ
        # fail، بينما rclone lsf drive: على المضيفِ بلا هذا التصديرِ يعيدُ المجلدَ حيّاً.
        RCLONE_CONFIG_*) [ -n "$_v" ] && export "$_k=$_v" ;;
      esac
    done < <(grep -E '^[[:space:]]*RCLONE_CONFIG_[A-Za-z0-9]+_[A-Za-z_]+=' "$ENV_FILE" 2>/dev/null || true)
    to=""; command -v timeout >/dev/null 2>&1 && to="timeout 40"
    if command -v rclone >/dev/null 2>&1; then
      rerr="$($to rclone lsf "$rname:" 2>&1)"; rrc=$?
      if [ "$rrc" = "0" ]; then
        ok "rclone يرى الوجهة '$rname' ويثِق أنها تعمل"
      else
        # التمييزُ إلزاميٌّ: قِيسَ 2026-12-20 وجهٌ حيٌّ يردُّ المجلدَ ثم يُخطئُ في الجولةِ
        # التاليةِ بلا تغييرٍ — client_id المشتركُ عندَ Google يُبطِئُ ويقطعُ، فالتوقيتُ
        # ليس دليلاً على ميتِ الوجهةِ. الميتُ حقّاً يقولُ empty token أو didn't find section.
        case "$rerr" in
          *"empty token found"*|*"didn't find section"*|*"unknown remote"*)
            fail "الوجهة '$rname' معرّفةٌ في .env لكن rclone لا يثِق بها — bash Scripts/drive-setup.sh --test" ;;
          *)
            warn "لم تُجبِ الوجهة '$rname' (rc=$rrc) — الأرجحُ بطءُ Google على client_id المشتركِ لا عطلُ توثيقٍ: $(printf '%s\n' "$rerr" | grep -m1 -E 'ERROR|CRITICAL|error:' | cut -c1-140)" ;;
        esac
      fi
    else
      warn "rclone غيرُ مثبتةٍ على المضيف: ارفعها بـ bash Scripts/drive-setup.sh --install، واركبها بالطبقة infra/rclone/docker-compose.offsite.yml"
    fi
  fi
  rconf="$(env_get "$ENV_FILE" RCLONE_CONFIG_DIR)"; rconf="${rconf%/}/rclone.conf"
  if [ "$rname" = "drive" ] && [ -z "$(env_get "$ENV_FILE" RCLONE_CONFIG_DRIVE_TOKEN)" ] \
     && [ ! -f "${rconf:-$HOME/.config/rclone/rclone.conf}" ]; then
    warn "وجهةُ drive بلا توكنٍ في البيئة وبلا ملفّ rclone.conf — الرفعُ سيفشل عند أول نسخة"
  fi
  [ "$(env_get "$ENV_FILE" BACKUP_CREATE_DAILY)" = "true" ] \
    && ok "النسخةُ المجدولةُ عاملة (كل 24 ساعة) والرفعُ بعدها مباشرة" \
    || warn "BACKUP_CREATE_DAILY=$(env_get "$ENV_FILE" BACKUP_CREATE_DAILY): لا دورةَ ليلية، فلن يُرفع شيءٌ حتى تنادي POST /api/backup/run"
else
  ok "BACKUP_OFFSITE=$off — النسخُ محليةٌ فقط (لا وجهَةَ خارجيةً تُفحص)"
fi

# ============================================================================
head2 "8) حالةُ أسماءِ الجداولِ في حاويةِ القاعدةِ (نقلُ نسخةٍ بين نظامَين)"
# ============================================================================
# الفرقُ صامتٌ حتى أولِ نداء: ويندوز يخزّنُ الأسماءَ صغيرةً ولا يفرّقُ الكبيرةَ
# (lower_case_table_names=1)، ولينكس يفرّقُ. نسخةٌ مأخوذةٌ من هذا تُستعادُ على ذاك
# فتكونُ الجداولُ «موجودةً» بأسماءٍ لا يطابقُها ما يولّدُهُ التطبيقَ من PascalCase،
# فيُظنَّ أن الاستعادةَ فشلتْ وهي ناجحةٌ بالحرفِ إلا في الحالةِ.
if command -v docker >/dev/null 2>&1 && docker compose ps --format '{{.Name}}' 2>/dev/null | grep -q isp_mysql; then
  lctn="$(docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B -e "SELECT @@lower_case_table_names"' 2>/dev/null | tr -d '[:space:]')"
  if [ -z "$lctn" ]; then
    warn "لم يُقرأَ @@lower_case_table_names من الحاوية — ادخلها: docker compose exec mysql mysql -N -e 'SELECT @@lower_case_table_names'"
  else
    case "$lctn" in
      0) warn "lower_case_table_names=0: الأسماءُ حسّاسةٌ للكبيرِ والصغيرِ — نسخةٌ من سيرفرٍ ويندوزيٍّ لا تُقرأُ جداولُها بعدَ الاستعادة (§9.1 في DEPLOY-AR.md)" ;;
      1) ok "lower_case_table_names=1: النقلُ بين ويندوز ولينكس لا يكسرُ أسماءَ الجداولِ" ;;
      *) ok "lower_case_table_names=$lctn" ;;
    esac
  fi
else
  ok "حاويةُ القاعدةِ لم تُقلعْ بعدَ — على حجمٍ جديدٍ أضِف --lower-case-table-names=1 إلى command في mysql قبلَ أولِ up إن كنتَ ستستعيدُ نسخةً من نظامٍ آخر (على حجمٍ قائمٍ لن يقلعَ MySQL مع قيمةٍ غيرِ قيمتِهِ المُعنَّتة)"
fi

# هل يسمعُ راوترٌ بعنوانٍ ما في قائمةِ clients.conf؟ مقارنةٌ بالمضيفِ أو بادئةِ
# الشبكةِ (/8 /16 /24 /32) لا بحسابِ البتّات: ما في القائمةِ يدويٌّ، والأسئلةُ هنا
# عن العناوينِ لا عن الأسرارِ — فلا يُقرأُ عمودُ secret ولا يُطبعُ أبداً.
nas_in_allowed() {
  local ip="$1" a base
  [ -z "$ip" ] && return 1
  for a in $ALLOWED_CLIENTS; do
    [ "$a" = "$ip" ] && return 0
    case "$a" in
      *:*/*)
        # بادئةُ IPv6: لا حسابَ للبتّات هنا، وما قبلِ «::» يكفي عنواناً محليّاً
        # من نوعِ fd00::/64 — والأدقُّ من الصمتِ أن يُقالَ إنه تقريبٌ لا مطابقة.
        base="${a%%/*}"; base="${base%%:*}"
        [ -n "$base" ] && case "$ip" in "$base":*) return 0 ;; esac ;;
      */*)
        base="${a%%/*}"
        case "$a" in
          */32) [ "$base" = "$ip" ] && return 0 ;;
          */24) [ "${ip%.*}" != "$ip" ] && [ "${ip%.*}" = "${base%.*}" ] && return 0 ;;
          */16) [ "$(printf '%s' "$ip" | cut -d. -f1,2)" = "$(printf '%s' "$base" | cut -d. -f1,2)" ] && return 0 ;;
          */8)  [ "${ip%%.*}" != "$ip" ] && [ "${ip%%.*}" = "${base%%.*}" ] && return 0 ;;
        esac ;;
    esac
  done
  return 1
}

# ============================================================================
head2 "9) مخططُ RADIUS في القاعدةِ (الرفضُ الذي بلا سطرِ خطأ)"
# ============================================================================# الصمتُ هو الخطرُ هنا: قاعدةٌ أُنشئتْ من التطبيقِ وحدَها (حجمٌ قديمٌ قبلَ أن تُركَّب
# سكربتاتُ initdb) تُقِلع لها RADIUS وتسمعُ على 1812 وترفضُ كلَّ حزمةٍ دون أن تُطبعَ
# كلمةُ خطأٍ واحدة. القياسُ 2026-12-01: Access-Reject لا سببَ له في السجل، والسببُ
# أن radcheck نفسه غيرُ موجود. كذلك مستخدمُ RADIUS: إن لم يكنْ مُنشَءاً يفشلُ اتصالُ
# الوحدةِ بصمتٍ مثلَه تماماً.
if command -v docker >/dev/null 2>&1 && docker compose ps --format '{{.Name}}' 2>/dev/null | grep -q isp_mysql; then
  rdb="$(env_get "$ENV_FILE" DB_NAME)"; rdb="${rdb:-isp_system}"
  case "$rdb" in
    *[!A-Za-z0-9_$]*) warn "اسمُ القاعدة '$rdb' فيه رموزٌ غيرُ أسماءِ الجداول — لم يُفحص مخططُ RADIUS" ;;
    *)
      have="$(printf "SELECT table_name FROM information_schema.tables WHERE table_schema='%s' AND table_name IN ('radcheck','radreply','radgroupcheck','radgroupreply','radusergroup','radacct','radpostauth','nas');" "$rdb" \
              | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r' | sort | tr '\n' ' ')"
      missing=""
      for t in nas radacct radcheck radgroupcheck radgroupreply radpostauth radreply radusergroup; do
        case " $have " in *" $t "*) : ;; *) missing="$missing $t" ;; esac
      done
      if [ -z "$have" ]; then
        fail "لا جدولَ RADIUSَ واحدَ في '$rdb' — كلُّ حزمةٍ ستُرَدُّ بـ Access-Reject بلا سطرِ خطأ: docker compose exec -T mysql sh -c 'sh /docker-entrypoint-initdb.d/03-radius-schema.sh'"
      elif [ -n "$missing" ]; then
        fail "مخططُ RADIUS ناقصٌ في '$rdb':$missing — نفسُ الرفضِ الصامت؛ أعدِ التطبيقَ بالأمرِ نفسِه أعلاه"
      else
        ok "الجداولُ الثمانيةُ لمخططِ RADIUS موجودةٌ في '$rdb'"
      fi

      # حدُّ الجلسةِ يُكتبُ في radcheck مع أولِ بطاقة، لكنَّ عدَّ الجلساتِ المفتوحةِ في
      # rlm_sql يستندُ إلى جدولِ nasreload في استعلاماتِ الحزمةِ الأصلية. الجدولُ لم يكنْ
      # في مخططِنا قبلَ 2026-12-02، فقاعدةٌ نصبتَها قبلَ ذلك تُطبّقُ التاريخَ والسّعةَ
      # وتتركُ الخطَّ الثاني يَدخل: استعلامُ العدِّ يُخطئُ عندَ كلِّ دخولٍ والتطبيقُ يقرأُ
      # الخطأَ «لا حدَّ» — فلا سطرَ خطأٍ في السجلِ ولوحةٌ تقولُ «جلسةٌ واحدة». القياسُ
      # 2026-12-02: دخولٌ ثانٍ وسطرٌ مفتوحٌ في radacct = Access-Accept، ومع الجدولِ = Access-Reject.
      case " $have " in
        *" radcheck "*)
          pair="$(printf "SELECT (SELECT COUNT(*) FROM \`%s\`.radcheck WHERE attribute='Simultaneous-Use'), (SELECT COUNT(*) FROM information_schema.tables WHERE table_schema='%s' AND table_name='nasreload');" "$rdb" "$rdb" \
                  | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r' | tr '\t' ' ')"
          lim=""; tbl=""
          case "$pair" in *" "*) lim="${pair%% *}"; tbl="${pair##* }" ;; esac
          case "$lim" in ""|*[!0-9]*) lim="" ;; esac
          case "$tbl" in ""|*[!0-9]*) tbl="" ;; esac
          if [ -z "$lim" ] || [ -z "$tbl" ]; then
            warn "لم يُقرأَ حدُّ الجلسةِ من '$rdb' — تحققُ يدوياً: SELECT COUNT(*) FROM ${rdb}.radcheck WHERE attribute='Simultaneous-Use'; وانتبهْ لوجودِ جدولِ nasreload"
          elif [ "$lim" = "0" ]; then
            info "لا سطرَ Simultaneous-Use في radcheck: لا حدَّ على بطاقةٍ بعد، فلا معنى للجدولِ الآن"
          elif [ "$tbl" = "0" ]; then
            fail "الحدُّ مكتوبٌ في $lim بطاقةً وجدولُ nasreload غيرُ موجودٍ في '$rdb' — عدُّ الجلساتِ يفشلُ عندَ كلِّ دخولٍ بصمتٍ فيُقبلُ الخطُّ الثاني؛ العلاجُ: docker compose exec -T mysql sh -c 'sh /docker-entrypoint-initdb.d/03-radius-schema.sh' ولا حاجةَ لإعادةِ إقلاع"
          else
            ok "حدُّ الجلسةِ مُطبَّق: $lim بطاقةً وجدولُ nasreload موجودٌ في '$rdb'"
          fi
          ;;
      esac

      # عقدُ الأعمدةِ هو الشطرُ الثاني من نفسِ الفئةِ: استعلاماتُ الحزمةِ تسمّي 63 زوجاً
      # من «جدولٍ وعمودٍ»، والعمودُ الناقصُ خطأُ 1054 يقرأُهُ rlm_sql «لا نتيجةً» ويُمضي
      # الحزمةَ بلا سطرِ خطأٍ — كما كانَ nasreload قبلَ #224. القياسُ 2026-12-02: ثلاثةٌ
      # وعشرونَ استعلاماً من queries.conf تمرُّ على EXPLAIN فوقَ قاعدةٍ من مخططِنا.
      # ملاحظةٌ في العلاجِ: إعادةُ تطبيقِ radius_schema.sql لا تُفيدُ وحدها، لأنَّ
      # CREATE TABLE IF NOT EXISTS يتخطى الجدولَ الموجودَ ولا يزدُ عموداً — فاللازمُ ALTER.
      if [ -n "$have" ] && [ -f "radius/database/radius_sql_contract.txt" ]; then
        need_pairs="$(sed -E 's/^[[:space:]]+//; s/[[:space:]]+$//' radius/database/radius_sql_contract.txt \
                      | grep -v '^#' | grep -v '^$')"
        need_count="$(printf '%s\n' "$need_pairs" | grep -c .)"
        if [ "$need_count" = "0" ]; then
          warn "ملفُ عقدِ rlm_sql فارغٌ: لا جولةَ على الأعمدةِ — أعدْ توليدَه من queries.conf"
        else
          pair_list="$(printf '%s\n' "$need_pairs" | sed "s/^/'/; s/$/',/" | tr '\n' ' ')"
          pair_list="${pair_list%, }"
          found_pairs=" $(printf "SELECT CONCAT(TABLE_NAME,'.',COLUMN_NAME) FROM information_schema.columns WHERE TABLE_SCHEMA='%s' AND CONCAT(TABLE_NAME,'.',COLUMN_NAME) IN (%s)" "$rdb" "$pair_list" \
                         | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r' | tr '\n' ' ') "
          if [ "${#found_pairs}" -le 2 ]; then
            warn "لم يُقرأَ عقدُ أعمدةِ RADIUS من '$rdb' — تحققُ يدوياً: SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.columns WHERE TABLE_SCHEMA='${rdb}'"
          else
            gap_cols=""
            for p in $need_pairs; do
              case "$found_pairs" in *" $p "*) : ;; *) gap_cols="$gap_cols $p" ;; esac
            done
            if [ -n "$gap_cols" ]; then
              fail "عقدُ rlm_sql ناقصٌ في '$rdb' — الأعمدةُ المفقودةُ:$gap_cols — كلُّ استعلامٍ يسمّيها يُخطئُ 1054 فيُقرأُ «لا نتيجةً»؛ والعلاجُ ALTER TABLE ... ADD COLUMN من radius/database/radius_schema.sql، لا إعادةَ تطبيقٍ للملفِّ لأنَّ CREATE TABLE IF NOT EXISTS يتخطى الموجودَ"
            else
              ok "عقدُ rlm_sql قائمٌ في '$rdb': $need_count زوجاً تطلبُه استعلاماتُ الحزمةِ كلُّها"
            fi
          fi
        fi
      fi

      # «ويكونُ حسبَ السرعةِ المحددةِ» يُقاسُ ولا يُفترَض: الحدُّ لا يعيشُ في الباقةِ بل
      # في سطرِ radreply. القياسُ 2026-12-02 على القاعدةِ الحيّةِ: أربعُ باقاتٍ نشِطةٍ
      # كلُّها بصيغةٍ لم يكنْ المُجمِّعُ القديمُ يقرؤُها («2Mb/s» و«16Mb/s») فلم يكنْ
      # حدٌّ يُكتبُ من تفعيلٍ ولا تجديدٍ، وثلاثةُ اشتراكاتٍ لم تنتهِ بعدُ لا سطرَ
      # radcheck لها أصلاً — أيْ بطاقاتٌ لم تُكتَبْ، لا بطاقاتٌ بلا سقفٍ.
      case " $have " in
        *" radreply "*)
          plan_rows="$(printf "SELECT Name, IFNULL(Speed,'') FROM \`%s\`.Plans WHERE IsActive=1 ORDER BY Id;" "$rdb" \
                        | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          if [ -z "$plan_rows" ]; then
            info "لم تُقرأَ باقاتٌ نشِطةٌ من '$rdb' — لا قياسَ على سرعةِ الباقاتِ"
          else
            unreadable=""
            blank=""
            while IFS=$'\t' read -r pname pspeed; do
              [ -n "$pname" ] || continue
              if [ -z "$(printf '%s' "$pspeed" | tr -d '[:space:]')" ]; then
                blank="$blank «$pname»"
              elif ! rate_readable "$pspeed"; then
                unreadable="$unreadable «$pname=$pspeed»"
              fi
            done <<PLAN_ROWS
$plan_rows
PLAN_ROWS
            if [ -n "$unreadable" ]; then
              fail "سرعةُ باقاتٍ لا يقرؤُها الراديوس:$unreadable — الحدُّ لا يُكتبُ فيُجدَّدُ العميلُ على السقفِ القديمِ؛ الصيغةُ 10M أو 5M/20M من شاشةِ الباقاتِ"
            elif [ -n "$blank" ]; then
              warn "باقاتٌ نشِطةٌ بلا سرعةٍ مكتوبةٍ:$blank — الإنشاءُ والتجديدُ يرفضانِ اليومَ ولا يخترعانِ 1M؛ اكتبْ حدَّها لتُطبَّقَ البندُ الأولُ من خطةِ التشغيلِ"
            else
              ok "سرعاتُ الباقاتِ النشِطةِ مقروءةٌ كلها في '$rdb'"
            fi
          fi

          rateless="$(printf "SELECT COUNT(*) FROM \`%s\`.Subscriptions s JOIN \`%s\`.Clients c ON c.Id=s.ClientId LEFT JOIN \`%s\`.radreply r ON r.username=c.Username AND r.attribute='Mikrotik-Rate-Limit' WHERE s.EndDate>NOW() AND r.username IS NULL;" "$rdb" "$rdb" "$rdb" \
                       | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          # «بلا حدٍّ» صفتانِ مختلفتانِ: بطاقةٌ لا radcheck لها لا تدخلُ أصلاً، فخلطُهما
          # في سطرٍ واحدٍ «تتصلُ بلا سقفٍ» يخفي الأسوأَ عن الموظفِ.
          nocard=""
          case " $have " in
            *" radcheck "*)
              nocard="$(printf "SELECT COUNT(*) FROM \`%s\`.Subscriptions s JOIN \`%s\`.Clients c ON c.Id=s.ClientId WHERE s.EndDate>NOW() AND NOT EXISTS (SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username);" "$rdb" "$rdb" "$rdb" \
                         | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
              ;;
          esac
          case "$nocard" in ""|*[!0-9]*) nocard=0 ;; esac
          case "$rateless" in
            ""|*[!0-9]*)
              warn "لم يُقرأَ غطاءُ الحدِّ من '$rdb' — تحققُ يدوياً: SELECT c.Username FROM ${rdb}.Clients c JOIN ${rdb}.Subscriptions s ON s.ClientId=c.Id LEFT JOIN ${rdb}.radreply r ON r.username=c.Username AND r.attribute='Mikrotik-Rate-Limit' WHERE s.EndDate>NOW() AND r.username IS NULL"
              ;;
            0)
              ok "كلُّ اشتراكٍ لم ينتهِ بعدُ له سطرُ Mikrotik-Rate-Limit في '$rdb'"
              ;;
            *)
              # ليسَ حاجزاً: رفعُ السرعةِ المدفوعُ يستبدلُ حدَّ الباقةِ بحقٍّ، والفرقُ بينَ
              # «بلا سقفٍ» و«سقفٌ غيرُ الباقةِ» لا يُقرَرُ من الجدولِ بل من آخرِ فاتورةٍ.
              rest=$((rateless - nocard))
              if [ "$rest" -lt 0 ]; then rest=0; fi
              if [ "$nocard" -gt 0 ]; then
                warn "$nocard بطاقةً حيّةً لا سطرَ radcheck لها في '$rdb' — بطاقةٌ مفقودةٌ فدخولُها مرفوضٌ لا مفتوحٌ بلا سقفٍ؛ العلاجُ تغييرُ كلمةِ المرورِ من اللوحةِ أو البوابةِ فإنَّهُ يكتبُ البطاقةَ من الباقةِ الحيّةِ"
              fi
              if [ "$rest" -gt 0 ]; then
                warn "$rest بطاقةً حيّةً بلا سطرِ Mikrotik-Rate-Limit في '$rdb' — تتصلُ بلا سقفٍ؛ العلاجُ تجديدُ الاشتراكِ أو PUT /api/clients/{id}/speed بنفسِ رقمِ الباقةِ"
              else
                ok "بطاقاتُ الاشتراكاتِ التي لم تنتهِ بعدُ مكتوبةٌ في '$rdb' وحدُّها مكتوبٌ"
              fi
              ;;
          esac
          ;;
      esac

      # « ويفصلُهُ إذا انتهى» يُقاسُ كما قيسَ الحدُّ: التاريخُ لا يعيشُ في الاشتراكِ بل في
      # سطرِ Expiration بكتابةِ «dd MMM yyyy HH:mm:ss»، واللوحةُ خضراءُ كُتبَ أو لم يُكتَب.
      # الحزامُ حيٌّ فعلاً: «expiration» في authorize بعدَ «-sql» (قيسَ 2026-12-02 في
      # الحاويةِ)، والمُفسِّرُ يقرَأُ الكتابةَ أعلاهَ ويرمي ما سواها (radclient -x).
      # البرهانُ على قاعدةٍ رَميٍّ 2026-12-02: من ستةِ أحوالٍ أمسكَ الاستعلامُ ثلاثةً —
      # منتهيةٌ بلا حزامٍ، وحيّةٌ بلا حزامٍ، وحيّةٌ حزامُها مضى — وأخفى السليمةَ، فلا
      # يخلطُ العددُ الواحدُ بينَ من يَدفَعُ ولا يدخلُ ومن يدخلُ بلا دَفْعٍ.
      case " $have " in
        *" radcheck "*)
          date_rows="$(printf "SELECT 'expired_open', COUNT(DISTINCT c.Id) FROM \`%s\`.Clients c JOIN \`%s\`.Subscriptions s ON s.ClientId=c.Id WHERE s.EndDate=(SELECT MAX(s2.EndDate) FROM \`%s\`.Subscriptions s2 WHERE s2.ClientId=c.Id) AND s.EndDate<NOW() AND EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username) AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Auth-Type' AND rc.value='Reject') AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Expiration' AND STR_TO_DATE(rc.value,'%%d %%M %%Y %%H:%%i:%%s')<NOW()) UNION ALL SELECT 'active_no_belt', COUNT(DISTINCT c.Id) FROM \`%s\`.Clients c JOIN \`%s\`.Subscriptions s ON s.ClientId=c.Id AND s.EndDate>NOW() WHERE EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username) AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Expiration') UNION ALL SELECT 'live_belt_past', COUNT(DISTINCT c.Id) FROM \`%s\`.Clients c JOIN \`%s\`.Subscriptions s ON s.ClientId=c.Id WHERE s.EndDate=(SELECT MAX(s2.EndDate) FROM \`%s\`.Subscriptions s2 WHERE s2.ClientId=c.Id) AND s.EndDate>NOW() AND EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Expiration' AND STR_TO_DATE(rc.value,'%%d %%M %%Y %%H:%%i:%%s')<NOW()) AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Auth-Type' AND rc.value='Reject') UNION ALL SELECT 'belt_unreadable', COUNT(DISTINCT rc.Username) FROM \`%s\`.radcheck rc JOIN \`%s\`.Clients c ON c.Username=rc.Username WHERE rc.attribute='Expiration' AND STR_TO_DATE(rc.value,'%%d %%M %%Y %%H:%%i:%%s') IS NULL AND STR_TO_DATE(rc.value,'%%Y-%%m-%%d %%H:%%i:%%s') IS NULL AND STR_TO_DATE(rc.value,'%%Y-%%m-%%d') IS NULL;" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" \
                           | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          dopen="$(printf '%s\n' "$date_rows" | awk -F'\t' '$1=="expired_open"{print $2}')"
          dbelt="$(printf '%s\n' "$date_rows" | awk -F'\t' '$1=="active_no_belt"{print $2}')"
          dpast="$(printf '%s\n' "$date_rows" | awk -F'\t' '$1=="live_belt_past"{print $2}')"
          dbad="$(printf '%s\n' "$date_rows" | awk -F'\t' '$1=="belt_unreadable"{print $2}')"
          case "$dopen" in
            ""|*[!0-9]*)
              warn "لم يُقرأَ تطبيقُ التاريخِ من '$rdb' — تحقّقُ يدوياً: SELECT c.Username FROM ${rdb}.Clients c JOIN ${rdb}.Subscriptions s ON s.ClientId=c.Id AND s.EndDate<NOW() WHERE NOT EXISTS (SELECT 1 FROM ${rdb}.radcheck rc WHERE rc.Username=c.Username AND (rc.attribute='Auth-Type' OR (rc.attribute='Expiration' AND STR_TO_DATE(rc.value,'%d %M %Y %H:%i:%s')<NOW())))"
              ;;
            0)
              ok "لا بطاقةً انتهتْ ولا يزالُ بابُها مفتوحاً في '$rdb'"
              ;;
            *)
              # منتهٍ يقبلُ الدخولَ مالٌ يذهبُ: حاجزٌ إن أطفأَ الموظفُ الحلقةَ التي تُغلِقُهُ،
              # وتنبيهٌ إن كانتْ شغّالةً فإنَّ دورتَها القادمةَ تُغلِقُهُ.
              if [ "$sch" = "false" ]; then
                fail "$dopen بطاقةً انتهتْ ولا يزالُ بابُها مفتوحاً في '$rdb' وحلقةُ المنتهينَ مُطفأةٌ (SCHEDULING_ENABLED=false) — لا أحدَ يقطعُها: شغّلِ الحلقةَ أو اقطعْها من اللوحةِ سطراً سطراً"
              else
                warn "$dopen بطاقةً انتهتْ ولا يزالُ بابُها مفتوحاً في '$rdb' — تُغلِقُها دورةُ المنتهينَ القادمةَ، فلا تتّكلْ عليها إن كانتِ الحاويةُ موقوفةً"
              fi
              ;;
          esac
          case "$dbelt" in
            ""|*[!0-9]*) : ;;
            0) ok "كلُّ بطاقةٍ حيّةٍ في '$rdb' لها سطرُ Expiration" ;;
            *) warn "$dbelt بطاقةً حيّةً بلا سطرِ Expiration في '$rdb' — تاريخُ الاشتراكِ لا يردُّها في RADIUS، فالقطعُ كلُّهُ على حلقةِ المنتهينَ" ;;
          esac
          # الحزامُ المكتوبُ أقدمُ من اليومِ والاشتراكُ حيٌّ = مشتركٌ يدفعُ ولا يدخلُ،
          # وهوَ عكسُ الحالةِ السابقةِ ولا يُقرَرُ أيُّهما أصلحُ من سطرٍ واحدٍ.
          case "$dpast" in
            ""|*[!0-9]*) : ;;
            0) ok "لا بطاقةً حيّةً ردَّها سطرُ Expirationٍ مضى في '$rdb'" ;;
            *) warn "$dpast بطاقةً حيّةً في '$rdb' وسطرُ Expirationِها أقدمُ من اليومِ — تُرفَضُ في RADIUS باقتَها لم تنتهِ؛ العلاجُ تجديدُ الاشتراكِ أو حذفُ السطرِ فإنَّ القطعَ المقصودَ يُكتَبُ Auth-Type:=Reject" ;;
          esac
          # الصيغةُ عقدٌ لا زينةُ: مُفسِّرُ توقيتِ الراديوسِ يقرأُ «01 Jan 2025 12:00:00»
          # و«2025-01-01 12:00:00» ويرمي «13/01/2025» بخطئِهِ — وسطرٌ لا يُقرَأُ حزامٌ
          # مزخرفٌ، والفحصُ القارئُ وحدَهُ لا يمسيهِ صِفراً.
          case "$dbad" in
            ""|*[!0-9]*) : ;;
            0) ok "صيغةُ سطورِ Expirationِ في '$rdb' يقرؤُها مُفسِّرُ توقيتِ الراديوسِ" ;;
            *) warn "$dbad سطرَ Expirationِ صيغتُهُ لا تُقرَأُ وقتاً في '$rdb' — الحزامُ مزخرفٌ لا يردُّ أحداً؛ اكتبْهُ «dd MMM yyyy HH:mm:ss» أو ISO كما تكتبُهُما اللوحةُ" ;;
          esac
          ;;
      esac

      # بطاقةٌ لها سطرٌ في radcheck ولا صفَّ لها في Clients: حذفٌ جرى والقاعدةُ
      # موصودةٌ، أو تراجعُ استيرادٍ كنسَ الصفَّ وتركَ السطرَ — واللوحةُ لا تراه ولا
      # فاتورةَ تُحصيهِ، وهوَ يدخلُ الشبكةَ. القياسُ 2026-12-02 على isp_system: صفرٌ.
      case " $have " in
        *" radcheck "*)
          orphan_rows="$(printf "SELECT 'orphan_open', COUNT(*) FROM (SELECT rc.Username FROM \`%s\`.radcheck rc LEFT JOIN \`%s\`.Clients c ON c.Username=rc.Username WHERE c.Id IS NULL AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck r2 WHERE r2.Username=rc.Username AND r2.attribute='Auth-Type' AND r2.value='Reject') GROUP BY rc.Username) g_open UNION ALL SELECT 'orphan_any', COUNT(*) FROM (SELECT rc.Username FROM \`%s\`.radcheck rc LEFT JOIN \`%s\`.Clients c ON c.Username=rc.Username WHERE c.Id IS NULL GROUP BY rc.Username) g_all;" "$rdb" "$rdb" "$rdb" "$rdb" "$rdb" \
                           | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          gon="$(printf '%s\n' "$orphan_rows" | awk -F'\t' '$1=="orphan_open"{print $2}')"
          gall="$(printf '%s\n' "$orphan_rows" | awk -F'\t' '$1=="orphan_any"{print $2}')"
          case "$gon" in
            ""|*[!0-9]*)
              warn "لم تُقرَأِ البطاقاتُ اليتيمةُ من '$rdb' — تحقّقُ يدوياً: SELECT DISTINCT rc.Username FROM ${rdb}.radcheck rc LEFT JOIN ${rdb}.Clients c ON c.Username=rc.Username WHERE c.Id IS NULL"
              ;;
            0)
              ok "لا بطاقةَ RADIUS مفتوحةً بلا صاحبٍ في '$rdb'"
              ;;
            *)
              # يتيمةٌ مفتوحةٌ = إنترنتُ بلا حسابٍ: حاجزٌ لأنَّ لا شاشةَ تُمسكُها بعدَ اليومِ.
              fail "$gon بطاقةٌ في radcheck لا عميلَ لها في '$rdb' وبابُها مفتوحٌ — تدخلُ ولا تُحصيها فاتورةٌ ولا تُمسكُها اللوحةُ: اقفُلْها بسطرِ Auth-Type:=Reject أو امحُ سطورَها من radcheck بعدَ التأكّدِ"
              ;;
          esac
          case "$gall" in
            ""|*[!0-9]*) : ;;
            0) : ;;
            *) warn "$gall بطاقةٌ يتيمةٌ في '$rdb' بحالاتِها كلِّها (مرفوضُها معَ مفتوحِها) — امحُ سطورَها من radcheck/radreply إذا تأكّدتَ أنَّ لا عميلَ بهذا الاسمِ" ;;
          esac
          ;;
      esac

      # لوحةٌ تقولُ موقوفاً وبطاقةٌ تَقبلُ الدخولَ: الإيقافُ اليدويُّ أو حلقةُ المنتهينَ
      # رمى نتيجةَ الكتابةِ أرضاً — «DisconnectUserُ» كانَ يُغلِقُ الجلسةَ ويَعِدُ بالتعطيلِ
      # ثمَّ يردُّ صواباً دائماً. القياسُ 2026-12-02 على isp_system: صفرٌ.
      case " $have " in
        *" radcheck "*)
          cut_open="$(printf "SELECT COUNT(DISTINCT c.Id) FROM \`%s\`.Clients c WHERE c.Status IN ('Suspended','Expired') AND EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username) AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Auth-Type' AND rc.value='Reject') AND NOT EXISTS(SELECT 1 FROM \`%s\`.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Expiration' AND STR_TO_DATE(rc.value,'%%d %%M %%Y %%H:%%i:%%s')<NOW());" "$rdb" "$rdb" "$rdb" "$rdb" \
                       | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          case "$cut_open" in
            ""|*[!0-9]*)
              warn "لم تُقرَأِ البطاقاتُ الموقوفةُ من '$rdb' — تحقّقُ يدوياً: SELECT c.Username FROM ${rdb}.Clients c WHERE c.Status IN ('Suspended','Expired') AND NOT EXISTS(SELECT 1 FROM ${rdb}.radcheck rc WHERE rc.Username=c.Username AND rc.attribute='Auth-Type' AND rc.value='Reject')"
              ;;
            0)
              ok "لا موقوفَ في اللوحةِ تَقبلُ بطاقتُهُ الدخولَ في '$rdb'"
              ;;
            *)
              fail "$cut_open مشتركٌ موقوفٌ أو منتهٍ في '$rdb' وبطاقَتُهُ لم تُقفَلْ — يدخلُ الشبكةَ واللوحةُ تقولُ غيرَ ذلكَ: أوقِفْهُ من بطاقةِ المشتركِ، أو اكتبْ سطرَ Auth-Type:=Reject في radcheck بعدَ أن يصلَ التطبيقُ إلى القاعدةِ"
              ;;
          esac
          ;;
      esac

      # سطرٌ في radacct بلا acctstoptime لعميلٍ موقوفٍ: الفصلُ جرى والإغلاقُ لم يَبلُغْ،
      # فاللوحةُ والجلساتُ الحيّةُ وتعدادُ «حسابٌ واحدٌ» كلُّها تقرأُ رقماً واحداً كاذباً.
      # ستُّ ساعاتٍ سِعةٌ للفصلِ البطيءِ لا للنسيانِ. القياسُ 2026-12-02 على isp_system: صفرٌ.
      case " $have " in
        *" radacct "*)
          stale_acct="$(printf "SELECT COUNT(*) FROM \`%s\`.radacct ra JOIN \`%s\`.Clients c ON c.Username=ra.Username WHERE ra.acctstoptime IS NULL AND c.Status IN ('Suspended','Expired') AND ra.acctstarttime<NOW()-INTERVAL 6 HOUR;" "$rdb" "$rdb" \
                        | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
          case "$stale_acct" in
            ""|*[!0-9]*)
              warn "لم يُقرَأِ الجلساتُ المفتوحةُ من '$rdb' — تحقّقُ يدوياً: SELECT ra.Username FROM ${rdb}.radacct ra JOIN ${rdb}.Clients c ON c.Username=ra.Username WHERE ra.acctstoptime IS NULL AND c.Status IN ('Suspended','Expired')"
              ;;
            0)
              ok "لا جلسةٌ محاسبيةٌ معلّقةٌ على موقوفٍ في '$rdb'"
              ;;
            *)
              warn "$stale_acct جلسةٌ في radacct بقيتْ مفتوحةً لأكثرَ من ستِّ ساعاتٍ على عميلٍ موقوفٍ في '$rdb' — تُحصى حيّةً وتُبطِلُ مقعدَ الحسابِ الفريدِ: افصلْها من شاشةِ الجلساتِ أو أغلِقِ السطرَ بـ acctstoptime=NOW()"
              ;;
          esac
          ;;
      esac

      # جدولُ nas يسجّلُ الراوترات بسرٍّ لكلِّ جهاز، لكنَّ read_clients=no في
      # mods-available/sql يجعلُ القرارَ في clients.conf وحدها: سطرٌ في nas لا اسمَ
      # له في RADIUS_ALLOWED_CLIENTS = لوحةٌ خضراءُ وراوترٌ تُردُّ كلُّ حزمةٍ منه
      # بلا سطرِ خطأٍ يُذكر. العناوينُ تُقرأُ من الحاويةِ الحيّةِ إن كانت قائمةً —
      # لأنَّ ما في .env قد لا هو ما رُئيَ عندَ الإقلاع.
      case " $have " in
        *" nas "*)
          ALLOWED_RAW="$(docker compose exec -T radius printenv RADIUS_ALLOWED_CLIENTS 2>/dev/null | tr -d '\r')"
          [ -z "$ALLOWED_RAW" ] && ALLOWED_RAW="$(env_get "$ENV_FILE" RADIUS_ALLOWED_CLIENTS)"
          if [ -z "$ALLOWED_RAW" ]; then
            ALLOWED_CLIENTS="127.0.0.1"          # مثلَ بابِ entrypoint: لا أحدَ يدخلُ من الخارج
          elif [ -z "$(printf '%s' "$ALLOWED_RAW" | tr -dc '[:alnum:]')" ]; then
            ALLOWED_CLIENTS=""
            warn "RADIUS_ALLOWED_CLIENTS رموزٌ لا عناوينَ فيه — كتلتُها في clients.conf تُولَّدُ فارغةً وراوتّرُك لن يسمعَ به أحد"
          else
            ALLOWED_CLIENTS="$ALLOWED_RAW"
          fi
          if [ -n "$ALLOWED_CLIENTS" ]; then
            nasnames="$(printf "SELECT nasname FROM %s.nas ORDER BY nasname LIMIT 200;" "$rdb" \
                        | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -d '\r')"
            unseen=""
            cnt=0
            for n in $nasnames; do
              cnt=$((cnt + 1))
              nas_in_allowed "$n" || unseen="$unseen $n"
            done
            if [ "$cnt" = 0 ]; then
              info "جدولُ nas فارغٌ: لا راوترٌ مسجَّلٌ في RADIUS، فلا اتصالٌ من جهازٍ حتى تُضيفَ واحداً من تبويبة المايكروتيك"
            elif [ -n "$unseen" ]; then
              warn "أسطرٌ في nas لا يسمعُ بها clients.conf:$unseen — راوتراتٌ تسجّلُها اللوحةُ وترفضُها RADIUS (read_clients=no). العلاجُ: أضِفْها إلى RADIUS_ALLOWED_CLIENTS في .env ثم docker compose up -d --force-recreate radius، أو فعّلْ قراءةَ العملاءِ من الجدولِ إن أردتَ أسراً لكلِّ جهاز"
            else
              ok "أسطرُ nas الـ$cnt كلُّها مسموحٌ لها في clients.conf"
            fi
          fi
          ;;
      esac

      # الصورةُ الحديثةُ تكتب 'SQL-Removed' في عمود pass، لكنَّ الصفوفَ القديمةَ لم
      # تُمسَّ: قاعدةٌ عملتْ قبلَ الإصلاح ما زالت تحتفظُ بكلماتِ مرورِ المشتركين
      # نصّاً. السؤالُ موجودٌ لا عدٌّ، فـ LIMIT ينهيُ الفحصَ عند أولِ خمسةِ أسطرَ
      # بدلاً من كنسِ جدولٍ قد يبلغُ ملايينَ المحاولات.
      case " $have " in
        *" radpostauth "*)
          leaked="$(printf "SELECT COUNT(*) FROM (SELECT 1 FROM \`%s\`.radpostauth WHERE pass IS NOT NULL AND pass NOT IN ('','SQL-Removed') LIMIT 5) x;" "$rdb" \
                    | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -dc '0-9')"
          if [ -z "$leaked" ]; then
            warn "لم يُقرأَ عمودُ pass من radpostauth — تحققُ يدوياً: SELECT COUNT(*) FROM ${rdb}.radpostauth WHERE pass NOT IN ('','SQL-Removed');"
          elif [ "$leaked" = "0" ]; then
            ok "radpostauth لا يحفظُ كلمةَ مرورٍ نصّاً في '$rdb'"
          else
            warn "بقيت في radpostauth أسطرٌ العمودُ pass فيها غيرُ 'SQL-Removed' في '$rdb' — كلماتُ مرورٍ نصّاً من قبلِ الإصلاح. التنظيفُ كتابةٌ على قاعدةٍ حيّةٍ فلا يُجرى هنا، وبهذا الأمرِ وحده: docker compose exec -T mysql sh -c 'MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -N -B ${rdb}' <<< \"UPDATE radpostauth SET pass='SQL-Removed' WHERE pass <> '' AND pass <> 'SQL-Removed';\" — ولا شيءَ في التطبيقِ يقرأُ العمود"
          fi
          ;;
      esac

      ruser="$(env_get "$ENV_FILE" RADIUS_DB_USER)"; ruser="${ruser:-radius_user}"
      case "$ruser" in
        *[!A-Za-z0-9_$]*) warn "اسمُ مستخدمِ RADIUS '$ruser' غيرُ صالحٍ للسؤالِ عنه" ;;
        *)
          ucnt="$(printf "SELECT COUNT(*) FROM mysql.user WHERE user='%s';" "$ruser" \
                  | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -dc '0-9')"
          if [ -z "$ucnt" ]; then
            warn "لم يُقرأَ وجودُ '$ruser' من mysql.user — تحققُ يدوياً: docker compose exec mysql mysql -N -e \"SELECT user FROM mysql.user\""
          elif [ "$ucnt" = "0" ]; then
            fail "مستخدمُ RADIUS '$ruser' غيرُ موجود: وحدةُ sql تفشلُ في الاتصالِ فلا يُقرأُ radcheck ولا تُكتبُ radacct — docker compose exec -T mysql sh /docker-entrypoint-initdb.d/01-radius-user.sh ثم docker compose restart radius"
          else
            ok "مستخدمُ RADIUS '$ruser' موجود"
          fi
          ;;
      esac
      ;;
  esac
else
  ok "حاويةُ القاعدةِ غيرُ عاملةٍ — فُحصَ المخططُ عند أولِ إقلاعٍ بعدَ أن تُنشأَ الأحجام"
fi

# ============================================================================
head2 "10) الطبقةُ الإحصائيةُ المصاحبة (الرسومُ والشواذُ والانقطاع)"
# ============================================================================
# ثلاثُ حالاتٍ صامتةٍ عندَ هذا الباب: مطفأٌ فيردُّ الجسرُ 503 باسمِ الباب، ومفتوحٌ
# بلا حاويةٍ فيردُّ 502، ومفتوحٌ بحاويةٍ لا يقرأُ بها أحداً من القاعدةِ فيُرجِعُ
# أصفاراً على شاشةٍ خضراء. أخطَرُ الثلاثةِ الأخيرَةُ، فالبابُ هنا يُقرأُ من الحاويةِ
# الحيّةِ لا من الملفِ لأنَّ ما في .env قد لا هو ما رُئيَ عندَ الإقلاع.
ana="$(docker compose exec -T backend printenv Analytics__Service__Enabled 2>/dev/null | tr -d '\r')"
[ -z "$ana" ] && ana="$(env_get "$ENV_FILE" ANALYTICS_SERVICE_ENABLED)"
case "${ana:-false}" in
  true|True|TRUE)
    atok="$(docker compose exec -T backend printenv ANALYTICS_INTERNAL_TOKEN 2>/dev/null | tr -d '\r\n')"
    if [ "${#atok}" -lt 32 ]; then
      fail "ANALYTICS_SERVICE_ENABLED=true والتوكنُ الداخليُّ بطولِ ${#atok} في الخلفية — كلُّ /api/analytics/service/* سيردُّ 503؛ ولّدْ في .env سطراً ANALYTICS_INTERNAL_TOKEN=<مخرجُ أمرِ openssl rand -hex 32> ثم أعدْ إقلاعَ الخلفية"
    else
      ok "ANALYTICS_SERVICE_ENABLED=true والتوكنُ بطولِ ${#atok} محرفاً"
    fi
    if docker ps --format '{{.Names}}' 2>/dev/null | grep -qx isp_analytics; then
      ast="$(docker inspect -f '{{.State.Health.Status}}' isp_analytics 2>/dev/null)"
      if [ "$ast" = "healthy" ]; then
        ok "حاويةُ isp_analytics عاملةٌ وفتحةُ حياتِها خضراءُ (بلا منفذٍ على المضيف)"
      else
        warn "حاويةُ isp_analytics حالتُها '${ast:-لا تُقرأ}' — راقِبْ سجلَها: docker logs --tail 40 isp_analytics"
      fi
    else
      warn "البابُ مفتوحٌ ولا حاويةَ باسمِ isp_analytics — الجسرُ يردُّ 502: docker compose build analytics ثم docker compose --profile analytics up -d analytics"
    fi
    auser="$(env_get "$ENV_FILE" ANALYTICS_DB_USER)"; auser="${auser:-analytics_ro}"
    case "$auser" in
      *[^A-Za-z0-9_]*) warn "اسمُ مستخدمِ التحليلات '$auser' غيرُ صالحٍ للسؤالِ عنه" ;;
      "") : ;;
      *)
        apw="$(env_get "$ENV_FILE" ANALYTICS_DB_PASSWORD)"
        acnt="$(printf "SELECT COUNT(*) FROM mysql.user WHERE user='%s';" "$auser" \
                | docker compose exec -T mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B' 2>/dev/null | tr -dc '0-9')"
        if [ -z "$acnt" ]; then
          warn "لم يُقرأَ وجودُ '$auser' من mysql.user — تحققُ يدوياً: docker compose exec mysql mysql -N -e \"SELECT user FROM mysql.user\""
        elif [ "$acnt" = "0" ]; then
          if [ -z "$apw" ]; then
            warn "'$auser' غيرُ موجودٍ وANALYTICS_DB_PASSWORD فارغٌ في .env: بلا كلمةِ مرورٍ يتخطّى 02-analytics-user.sh العملَ فتصلُ الطبقةُ بغيرِ صلاحياتِها أو تفشل — ضعِ الكلمةَ ثم docker compose exec -T mysql sh /docker-entrypoint-initdb.d/02-analytics-user.sh"
          else
            warn "البابُ مفتوحٌ و'$auser' غيرُ موجودٍ في mysql.user — اكتبْ في .env ANALYTICS_DB_PASSWORD=… وأنشِئْهُ بـ docker compose exec -T mysql sh /docker-entrypoint-initdb.d/02-analytics-user.sh (SELECT على قاعدةِ التطبيقِ وحدَها)"
          fi
        else
          ok "مستخدمُ التحليلات '$auser' موجود"
        fi
        ;;
    esac
    ;;
  false|FALSE|"")
    info "ANALYTICS_SERVICE_ENABLED=${ana:-false} — لا رسومَ من الطبقةِ المصاحبةِ ونقاطُ /api/analytics/service/* تردُّ 503 باسمِ الباب (هذا مقصودٌ لا عطل)"
    ;;
  *)
    fail "ANALYTICS_SERVICE_ENABLED='$ana' ليست true ولا false — الافتراضيُّ في compose false، والقيمةُ الحاليةُ تُقرأُ كما كُتبت"
    ;;
esac

# ============================================================================
# 11) بوابةُ الدخولِ نفسِها، ودورانُ سجلٍّ بطيءٍ مُثبَّتٍ فعلاً
# ============================================================================
# القسمانِ هنا وليدا قياسٍ لا تنظيرٍ (2026-12-20):
#
# أ) apt upgrade على أوبونتوِ 24.04 بترَ /etc/ssh/sshd_config إلى صفرِ بايتٍ، فزالت
#    عِبارةُ Include ومعه توقّفُ sshd عن قراءةِ أيِّ ملفٍ في sshd_config.d/. صارَ
#    المنفذُ 2222 غائباً وتُركتِ التصلُّباتُ (PasswordAuthentication، MaxAuthTries)
#    بلا أثرٍ — والمفارقةُ أنَّ sshd -t كانَ يردُّ «سليم»، لأنَّه يفحصُ ما قرأَ لا ما
#    كانَ ينبغي أن يقرأ. لا يُصلَحُ هذا من داخلِ الحاويةِ ولا من الشبكةِ بعدَ أن تُغلقَ
#    البابَ؛ يبقى كونسولُ VNC عندَ المستضيفِ. لذا السؤالُ هنا قبلَ أن يُقلَع شيءٌ.
#
# ب) ملفُّ دورانٍ في المستودعِ ليس ملفّاً في /etc/logrotate.d/ على المضيفِ. بطءُ
#    الاستعلاماتِ يُكتَّبُ فِي ملفٍ داخلَ حجمِ mysql لا فِي stdout، فسقَفُ سجلاتِ دوكرِ (20m×3)
#    لا يمسُّهُ، وبلا دورانِ يأكلُ القرصَ كما أكلَهُ binlog من قبلُ (3.93G من 4.6G).
#    والنسخةُ المثبَّتةُ قد تكونُ محمولةً على CRLF من أرشيفِ نشرٍ قديم، فيردُّ
#    logrotate «lines must begin with a keyword» ويظلُّ السجلُّ بلا دورانٍ بصمتٍ.
head2 "11) SSH وسجلُّ الاستعلاماتِ البطيئةِ"

SSHD_MAIN=/etc/ssh/sshd_config
if [ -r "$SSHD_MAIN" ]; then
  if [ ! -s "$SSHD_MAIN" ]; then
    fail "$SSHD_MAIN فارغٌ (صفرُ بايت) — لا Include فلا شيءَ من sshd_config.d/ يُقرأ: المنفذُ 2222 والتصلُّباتُ كلها مطبوعةٌ لا مطبَّقة. راجعْ docs/runbooks/ssh-access.md قبلَ أيِّ إعادةِ تشغيلٍ للخدمةِ"
  elif grep -qiE '^[[:space:]]*Include[[:space:]]+/etc/ssh/sshd_config\.d/' "$SSHD_MAIN"; then
    ok "$SSHD_MAIN فيه Include لـ sshd_config.d/ — القطعُ المعلَّمةُ هنالكَ مقروءةٌ فعلاً"
  else
    fail "$SSHD_MAIN لا يحملُ سطرَ Include لـ /etc/ssh/sshd_config.d/ — كلُّ ملفٍ في ذلكَ الدليلِ حبرٌ على ورقٍ (sshd لا يقرؤُهُ ضمناً). أضِف: Include /etc/ssh/sshd_config.d/*.conf ثم systemctl reload ssh (reload لا restart: restartٌ يقطعُ جلستَك)"
  fi
  # هل القطعةُ الخاصةُ بهذا النشرِ موجودةٌ وما الذي يقرؤُهُ sshd فعلاً؟
  if [ -d /etc/ssh/sshd_config.d ]; then
    if [ -n "$(ls /etc/ssh/sshd_config.d/*shamstc* 2>/dev/null)" ]; then
      ok "قطعةُ sshd_config.d الخاصةُ بالنشرِ موجودة ($(ls /etc/ssh/sshd_config.d/*shamstc* 2>/dev/null | wc -l) ملفّاً)"
    else
      warn "لا قطعةَ shamstc في sshd_config.d/ — المنافذُ والتصلُّباتُ على إعدادِ التوزيعةِ وحدَهُ"
    fi
    LIVE_PORTS="$(sshd -T 2>/dev/null | awk 'tolower($1)=="port"{printf "%s ", $2}')"
    if [ -n "$LIVE_PORTS" ]; then
      case " $LIVE_PORTS" in
        *" 2222 "*) ok "sshd يسمعُ فعلاً على: $LIVE_PORTS (2222 حيّ)" ;;
        *) fail "sshd -T يردُّ المنافذَ [$LIVE_PORTS] بلا 2222 — القطعةُ إمّا غيرُ مقروءةٍ لإلغاءِ Include أو مُتخطَّاةٌ بقطعةٍ أسبقِ ترتيباً (الأرقامُ الصغيرةُ تُقرأُ أخيراً)" ;;
      esac
      LIVE_PW="$(sshd -T 2>/dev/null | awk 'tolower($1)=="passwordauthentication"{print $2; exit}')"
      case "${LIVE_PW:-}" in
        no) ok "الدخولُ بكلمةِ المرورِ مغلقٌ في التكوينِ الحيِّ (passwordauthentication no)" ;;
        "") warn "لم تُقرأْ passwordauthentication من sshd -T — راجعْه يدوياً: sshd -T | grep -i passwordauthentication" ;;
        *) fail "passwordauthentication=$LIVE_PW في التكوينِ الحيّ — التصلُّبُ مكتوبٌ في sshd_config.d ولا يعمل" ;;
      esac
    else
      warn "sshd -T لم يُرجِعْ شيئاً (يحتاجُ صلاحياتٍ عليا) — لا يمكنَ إثباتُ المنافذِ الحيّةِ من هنا"
    fi
  fi
else
  info "لا $SSHD_MAIN هنا — طبيعيٌّ إن أُجريَ الفحصُ من خارجِ المضيفِ (الفحصُ يُقرأُ على السيرفرِ نفسه)"
fi

LR=/etc/logrotate.d/shamstc-mysql
if [ -f "$LR" ]; then
  if file -N "$LR" 2>/dev/null | grep -q 'with CRLF'; then
    fail "$LR بنهاياتِ CRLF — logrotate يردُّ «lines must begin with a keyword» ويبقى slow.log بلا دوران. أعدِ التنصيبَ من الشجرةِ بعدَ 61d4e9a: install -m 0644 infra/logrotate/shamstc-mysql $LR"
  elif logrotate -d "$LR" >/dev/null 2>&1; then
    LR_SEEN="$(logrotate -d -v "$LR" 2>&1 | grep -c 'log needs rotating\|considering\|rotating pattern' )"
    ok "$LR مقروءٌ وصيغةً صحيحةً ($(printf '%s' "${LR_SEEN:-0}") سطرَ تحليلٍ)"
    if [ -n "$(logrotate -d -v "$LR" 2>&1 | grep -i 'Handling 0 logs')" ]; then
      warn "$LR صحيحٌ لكنه لا يجدُ ملفّاً الآن — طبيعيٌّ إن لم يكنْ بطيءُ الاستعلاماتِ كتبَ شيئاً بعدَ آخرِ إقلاع؛ تحققَ: ls -l /var/lib/docker/volumes/*_mysql_data/_data/slow.log"
    fi
  else
    fail "$LR مرفوضٌ نحوياً — راجع-هِ:  logrotate -d $LR"
  fi
else
  fail "لا $LR على المضيفِ — slow.log ينمو بلا سقفٍ على قرصٍ محدود. ثبّتْه: install -m 0644 infra/logrotate/shamstc-mysql $LR (الدليلُ في المستودعِ لا يُثبّتُ نفسَهُ: /etc/logrotate.d ملكُ المضيفِ لا compose)"
fi

# ============================================================================
head2 "12) بابُ الإعلامِ عن ثغرةٍ (/.well-known/security.txt)"
# ============================================================================
# حواجزُ نصِّ الملفِ نفسِهِ في SecurityTxtGuardTests؛ هنا يُجابُ عن السؤالِ الذي لا
# يُجابُ عنه بلا شبكةٍ: إن كانَ بابُ الاتصالِ على نطاقِ المنصّةِ فهل يصلُ إليهِ بريدٌ
# فعلاً؟ تحذيرٌ لا حاجزُ — المنعُ يكونُ عندَ بناءِ الواجهةِ لا قبلَ الإقلاعِ.
SEC_FILE=frontend/public/.well-known/security.txt
if [ ! -f "$SEC_FILE" ]; then
  warn "لا $SEC_FILE في الشجرةِ — الواجهةُ تُخدَّمُ بلا ملفٍ، والباحثُ الخارجيُّ يسألُ عن بابِ الإعلامِ فلا يجدُ شيئاً"
else
  sec_contact="$(grep -iE '^[[:space:]]*Contact:' "$SEC_FILE" | head -1 | sed -E 's/^[^:]*:[[:space:]]*//')"
  sec_domain="$(grep -iE '^[[:space:]]*Canonical:' "$SEC_FILE" | head -1 | sed -E 's|^[^:]*:[[:space:]]*https?://||; s|[:/].*$||')"
  if [ -z "$sec_contact" ]; then
    warn "$SEC_FILE بلا سطرِ Contact: — الحارسُ في الاختباراتِ يرفضُ، فالواجهةُ لن تُنشرَ حتى يُضافَ"
  elif [ -n "$sec_domain" ] && printf '%s' "$sec_contact" | grep -qi "@${sec_domain}\$"; then
    # بريدٌ على نطاقِ المنصّةِ من غيرِ MX بابٌ أصمُّ، والبابُ الأصمُّ يُعلِّمُ الباحثَ أن
    # ينشرَ ثغرتَهُ علناً بدلَ أن يرسلَها.
    if command -v dig >/dev/null 2>&1; then
      if [ -n "$(dig +short MX "$sec_domain" 2>/dev/null)" ]; then
        ok "Contact على $sec_domain و MX موجودٌ — بقِيَ وجودُ الصندوقِ نفسِهِ: راسلْهُ من بريدٍ خارجيٍّ"
      else
        warn "Contact على $sec_domain لكن لا سجلَّ MX لها الآن — صندوقٌ لا يصلُ إليهِ أحدٌ؛ أنشئِ MX والصندوقَ أو استبدلِ العنوانَ ببريدٍ خارجيٍّ قبلَ بناءِ الواجهةِ (§12 SECURITY.md)"
      fi
    else
      warn "لا dig على المضيفِ فلم تُتحقَّقْ MX لـ$sec_domain مع أنَّ Contact عليها — تحقَّقْ يدويّاً قبلَ بناءِ الواجهةِ"
    fi
  else
    info "Contact خارجَ نطاقِ المنصّةِ ($sec_contact) — لا فحصَ MX لازمٍ؛ المطلوبُ فلترةُ سبامٍ و2FA على الصندوقِ لأنَّ العنوانَ منشورٌ علناً"
  fi
fi

# ============================================================================
printf '\n'
if [ "$FAILS" -gt 0 ]; then
  printf '\033[31m✗ %s حاجز و %s تحذير — لا تُقلاع قبل إصلاح الحواجز (فشل الإقلاع نفسه أو كسر صامت بعد نصف ساعة).\033[0m\n' "$FAILS" "$WARNS"
  exit 1
fi
printf '\033[32m✓ لا حواجز.%s\033[0m  التالي: docker compose up -d --build  ثم §3 في DEPLOY-AR.md\n' "$( [ "$WARNS" -gt 0 ] && printf ' (%s تحذير اقرأه)' "$WARNS" )"
