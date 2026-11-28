#!/usr/bin/env bash
# ============================================================================
# يولّد .env كاملة بأسرار عشوائية قوية بدل تعبئتها يدوياً (#104).
#
# الاستخدام على السيرفر، من جذر المستودع:
#   bash Scripts/new-env.sh
#
# يرفض المساس بملف .env موجود. القيم المتولّدة hex فقط، فلا كسر لـ sed ولا
# فواصل تنكسر في سلاسل الاتصال.
#
# يبقى عليه بعد التوليد (لا يُولَّد عنه):
#   MIKROTIK_USER / MIKROTIK_PASS  — سرّ الراوتر الحقيقي لا يُختَرع هنا.
#   CORS_ORIGIN_0                  — بعد أن يعرف اسم نطاقه.
#   BACKUP_ENCRYPTION_PASSPHRASE   — كلمة لا تُستعاد؛ إن أضاعها تُرمى النسخ.
# ============================================================================
set -eu
cd "$(dirname "$0")/.."

[ -f .env.example ] || { echo "⛔ .env.example غير موجود — لست في جذر المستودع؟"; exit 1; }
if [ -f .env ]; then
    echo "⛔ .env موجود أصلاً. لا أُبدّله (قد فيه أسراراً عاملة). انقله أولاً:"
    echo "   mv .env .env.$(date +%s)"
    exit 1
fi
command -v openssl >/dev/null || { echo "⛔ openssl مطلوب لتوليد الأسرار."; exit 1; }

cp .env.example .env
chmod 600 .env

# 24 بايت عشوائية بصيغة hex: لا علامات تُفسد sed أو سلاسل الاتصال.
gen() { openssl rand -hex 24; }
put() { sed -i "s|^$1=.*|$1=$2|" .env; }

put DB_PASSWORD            "$(gen)"
put DB_ROOT_PASSWORD       "$(gen)"
put REDIS_PASSWORD         "$(gen)"
put RADIUS_DB_PASSWORD     "$(gen)"
put JWT_KEY                "$(gen)"
# يجب أن يطابق secret في كل راوتر: ضعه في الراوترات أولاً أو أعد توليده بعد ذلك.
put RADIUS_SHARED_SECRET   "$(gen)"
# طبقةُ التحليلات المصاحبة (#122): الأسرارُ تُولَّد الآن لتُقرأ إن فُعّلت لاحقاً،
# وبابُها ANALYTICS_SERVICE_ENABLED يبقى false — سرٌّ موجودٌ أفضل من سرٍّ يُنسى.
put ANALYTICS_INTERNAL_TOKEN "$(gen)"
put ANALYTICS_DB_PASSWORD    "$(gen)"

echo "✅ .env جاهزة (8 أسرار عشوائية، الصلاحيات 600)."
echo
echo "باقٍ عليك يدوياً في .env:"
echo "  MIKROTIK_USER / MIKROTIK_PASS      سرّ الراوتر المركزي الفعلي"
echo "  CORS_ORIGIN_0                      https://نطاقك — فقط إن نادى المتصفح الـ API من أصل آخر"
echo "  CORS_ORIGIN_1=https://localhost    إن كان هناك تطبيق APK: ضبط CORS_ORIGIN_0 يستبدل"
echo "                                     قائمة localhost ولا يضيف إليها، فأصل التطبيق يسقط"
echo "                                     بصمت عند preflight إن لم يُذكر صراحة (§8 و§10)"
echo "  BACKUP_ENCRYPTION_PASSPHRASE       إن أردت BACKUP_ENCRYPT=true (ولا تُودعها في السيرفر وحده)"
echo
echo "تحقّق قبل التشغيل — يجب أن تُطبع القيم لا أن تفشل:"
echo "  docker compose config | grep -E 'Cors__Origins|RADIUS_SQL_USER|MikroTik__Enabled'"
echo
echo "وفي كل راوتر مايكروتيك بعد ذلك:"
echo "  /radius set address=<IP الراديوس> secret=<RADIUS_SHARED_SECRET> timeout=1s"
echo "  /radius set service=hotspot,ppoe,l2tp,wap"
