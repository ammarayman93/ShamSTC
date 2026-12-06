#!/bin/sh
# ============================================================================
# FreeRADIUS entrypoint — يولّد ملفات الإعداد من متغيرات البيئة عند الإقلاع.
# السبب: كلمات السر يجب ألا تكون مكتوبة داخل صورة Docker أو داخل git.
# ============================================================================
set -eu

RADIUS_SQL_HOST="${RADIUS_SQL_HOST:-127.0.0.1}"
RADIUS_SQL_PORT="${RADIUS_SQL_PORT:-3309}"
RADIUS_SQL_USER="${RADIUS_SQL_USER:-root}"
RADIUS_SQL_DB="${RADIUS_SQL_DB:-isp_system}"
RADIUS_ALLOWED_CLIENTS="${RADIUS_ALLOWED_CLIENTS:-127.0.0.1}"
RADIUS_LISTEN_IP="${RADIUS_LISTEN_IP:-*}"

if [ -z "${RADIUS_SHARED_SECRET:-}" ]; then
    echo "FATAL: RADIUS_SHARED_SECRET is empty. Set it in .env" >&2
    exit 1
fi
if [ -z "${RADIUS_SQL_PASSWORD:-}" ]; then
    echo "FATAL: RADIUS_SQL_PASSWORD is empty. Set RADIUS_DB_PASSWORD in .env" >&2
    echo "       (المستخدم من infra/mysql/01-radius-user.sh — لا root)" >&2
    exit 1
fi

CONFDIR=/etc/freeradius
echo "[radius] $(freeradius -v 2>/dev/null | head -n1 || echo 'version unknown') — generating config"

# ---------------------------------------------------------------------------
# 0) توقيعُ الحزم (Message-Authenticator) — البابُ كان مسمّراً في الصورة
# ---------------------------------------------------------------------------
# الافتراضي "no" هو سلوكُ اليوم حرفيّاً: الميكروتيكُ القديمُ لا يرسلُ التوقيعَ في
# Access-Request، فرفعتُها إلى yes بلا تأكيدٍ من راوترٍ حيّ = لا يدخل أحد.
# معها تُرفضُ كلُّ حزمةٍ غيرِ موقّعة (ما يُزيل تحذير BlastRADIUS من السجل).
RADIUS_REQUIRE_MA="${RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR:-no}"
case "$RADIUS_REQUIRE_MA" in
    yes|no) : ;;
    *)
        echo "FATAL: RADIUS_REQUIRE_MESSAGE_AUTHENTICATOR='$RADIUS_REQUIRE_MA' — القيمتان المقبولتان yes و no وحدهما." >&2
        exit 1
        ;;
esac
if [ "$RADIUS_REQUIRE_MA" = "yes" ] && [ -f "$CONFDIR/radiusd.conf" ]; then
    # الصورةُ تُثبّتُ no في radiusd.conf وفي clients.conf المولّدِ أدناه؛ هنا
    # يُقلَبُ-globalُ الملفِ الأساسي إلى القيمةِ نفسِها، فلا يختلف المصدران.
    sed -i "s/^[[:space:]]*require_message_authenticator[[:space:]]*=[[:space:]]*no[[:space:]]*$/\trequire_message_authenticator = yes/" "$CONFDIR/radiusd.conf"
    echo "[radius] require_message_authenticator=yes: حزمةٌ بلا توقيعٍ تُرفض — راوترٌ لا يرسل Message-Authenticator لن يدخل"
else
    echo "[radius] require_message_authenticator=no: الحزمُ غيرُ الموقّعة مقبولة (تحذير BlastRADIUS يبقى في السجل)"
fi

# ---------------------------------------------------------------------------
# 1) mods-available/sql — اتصال MySQL بلا كلمة مرور مكتوبة في الملف
# ---------------------------------------------------------------------------
cat > "$CONFDIR/mods-available/sql" <<EOF
sql {
    dialect = "mysql"
    driver = "rlm_sql_mysql"

    server = "${RADIUS_SQL_HOST}"
    port = ${RADIUS_SQL_PORT}

    login = "${RADIUS_SQL_USER}"
    password = "${RADIUS_SQL_PASSWORD}"

    radius_db = "${RADIUS_SQL_DB}"

    acct_table1 = "radacct"
    acct_table2 = "radacct"
    postauth_table = "radpostauth"
    authcheck_table = "radcheck"
    authreply_table = "radreply"
    groupcheck_table = "radgroupcheck"
    groupreply_table = "radgroupreply"
    usergroup_table = "radusergroup"
    client_table = "nas"

    group_attribute = "SQL-Group"

    read_groups = yes
    read_profiles = yes
    read_clients = no
    delete_stale_sessions = yes

    sql_user_name = "%{User-Name}"

    \$INCLUDE \${modconfdir}/\${.:name}/main/\${dialect}/queries.conf

    pool {
        start = 4
        min = 2
        max = 32
        spare = 4
        uses = 0
        lifetime = 0
        idle_timeout = 60
        retry_delay = 5
        max_retries = 5
    }
}
EOF
ln -sf "$CONFDIR/mods-available/sql" "$CONFDIR/mods-enabled/sql"

# ---------------------------------------------------------------------------
# 2) clients.conf — فقط شبكات الإدارة المحددة. لا 0.0.0.0/0 أبداً.
# ---------------------------------------------------------------------------
: > "$CONFDIR/clients.conf"
i=1
for cidr in $RADIUS_ALLOWED_CLIENTS; do
    # CIDR بلا بادئة = مضيف مفرد؛ نتركه كما هو لأن FreeRADIUS يقبل الحالتين
    case "$cidr"
        in *:*) addr_key="ipv6addr" ;;
        *)      addr_key="ipaddr" ;;
    esac
    cat >> "$CONFDIR/clients.conf" <<EOF
