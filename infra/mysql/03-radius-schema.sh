#!/bin/sh
# ============================================================================
# مخطط RADIUS (radcheck/radreply/radusergroup/radacct/radpostauth/nas) عند أول
# تهيئةٍ لحجم mysql.
#
# لماذا: radius/database/radius_schema.sql كان يُنسخ إلى صورة الراديوس ولا يقرأه
# أحد — فتنشأ قاعدةٌ جديدةٌ بلا جداول RADIUS، وتقلع الحاوية وتقول «Ready to
# process requests» وترفض كل حزمةٍ بصمت (لا سطر خطأ واحد). هذا الملف يجعل أول
# docker compose up -d ينتج قاعدةً تعمل فعلاً، بلا خطوةٍ يدويةٍ منسيّة.
#
# يعمل تلقائياً عند أول تهيئةٍ للحجم فقط. على قاعدةٍ موجودةٍ نفّذه يدوياً:
#   docker compose exec -T mysql sh -c 'sh /docker-entrypoint-initdb.d/03-radius-schema.sh'
# (حصرُ المسارِ بين علامتَي اقتباسٍ لازمٌ: تنفيذُهُ عارياً من Git Bash يُعيدُ ترجمةَ
#  المسارِ إلى C:/Program Files/Git/... فلا يجدُهُ داخل الحاوية.)
# الجداول كلها CREATE TABLE IF NOT EXISTS — فالتكرار لا يمسح صفّاً ولا يكسر عموداً.
# ============================================================================
set -eu

: "${MYSQL_ROOT_PASSWORD:?MYSQL_ROOT_PASSWORD غير مضبوط (يُمرَّره compose من DB_ROOT_PASSWORD)}"

RADIUS_DB_NAME="${MYSQL_RADIUS_DB:-${MYSQL_DATABASE:-isp_system}}"
SCHEMA_FILE="/docker-entrypoint-initdb.d-radius/radius_schema.sql"

if [ ! -f "$SCHEMA_FILE" ]; then
    echo "[init] لا يوجد $SCHEMA_FILE — تخطّي مخطط RADIUS (الرفع من جذر المستودع يجلبه)."
    exit 0
fi

# الملف الأصلي يبدأ بـ USE isp_system; صريحة: عند DB_NAME مختلف يُعاد توجيهها،
# وإلا قُرعَ الجداولُ على قاعدةٍ غير التي يقرأها التطبيق والراديوس.
if [ "$RADIUS_DB_NAME" = "isp_system" ]; then
    mysql --protocol=socket -uroot -p"$MYSQL_ROOT_PASSWORD" < "$SCHEMA_FILE"
else
    sed "s/^USE isp_system;/USE \`${RADIUS_DB_NAME}\`;/" "$SCHEMA_FILE" \
        | mysql --protocol=socket -uroot -p"$MYSQL_ROOT_PASSWORD"
fi

echo "[init] مخطط RADIUS جاهز على قاعدة '${RADIUS_DB_NAME}' (radcheck/radacct/nas ...)."
