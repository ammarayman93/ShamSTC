#!/usr/bin/env bash
# ============================================================================
# تدويرُ الأسرارِ التي صارتْ معروفةً من تاريخ git (#255).
#
# الاستخدام على السيرفر، من جذر المستودع:
#   bash Scripts/rotate-secrets.sh                      # جفافٌ: ماذا وأين، بلا لمسِ شيءٍ
#   bash Scripts/rotate-secrets.sh --apply              # تدويرُ كلِّ ما يُولَّدُ هنا
#   bash Scripts/rotate-secrets.sh --apply --only JWT_KEY,DB_PASSWORD
#
# ثلاثُ قواعدَ لا تُكسرُ في هذا الملف:
#   ١) لا قيمةَ تُطبعُ إطلاقاً — الطولُ والاسمُ وموضعُ القراءةِ فقط.
#   ٢) كلمةُ مرورِ MySQL تُبدَّلُ بـ ALTER USER داخلَ القاعدةِ الحيّةِ قبلَ .env،
#      لأنَّ MYSQL_ROOT_PASSWORD لا يُطبَّقُ إلا عندَ أوَّلِ تهيئةٍ للحجمِ؛ لو عُكِسَ
#      الترتيبُ بقيتِ القاعدةُ على السرِّ القديمِ وفشلَ فحصُ الصحةِ وتُظلمُ الحاويةُ
#      unhealthy مع أنَّ التغييرَ «ناجحٌ».
#   ٣) السرُّ المشتركُ مع الراوترِ لا يكتملُ بدونِ يدٍ في Winbox، والراوترُ هو مَن
#      يبادرُ بالسرِّ الجديدِ وإلا انقطعتْ مصادقةُ PPPoE لكلِّ جلسةٍ تعيدُ الاتصالَ
#      في تلكَ الدقيقةِ — فلا تُفعَّلْ في ساعةِ ذروةٍ.
#   ٤) جذرُ MySQL آخَرُ من يُمسُّ، ويُعادُ خَلقُ isp_mysql في نفسِ الخطوةِ: فحصُ
#      صحتِها مبنِيٌّ من .env عندَ الخَلقِ (docker-compose.yml:89)، فتدويرُ الجذرِ
#      بلا خَلقٍ يحوّلُها unhealthy خلالَ دقيقتينَ ويمنعُ كلَّ up -d بعدَهُ.
#
# القيمةُ الجديدةُ تسري في الحاوياتِ بإعادةِ الخَلقِ لا بإعادةِ التشغيلِ:
# docker compose restart radius لا يقرأُ .env من جديد.
# ============================================================================
set -eu
cd "$(dirname "$0")/.."

APPLY=false
ONLY=""
while [ $# -gt 0 ]; do
    case "$1" in
        --apply) APPLY=true ;;
        --only)  ONLY="${2:-}"; shift ;;
        -h|--help) sed -n '2,24p' "$0"; exit 0 ;;
        *) echo "⛔ وسيطٌ مجهول: $1"; exit 2 ;;
    esac
    shift
done

[ -f .env ] || { echo "⛔ لا .env هنا — لستَ في جذرِ المستودعِ على السيرفر؟"; exit 1; }
command -v openssl >/dev/null || { echo "⛔ openssl مطلوبٌ لتوليدِ البدائلِ."; exit 1; }
command -v docker  >/dev/null || { echo "⛔ docker مفقودٌ."; exit 1; }

# كلُّ سرٍّ: الاسمُ في .env | أينَ يُقرأُ | هل يُولَّدُ هنا أم يحتاجُ يدَك
map() {
    printf '%-26s %-34s %s\n' "$1" "$2" "$3"
}

ROTATABLE="DB_PASSWORD DB_ROOT_PASSWORD REDIS_PASSWORD RADIUS_DB_PASSWORD ANALYTICS_DB_PASSWORD JWT_KEY RADIUS_SHARED_SECRET"
MANUAL="MIKROTIK_PASS BACKUP_ENCRYPTION_PASSPHRASE"

wants() {
    [ -z "$ONLY" ] && return 0
    case ",${ONLY}," in *",$1,"*) return 0 ;; *) return 1 ;; esac
}