client peer_${i} {
    ${addr_key} = ${cidr}
    secret = ${RADIUS_SHARED_SECRET}
    shortname = peer_${i}
    require_message_authenticator = ${RADIUS_REQUIRE_MA}
    nas_type = other
}

EOF
    i=$((i + 1))
done
echo "[radius] allowed clients: ${RADIUS_ALLOWED_CLIENTS}"

chmod 640 "$CONFDIR/clients.conf" "$CONFDIR/mods-available/sql" 2>/dev/null || true

# ---------------------------------------------------------------------------
# 3) radpostauth — لا تُخزّن كلمة المرور نصّاً (بديلٌ عن query الافتراضي)
# ---------------------------------------------------------------------------
# الافتراضيُ في FreeRADIUS يُدخل `%{User-Password}` في radpostauth.pass — أي
# كلمةُ مرورِ كلِّ مصادَقةٍ تظهرُ في الجدولِ نصّاً. نستبدلُها بقيمةٍ ثابتةٍ
# تحفظُ نوعَ المصادقةِ فقط (Accept/Reject) بلا كشفِ السرّ.
QUERIES_CONF="$CONFDIR/mods-config/sql/main/mysql/queries.conf"
if [ -f "$QUERIES_CONF" ]; then
    # استبدلُ قيمةَ pass من %{User-Password} إلى %{reply:Packet-Type}
    sed -i 's/%{%{User-Password}:-%{Chap-Password}}/%{reply:Packet-Type}/g' "$QUERIES_CONF"
    echo "[radius] radpostauth: كلمةُ المرورِ لا تُخزَّن (pass = reply packet type)"
fi

# ---------------------------------------------------------------------------
# 4) Acct-Interim-Interval — السيرفرُ هو من يطلب التحديثَ الدوريَ للمحاسبة
# ---------------------------------------------------------------------------
# راوتراتُنا تعملُ بـ radius-interim-update=received، أي أنها لا ترسلُ أيَّ
# تحديثٍ دورٍ ما لم يُرسَل إليها هذا الرقمُ في Access-Accept. بدونه يبقى سطرُ
# radacct بلا إغلاقٍ وبلا زمنٍ متجدّد، فتظهرُ الجلساتُ الحيّةُ في اللوحةِ
# جامدةً حتى تُنهى الجلسةُ نفسها. القيمةُ الافتراضيةُ 60 ثانيةً تطابقُ
# interim-update=60s الافتراضيَ في /ppp/aaa، فمصدرُ الحقيقةِ واحدٌ للبروتوكولين.
RADIUS_ACCT_INTERIM="${RADIUS_ACCT_INTERIM_INTERVAL:-60}"
case "$RADIUS_ACCT_INTERIM" in
    ''|*[!0-9]*)
        echo "FATAL: RADIUS_ACCT_INTERIM_INTERVAL='$RADIUS_ACCT_INTERIM' — رقمُ ثوانٍ صحيحٌ فقط." >&2
        exit 1
        ;;
esac
if [ "$RADIUS_ACCT_INTERIM" -lt 1 ]; then
    echo "FATAL: RADIUS_ACCT_INTERIM_INTERVAL=$RADIUS_ACCT_INTERIM — الصفرُ يُسكِتُ المحاسبةَ دورياً." >&2
    exit 1
fi

SITE_CONF="$CONFDIR/sites-enabled/default"
if [ -f "$SITE_CONF" ] && grep -q '^post-auth {' "$SITE_CONF"; then
    if grep -q 'shamstc-interim' "$SITE_CONF"; then
        # ملفٌّ محقونٌ سابقاً (حاويةٌ أُعيد استخدامها بلا بناءٍ جديد): نُحدّثُ الرقمَ وحده.
        sed -i "s/Acct-Interim-Interval = [0-9][0-9]*/Acct-Interim-Interval = ${RADIUS_ACCT_INTERIM}/" "$SITE_CONF"
        echo "[radius] Acct-Interim-Interval = ${RADIUS_ACCT_INTERIM}s (تحديثُ قيمةٍ موجودة)"
    else
        awk -v sec="$RADIUS_ACCT_INTERIM" '
            { print }
            /^post-auth \{/ && !done {
                print "\t# shamstc-interim: يطلبُ السيرفرُ تحديثَ محاسبةٍ كلَّ هذا العددِ من الثواني"
                print "\tif (reply:Packet-Type == Access-Accept) {"
                print "\t\tupdate reply {"
                print "\t\t\tAcct-Interim-Interval = " sec
                print "\t\t}"
                print "\t}"
                done = 1
            }' "$SITE_CONF" > "${SITE_CONF}.shamstc"
        # لا استبدالَ إلا بنصٍّ فيه الحقنةَ، وإلا بقيَ الملفُ الأصليُّ كما هو وفشلَ الإقلاعُ بصوتٍ عالٍ.
        grep -q 'shamstc-interim' "${SITE_CONF}.shamstc"
        mv "${SITE_CONF}.shamstc" "$SITE_CONF"
        echo "[radius] Acct-Interim-Interval = ${RADIUS_ACCT_INTERIM}s أُضيف إلى post-auth"
    fi
else
    echo "FATAL: لا سطرَ post-auth في $SITE_CONF — تعذّرت إضافةُ Acct-Interim-Interval." >&2
    exit 1
fi

# ---------------------------------------------------------------------------
# 5) تشغيل بدون وضع debug (-X يكشف الحزم وكلمات السر في اللوجات)
# ---------------------------------------------------------------------------
if [ "${RADIUS_DEBUG:-no}" = "yes" ]; then
    exec freeradius -f -X
fi
exec freeradius -f
