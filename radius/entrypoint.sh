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
echo "[radius] $(radiusd -v 2>/dev/null || echo 'version unknown') — generating config"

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
    require_message_authenticator = no
    nas_type = other
}

EOF
    i=$((i + 1))
done
echo "[radius] allowed clients: ${RADIUS_ALLOWED_CLIENTS}"

chmod 640 "$CONFDIR/clients.conf" "$CONFDIR/mods-available/sql" 2>/dev/null || true

# ---------------------------------------------------------------------------
# 3) تشغيل بدون وضع debug (-X يكشف الحزم وكلمات السر في اللوجات)
# ---------------------------------------------------------------------------
if [ "${RADIUS_DEBUG:-no}" = "yes" ]; then
    exec freeradius -f -X
fi
exec freeradius -f