echo "=== ما سيُبدَّلُ وأينَ يسري ==="
wants DB_PASSWORD            && map DB_PASSWORD            "ConnectionStrings__DefaultConnection + RadiusConnection" "يُولَّد"
wants DB_ROOT_PASSWORD       && map DB_ROOT_PASSWORD       "حاويةُ mysql + فحصُ الصحةِ" "يُولَّد"
wants REDIS_PASSWORD         && map REDIS_PASSWORD         "حاويةُ redis + فحصُ الصحةِ" "يُولَّد"
wants RADIUS_DB_PASSWORD     && map RADIUS_DB_PASSWORD     "radius_user داخلَ FreeRADIUS (rlm_sql)" "يُولَّد"
wants ANALYTICS_DB_PASSWORD  && map ANALYTICS_DB_PASSWORD  "analytics_ro للجسرِ التحليليِّ" "يُولَّد"
wants JWT_KEY                && map JWT_KEY                "Jwt__Key — يُسقطُ كلَّ الجلساتِ الحيّةِ" "يُولَّد"
wants RADIUS_SHARED_SECRET   && map RADIUS_SHARED_SECRET   "RADIUS_SHARED_SECRET + RadiusServer__Secret" "يُولَّد + الراوتر يدوياً"
map MIKROTIK_PASS            "MikroTik__Pass — سرُّ الراوترِ نفسِه" "لا يُولَّدُ هنا: غيّره في الراوترِ أولاً"
map BACKUP_ENCRYPTION_PASSPHRASE "النسخُ المشفَّرُ — لا تُستعادُ بلا كلمةٍ" "لا يُولَّدُ هنا: أضعتَها تُرمى النسخُ"
echo
echo "ملاحظةٌ عن السبعةِ التي في التاريخِ: RadiusServer:Secret ليسَ سرّاً ثامناً،"
echo "فهو في docker-compose.yml نسخةٌ من RADIUS_SHARED_SECRET. والتدويرُ وحدَهُ"
echo "يمحوُ قيمتَها؛ إعادةُ كتابةِ التاريخِ مع force push إلى main لا تفعلُ شيئاً"
echo "للقارئِ الذي أخذَ النسخةَ أصلاً."
echo

if [ "$APPLY" != true ]; then
    echo "جفافٌ فقط. للتنفيذِ: bash Scripts/rotate-secrets.sh --apply"
    exit 0
fi

# ---------------------------------------------------------------------------
# ١) نسخةُ أمانٍ من .env بصلاحياتٍ مقيَّدةٍ
# ---------------------------------------------------------------------------
STAMP=$(date +%Y%m%d_%H%M%S)
BAK=".env.bak_${STAMP}"
cp .env "$BAK"
chmod 600 .env "$BAK"
echo "نسخةُ .env محفوظةٌ في $BAK (600)."

gen() { openssl rand -hex 24; }                     # ٤٨ حرفاً: أقلُّ من سقفِ nas.secret (٦٠)
put() { sed -i "s|^$1=.*|$1=$2|" .env; }
get() { grep -m1 "^$1=" .env | cut -d= -f2-; }

# تنفيذُ SQLٍ داخلَ حاويةِ mysql: السرُّ يسري عبرَ أنبوبٍ لا عبرَ سطرِ الأوامرِ،
# فلا يظهرُ في ps ولا يلامسُ قرصاً — والملفُ المؤقتُ داخلَ tmpfs الحاويةِ.
sql_run() {
    local user="$1" pw="$2" sql="$3"
    printf '%s\n%s\n' "$pw" "$sql" | docker compose exec -T mysql sh -c "
        read -r pw
        cat > /run/rotate.sql
        chmod 600 /run/rotate.sql
        MYSQL_PWD=\"\$pw\" mysql -u${user} < /run/rotate.sql
        rc=\$?
        rm -f /run/rotate.sql
        exit \$rc
    "
}

OLD_ROOT=$(get DB_ROOT_PASSWORD)
DB_U=$(get DB_USER); DB_U=${DB_U:-isp_user}
RAD_U=$(get RADIUS_DB_USER); RAD_U=${RAD_U:-radius_user}
ANA_U=$(get ANALYTICS_DB_USER); ANA_U=${ANA_U:-analytics_ro}

