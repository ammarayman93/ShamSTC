#!/bin/sh
# ============================================================================
# مستخدم MySQL للقراءة فقط من أجل خدمة التحليلات المصاحبة (#122).
#
# لماذا: حاويةُ التحليلات ترسم المنحنيات، فلا تحتاج أن تكتب في أي مكان. ومنحُها
# root — وهو ما يفعله الافتراضي حين لا يُنشأ هذا المستخدم — يجعل خطأً واحداً في
# استعلامٍ قادراً على مسحِ قاعدةٍ حيّة، ويجعل تسريبَ حاويةٍ داخليةٍ تسريباً لكل شيء.
# الصلاحيةُ هنا SELECT على قاعدة التطبيق فقط: لا DDL، لا GRANT OPTION، لا DML،
# ولا قاعدة RADIUS منفصلة إن وُجدت.
#
# الحصنُ ليس هذه الصلاحية وحدها: الجلسةُ تُفرض READ ONLY في كود الخدمة نفسها،
# وكلُّ نصِّ استعلامٍ يمرّ بحارسٍ يرفض الحروف الزائدة. هذه الطبقة الثالثة.
#
# يعمل تلقائياً عند أول تهيئة لحجم mysql فقط (docker-entrypoint-initdb.d).
# على قاعدة موجودة أصلاً نفّذه داخل الحاوية يدوياً:
#   docker compose exec -T mysql sh /docker-entrypoint-initdb.d/02-analytics-user.sh
#   docker compose --profile analytics up -d analytics
#
# بلا ANALYTICS_DB_PASSWORD مضبوطٍ في .env السكربتُ يتجاوز العمل بصمتٍ مسموع:
# الخدمةُ عندئذٍ إما تشتغل بغير هذا المستخدم أو تفشل في الاتصال، والحالتان تظهران
# في /health الخاص بها.
# ============================================================================
set -eu

: "${MYSQL_ROOT_PASSWORD:?MYSQL_ROOT_PASSWORD غير مضبوط (يُمرَّره compose من DB_ROOT_PASSWORD)}"

ANALYTICS_DB_USER="${MYSQL_ANALYTICS_USER:-analytics_ro}"
ANALYTICS_DB_NAME="${MYSQL_ANALYTICS_DB:-isp_system}"
ANALYTICS_DB_PASSWORD="${MYSQL_ANALYTICS_PASSWORD:-}"

if [ -z "$ANALYTICS_DB_PASSWORD" ]; then
    echo "[init] ANALYTICS_DB_PASSWORD فارغ — لم يُنشأ مستخدمُ التحليلات."
    echo "[init] ضع ANALYTICS_DB_PASSWORD في .env ثم أعد تشغيل حاوية mysql (أو نفّذ هذا الملف بعدها)."
    exit 0
fi

# تهريب الفاصلة العلوية داخل النص الحرفي: MySQL يقبل '' بدل escape العكسي.
PW_SQL=$(printf '%s' "$ANALYTICS_DB_PASSWORD" | sed "s/'/''/g")
DB_SQL=$(printf '%s' "$ANALYTICS_DB_NAME" | sed 's/[^A-Za-z0-9_$]/_/g')
USR_SQL=$(printf '%s' "$ANALYTICS_DB_USER" | sed 's/[^A-Za-z0-9_$]/_/g')

mysql --protocol=socket -uroot -p"$MYSQL_ROOT_PASSWORD" <<SQL
CREATE USER IF NOT EXISTS '${USR_SQL}'@'%' IDENTIFIED BY '${PW_SQL}';
ALTER USER '${USR_SQL}'@'%' IDENTIFIED BY '${PW_SQL}';
REVOKE ALL PRIVILEGES, GRANT OPTION FROM '${USR_SQL}'@'%';
GRANT SELECT ON \`${DB_SQL}\`.* TO '${USR_SQL}'@'%';
FLUSH PRIVILEGES;
SQL

echo "[init] مستخدمُ التحليلات '${USR_SQL}' جاهز على قاعدة '${DB_SQL}' (SELECT فقط)."
echo "[init] التحقق (يجب أن يُرفض كلُّ كتابةٍ بخطأ 1142):"
echo "       mysql -u${USR_SQL} -p'...' ${DB_SQL} -e 'UPDATE UsageDaily SET BytesIn=0'"
