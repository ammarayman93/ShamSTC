#!/usr/bin/env bash
# ============================================================================
# يبني حزمة APK من واجهة الويب نفسها (#105) — لا شيفرة موبايل منفصلة.
# الـ APK يغلّف frontend/dist، وتسجيل الدخول يفرّق البوابتين: موظف → /dashboard،
# مشترك → /portal.
#
# الاستخدام، من جذر المستودع:
#   API=https://isp.example.net/api bash Scripts/build-apk.sh
#
# لمّا ينتهي: android/app/build/outputs/apk/debug/app-debug.apk
#
# ملاحظات لا تُستنتج من السكربت:
#   • API تُخبز وقت البناء: بلا قيمة صحيحة يبقى الأساس /api النسبي الذي داخل
#     الـ WebView يشير إلى الحزمة المحلية نفسها، فتفشل كل النداءات بصمت.
#   • أصل التطبيق https://localhost — يجب أن يكون في Cors__Origins على السيرفر.
#   • البناء يحتاج JDK 21+ (وليس 17): يُختار آلياً من Android Studio إن كان
#     JAVA_HOME الحالي أقدم — التفاصيل في كتلة JDK أسفل.
#   • debug للتجربة فقط؛ توزيع المشتركين يتطلب keystore خاصاً (§10.1 في DEPLOY-AR.md).
# ============================================================================
set -eu
cd "$(dirname "$0")/../frontend"

API="${API:-}"
if [ -z "$API" ]; then
  echo "⛔ ضع عنوان الـ API:  API=https://نطاقك/api bash Scripts/build-apk.sh"
  exit 1
fi
case "$API" in
  https://*) ;;
  http://*)
    echo "⚠ http:// لا يصلح إلا لتجربة على شبكة محلية: أندرويد يقطع المرور غير"
    echo "  المشفّر افتراضياً (من API 28)، فيلزم server.cleartext=true في capacitor.config.ts — ولا تُصدره للناس."
    ;;
  *) echo "⛔ API يجب أن يبدأ بـ https:// (أو http:// لتجربة محلية) — المُعطى: $API"; exit 1 ;;
esac

command -v npm >/dev/null || { echo "⛔ npm غير موجود"; exit 1; }

echo "→ بناء الواجهة على $API"
VITE_API_BASE_URL="$API" npm run build

if [ ! -d android ]; then
  echo "→ أول مرة: توليد مشروع أندرويد"
  npx cap add android
fi
echo "→ مزامنة الحزمة مع capacitor.config.ts"
npx cap sync android

# local.properties محلي (خارج git) ولا يولّده Capacitor — بدونه يقول Gradle
# «SDK location not found» بلا أن يشير إلى هذا الملف.
if [ ! -f android/local.properties ]; then
  SDK="${ANDROID_SDK_ROOT:-${ANDROID_HOME:-}}"
  [ -n "$SDK" ] || { echo "⛔ لا ANDROID_HOME ولا android/local.properties — حدّد مسار الـ SDK"; exit 1; }
  printf 'sdk.dir=%s\n' "$(printf '%s' "$SDK" | sed 's/\\/\\\\/g; s/:/\\:/g')" > android/local.properties
  echo "→ كُتب android/local.properties من ANDROID_HOME"
fi

# ---- JDK -------------------------------------------------------------------
# Capacitor 8 يصرّح sourceCompatibility 21 في :capacitor-android، فـ JDK 17 يفشل
# بالرسالة الغامضة «Java compilation initialization error / invalid source release:
# 21» بعد دقيقتين من التنزيل. قياسٌ على هذا الجهاز: JAVA_HOME مضبوط عالمياً على
# jdk-17، فترك JAVA_HOME كما هو = بناء مكسور؛ يُختار JDK 21+ صراحةً إن كان
# الموجود أقدم. (Android Studio يجلب JBR 21 معه، وهو ما بُني به هنا فعلاً.)
java_major() {
  [ -x "$1/bin/java" ] || return 0
  "$1/bin/java" -version 2>&1 | sed -nE 's/.*version "([0-9]+).*/\1/p' | head -n1
}

NEED_JDK=21
have="$(java_major "${JAVA_HOME:-}")"
if [ -z "$have" ] || [ "$have" -lt "$NEED_JDK" ]; then
  for c in "/c/Program Files/Android/Android Studio/jbr" \
           "$HOME/AppData/Local/Android/Android Studio/jbr" \
           "/c/Program Files/Java/jdk-2"* \
           /usr/lib/jvm/java-21-*; do
    m="$(java_major "$c")"
    if [ -n "$m" ] && [ "$m" -ge "$NEED_JDK" ]; then
      export JAVA_HOME="$c"; have="$m"; break
    fi
  done
fi
if [ -z "$have" ] || [ "$have" -lt "$NEED_JDK" ]; then
  echo "⛔ Gradle يحتاج JDK $NEED_JDK+ (وجدت: ${have:-لا شيء}، JAVA_HOME=${JAVA_HOME:-غير مضبوط})"
  echo "   ثبّت Android Studio (فيه JBR 21) أو صدّر:  JAVA_HOME=/مسار/jdk-21 bash Scripts/build-apk.sh"
  exit 1
fi
echo "→ JAVA_HOME=$JAVA_HOME (java $have)"

echo "→ assembleDebug (أول مرة تنزّل فيها الاعتمادات: دقائق)"
(cd android && ./gradlew --no-daemon assembleDebug)

APK=android/app/build/outputs/apk/debug/app-debug.apk
[ -f "$APK" ] || { echo "⛔ اكتمل Gradle بلا $APK"; exit 1; }
echo "✓ APK: $(pwd)/$APK ($(du -h "$APK" | cut -f1))"
echo "  تركيب على الهاتف:  adb install -r $APK"