# الجذرُ الذي يصلحُ للدخولِ الآنَ، لا الجذرُ الذي كانَ في .env عندَ القراءةِ:
# لو دُرَّوَ أوّلاً وبقيَ السكربتُ يستخدمُ القديمَ في ALTER USER التاليِ لتوقّفَ التدويرُ
# عندَ أوّلِ مستخدمٍ بعدَ الجذرِ بنتيجةِ «تحقّقٌ فاشلٌ» كاذبةٍ.
ROOT_PW_NOW="$OLD_ROOT"

# ---------------------------------------------------------------------------
# ٢) مستخدمو MySQL: ALTER USER أولاً، والتحقّقُ بالسرِّ الجديدِ ثانياً
# ---------------------------------------------------------------------------
alter_mysql() { # $1=مستخدم  $2=سرٌّ جديدٌ  $3=وصفٌ للمُخرَجِ
    local sql=""
    sql="ALTER USER '$1'@'%' IDENTIFIED BY '$2'; ALTER USER '$1'@'localhost' IDENTIFIED BY '$2'; FLUSH PRIVILEGES;"
    if sql_run root "$ROOT_PW_NOW" "$sql" 2>/dev/null; then
        echo "  ✓ $3"
    else
        # المضيفُ localhost قد لا يوجدُ لمستخدمٍ غيرِ root: عبارةٌ عبارةً، ولا نُبقي
        # مستخدماً بلا تغييرٍ لأنَّ مضيفاً واحداً غاب.
        local ok=0 fail=0
        for host in '%' 'localhost'; do
            if sql_run root "$ROOT_PW_NOW" "ALTER USER '$1'@'${host}' IDENTIFIED BY '$2';" 2>/dev/null; then ok=$((ok+1)); else fail=$((fail+1)); fi
        done
        [ "$ok" -gt 0 ] || { echo "⛔ $3: لم يتغيّرْ أيُّ مضيفٍ لـ'$1' — توقّفٌ قبلَ لمسِ .env."; exit 1; }
        echo "  ~ $3: نجحَ على $ok مضيفاً وفشلَ على $fail (مستخدمٌ غيرُ موجودٍ؟)"
    fi
    sql_run "$1" "$2" "SELECT 1;" >/dev/null 2>&1 \
        && echo "    تحقّقٌ: الدخولُ بـ'$1' بالسرِّ الجديدِ يعملُ" \
        || { echo "⛔ تحقّقٌ فاشلٌ لـ'$1' — توقّفٌ قبلَ لمسِ .env حتى لا تنكسرَ القاعدةُ بنصفِ تدويرٍ."; exit 1; }
    # لا تُترَكُ بصيغةِ [ ] &&: ردُّ الدالِ يكونُ 1 لكلِّ مستخدمٍ ليسَ جذراً، وset -eu
    # يقتلُ السكربتَ عندَ نداءِ alter_mysql نفسِهِ — أي بعدَ ALTER USER وقبلَ put،
    # فتبقى القاعدةُ على السرِّ الجديدِ و.env على القديمِ: نصفُ تدويرٍ أسوأُ من لا تدويرٍ.
    if [ "$1" = root ]; then ROOT_PW_NOW="$2"; fi
}

echo "=== قاعدةُ البياناتِ: المستخدمونَ لا الجذرُ ==="
# الجذرُ في مقطعٍ مستقلٍّ بعدَ إعادةِ الخَلقِ، لسببينِ: كلُّ ALTER USER لاحقٍ يحتاجُ
# جذراً لا يزالُ صالحاً، وفحصُ صحةِ isp_mysql يقرؤُ DB_ROOT_PASSWORD من إعدادِ الحاويةِ
# (docker-compose.yml:89) — فتدويرُهُ قبلَ إعادةِ الخَلقِ يتركُ isp_mysql unhealthy،
# وbackend لا يُخالُ لأنَّ شرطَ depends_on هو service_healthy (docker-compose.yml:198).
if wants DB_PASSWORD;        then NEW=$(gen); alter_mysql "$DB_U"      "$NEW" "DB_PASSWORD";        put DB_PASSWORD        "$NEW"; fi
if wants RADIUS_DB_PASSWORD; then NEW=$(gen); alter_mysql "$RAD_U"     "$NEW" "RADIUS_DB_PASSWORD"; put RADIUS_DB_PASSWORD "$NEW"; fi
if wants ANALYTICS_DB_PASSWORD; then NEW=$(gen); alter_mysql "$ANA_U"  "$NEW" "ANALYTICS_DB_PASSWORD"; put ANALYTICS_DB_PASSWORD "$NEW"; fi

