#!/bin/sh
# ============================================================================
# مستخدم MySQL خاص بـ FreeRADIUS بدل root (#104).
#
# لماذا: حاوية RADIUS هي الحاوية الوحيدة التي تسمع على شبكة الراوترات. وهي اليوم
# تحمل root الكامل — فأي اختراق لها يسقط القاعدة كلها (DROP + صلاحيات + مستخدمون).
# ما يُمنح هنا DML على قاعدة واحدة فقط: لا DDL، لا GRANT OPTION، لا قواعد أخرى.
# ما لا يمنحه: قراءة بقية جداول تلك القاعدة ما زالت ممكنة (اسم القاعدة واحد عند
# التطبيق وRADIUS)؛ تضييقها لجدول-جدول مذكور أدناه بعد أن تُنشأ الجداول.
#
# يعمل تلقائياً عند أول تهيئة لحجم mysql فقط (docker-entrypoint-initdb.d).
# على قاعدة موجودة أصلاً نفّذه داخل الحاوية يدوياً:
#   docker compose exec -T mysql sh /docker-entrypoint-initdb.d/01-radius-user.sh
#   docker compose restart radius
# ============================================================================
set -eu

: "${MYSQL_ROOT_PASSWORD:?MYSQL_ROOT_PASSWORD غير مضبوط (يُمرَّره compose من DB_ROOT_PASSWORD)}"
: "${MYSQL_RADIUS_PASSWORD:?MYSQL_RADIUS_PASSWORD غير مضبوط — ضع RADIUS_DB_PASSWORD في .env}"

RADIUS_DB_USER="${MYSQL_RADIUS_USER:-radius_user}"
RADIUS_DB_NAME="${MYSQL_RADIUS_DB:-isp_system}"

# تهريب الفاصلة العلوية داخل النص الحرفي: MySQL يقبل '' بدل escape العكسي.
PW_SQL=$(printf '%s' "$MYSQL_RADIUS_PASSWORD" | sed "s/'/''/g")
DB_SQL=$(printf '%s' "$RADIUS_DB_NAME" | sed 's/[^A-Za-z0-9_$]/_/g')
USR_SQL=$(printf '%s' "$RADIUS_DB_USER" | sed 's/[^A-Za-z0-9_$]/_/g')

mysql --protocol=socket -uroot -p"$MYSQL_ROOT_PASSWORD" <<SQL
CREATE USER IF NOT EXISTS '${USR_SQL}'@'%' IDENTIFIED BY '${PW_SQL}';
ALTER USER '${USR_SQL}'@'%' IDENTIFIED BY '${PW_SQL}';
GRANT SELECT, INSERT, UPDATE, DELETE ON \`${DB_SQL}\`.* TO '${USR_SQL}'@'%';
FLUSH PRIVILEGES;
SQL

echo "[init] RADIUS MySQL user '${USR_SQL}' جاهز على قاعدة '${DB_SQL}' (DML فقط، بلا DDL)."
echo "[init] لتضييقها جدولاً جدولاً بعد إنشاء مخطط RADIUS:"
echo "       GRANT SELECT,INSERT,UPDATE,DELETE ON ${DB_SQL}.radcheck TO '${USR_SQL}'@'%';  -- ومثلها radreply/radgroupcheck/radgroupreply/radusergroup/radpostauth/radacct"