# ---------------------------------------------------------------------------
# ٣) ما تبقى: البيئةُ وحدَها، والسرايا بعدَها
# ---------------------------------------------------------------------------
echo "=== البيئةُ ==="
if wants REDIS_PASSWORD;        then NEW=$(gen); put REDIS_PASSWORD        "$NEW"; echo "  ✓ REDIS_PASSWORD — العلبةُ تُعادُ بمفتاحٍ جديدٍ؛ لا سطرَ في الشيفرةِ يقرؤُ redis اليومَ (docker-compose.yml:201)"; fi
if wants JWT_KEY;               then NEW=$(gen); put JWT_KEY               "$NEW"; echo "  ✓ JWT_KEY — كلُّ توكنٍ صادرٍ يصبحُ مرفوضاً"; fi
if wants RADIUS_SHARED_SECRET;  then NEW=$(gen); put RADIUS_SHARED_SECRET  "$NEW"
    echo "  ✓ RADIUS_SHARED_SECRET (وRadiusServer__Secret تابِعٌ لهُ)"
    echo
    echo "  ⚑ خطوتُكَ في Winbox الآن، قبلَ إعادةِ خَلقِ radius — السرُّ لا يُطبعُ هنا:"
    echo "      /radius set address=<عنوانُ الراديوس كما في RADIUS_HOST> secret=<RADIUS_SHARED_SECRET>"
    echo "    خذِ القيمةَ من .env مباشرةً:  grep -m1 '^RADIUS_SHARED_SECRET=' .env | cut -d= -f2-"
    echo "    وراعِ أنَّ"
    echo "    read_clients=no في FreeRADIUS، فسِرُّ جدولِ nas زينةٌ — السرُّ الفعّالُ واحدٌ عامٌّ."
fi

chmod 600 .env

# ---------------------------------------------------------------------------
# ٤) إعادةُ الخَلقِ: redis ثمَّ المنصّةُ ثمَّ الراديوسُ (والقاعدةُ في المقطعِ التاليِ)
# ---------------------------------------------------------------------------
echo "=== إعادةُ الخَلقِ: redis ثمَّ backend ثمَّ radius ==="
# انتظارُ صحّةِ كلِّ خدمةٍ قبلَ التالِيَةِ: إعادةُ خَلقِ منصّةٍ وقاعدتُها في منتصفِ
# نهوضِها تُعطي إقلاعاً بلا قاعدةٍ، ويظهرُ لاحقاً كنتيجةِ /health سوداءَ.
wait_healthy() { # $1=اسمُ الحاويةِ  $2=ثوانٍ
    local i=0
    while [ "$i" -lt "$2" ]; do
        case "$(docker inspect -f '{{.State.Health.Status}}' "$1" 2>/dev/null || echo none)" in
            healthy) echo "  ✓ $1 healthy"; return 0 ;;
        esac
        sleep 3; i=$((i+3))
    done
    echo "  ~ $1 لم تُعلَنْ healthy خلالَ $2 ثوانٍ — راجعْ docker inspect $1"
    return 0
}

# --profile tls تُبقي isp_caddy داخلَ مجموعةِ الخدماتِ المُعرَّفةِ: بدُونِها يكونُ
# الخَلقُ المُقيَّدُ بخدمةٍ واحدةٍ مدعُوّاً لاعتبارِ الحاويةِ التي تُقدِّمُ HTTPS يتماً.
# الترتيبُ redis ← backend ← radius: المُقدِّمُ قبلَ المستخدِمِ، فbackend الجديدةُ
# تلقَى redis بسرِّها الجديدِ وmysql ما تزالُ healthy لأنَّ الجذرَ لم يُمسَّ بعدَ.
for svc in redis backend radius; do
    docker compose ps --services --filter status=running 2>/dev/null | grep -qx "$svc" || { echo "  – $svc لا يعملُ؛ تُترَكُ كما هي"; continue; }
    if [ "$svc" = radius ]; then
        # restart لا يقرأُ .env من جديدٍ: الخَلقُ وحدَهُ يُعيدُ توليدَ clients.conf.
        docker compose --profile tls up -d --force-recreate radius >/dev/null 2>&1 && echo "  ✓ radius أُعيدَ خَلقُها" || echo "  ~ radius لم تُعَدْ"
        continue
    fi
    docker compose --profile tls up -d "$svc" >/dev/null 2>&1 || { echo "⛔ فشلَ خَلقُ $svc — راجعْ docker compose ps"; exit 1; }
    echo "  ✓ $svc أُعيدَ خَلقُها"
    case "$svc" in
        redis)   wait_healthy isp_redis 60 ;;
        backend) wait_healthy isp_backend 120 ;;
    esac
done
docker compose ps --services --filter status=running 2>/dev/null | grep -qx analytics \
    && { docker compose up -d analytics >/dev/null 2>&1 && echo "  ✓ analytics أُعيدَ خَلقُها"; }

# ---------------------------------------------------------------------------
# ٥) الجذرُ آخراً: ALTER USER ثمَّ إعادةُ خَلقِ isp_mysql في الحالِ
# ---------------------------------------------------------------------------
# إعادةُ الخَلقِ ليستْ تجميلياً: فحصُ الصحةِ مبنِيٌّ في إعدادِ الحاويةِ لا في .env،
# فبلاها يصمتُ isp_mysql على unhealthy عشرَ محاولاتٍ ثمَ يمنَعُ كلَّ up -d لاحقٍ
# لأنَّ شرطَ service_healthy لم يعدْ متحقّقاً. الانقطاعُ هنا قصيرٌ (إعادةُ تشغيلِ
# mysqld فقط، بلا لمسِ الحجمِ) ويأتي بعدَ أنْ صارَ كلُّ مستخدِمٍ على سرِّه النهائيِّ.
if wants DB_ROOT_PASSWORD; then
    echo "=== جذرُ MySQL آخراً + إعادةُ خَلقِ الحاويةِ ==="
    NEW=$(gen); alter_mysql root "$NEW" "DB_ROOT_PASSWORD"; put DB_ROOT_PASSWORD "$NEW"
    docker compose --profile tls up -d --force-recreate mysql >/dev/null 2>&1 \
        || { echo "⛔ فشلَ خَلقُ mysql — الجذرُ تغيّرَ في القاعدةِ؛ أعدِ الخَلقَ يدوياً قبلَ أيِّ up -d آخرَ."; exit 1; }
    echo "  ✓ mysql أُعيدَ خَلقُها بفحصِ صحةٍ على السرِّ الجديدِ"
    wait_healthy isp_mysql 150
fi

echo
echo "=== الجردُ النهائيُّ (أطوالٌ ومواضعُ، لا قيمَ) ==="
for v in $ROTATABLE $MANUAL; do
    line=$(grep -m1 "^${v}=" .env 2>/dev/null || true)
    val=${line#*=}
    [ "$line" = "" ] && { printf '  %-32s غائبٌ عن .env\n' "$v"; continue; }
    [ -z "$val" ] && { printf '  %-32s فارغٌ\n' "$v"; continue; }
    printf '  %-32s len=%s  في .env (600)\n' "$v" "${#val}"
done

echo
echo "=== تحقّقٌ بعدَ التدويرِ ==="
echo "  docker compose ps"
echo "  curl -s -o /dev/null -w '%{http_code}\\n' http://127.0.0.1:8080/health   # أو https://نطاقك/health"
echo "  curl -s https://<نطاقك>/api/schema/status"
echo "وفي التطبيقِ: سجّلْ دخولاً جديداً (التوكنُ القديمُ مرفوضٌ حتماً)، ثمَّ افحصْ راوتراً"
echo "من شاشةِ المايكروتيك — إن رأيتَ فشلَ مصادقةٍ فالراوترُ ما زالَ على السرِّ القديمِ."
