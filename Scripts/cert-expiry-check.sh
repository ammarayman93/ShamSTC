#!/usr/bin/env bash
# ============================================================================
# فحصُ عمرِ شهادةِ TLS — البندُ 3.4 من الدفعةِ الثالثةِ (#253)
#
# الاستخدام:
#   bash Scripts/cert-expiry-check.sh                      # shamstc.tech:443
#   bash Scripts/cert-expiry-check.sh --host portal.example:8443
#   WA_NOTIFY=0 bash Scripts/cert-expiry-check.sh          # قياسٌ بلا إنذارٍ (فحصٌ محليٌّ)
#
# لماذا يسألُ الطرفَ الحيَّ ولا يقرأُ ملفاتِ Caddy؟ لأنَّ السؤالَ هو ما يراهُ المشتركُ:
# ملفٌ فيه شهادةٌ جديدةٌ لم تُحمَّلْ بعدُ، أو نطاقٌ ما زالَ يخدمُ القديمةَ بعدَ إعادةِ
# التشغيلِ — كلاهما شهادةٌ ميتةٌ عندَ البابِ وإن بدتْ حيّةً على القرصِ.
#
# التجديدُ التلقائيُّ لا يُثبِتُ نفسَهُ: Caddy يجدّدُ بصمتٍ عندَ ثلثِ العمرِ، وإذا تعثّرَ —
# DNSُ تحرّكَ، أو المنفذُ انشغلَ، أو حدودُ Let's Encrypt امتلأتْ — لم يرَ أحدٌ شيئاً حتى
# يسقطَ HTTPSُ على بوابةِ العميلِ كلِّها. هذا الفحصُ هو الصوتُ الذي يقُلْ «لم يجدّدْ».
#
# سقوفُ الأيامِ قرارُ مشغّلٍ لا رقمٌ في الكودِ: CERT_WARN_DAYS (14) وCERT_CRIT_DAYS (3).
# التحذيرُ مبكّرٌ لأنَّ التصحيحَ يدُ إنسانٍ، والحرجُ متأخّرٌ لأنَّ سطرَ واتسابَ قد ينتظرُ.
#
# الخروجُ: 0 سليمٌ، 1 تحذيرٌ، 2 حرجٌ، 3 لم يُقرأْ شيءٌ (والصمتُ هنا إنذارٌ لا تجاهلٌ).
# ============================================================================
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
target="shamstc.tech:443"
warn_days="${CERT_WARN_DAYS:-14}"
crit_days="${CERT_CRIT_DAYS:-3}"
notify="${WA_NOTIFY:-1}"

while [ $# -gt 0 ]; do
    case "$1" in
        --host) target="${2:-}"; shift 2 ;;
        --host=*) target="${1#*=}"; shift ;;
        --warn) warn_days="${2:-}"; shift 2 ;;
        --crit) crit_days="${2:-}"; shift 2 ;;
        --no-notify) notify=0; shift ;;
        -h|--help) sed -n '2,24p' "$0"; exit 0 ;;
        *) echo "خيارٌ غيرُ معروفٍ: $1" >&2; exit 3 ;;
    esac
done

host="${target%%:*}"
port="${target##*:}"
[ "$port" = "$host" ] && port=443

if ! command -v openssl >/dev/null 2>&1; then
    echo "openssl غيرُ موجودٍ — لا قياسَ للشهادةِ من الطرفِ الحيِّ." >&2
    exit 3
fi

end_raw="$(echo | timeout 25 openssl s_client -connect "$host:$port" -servername "$host" 2>/dev/null \
    | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2-)"

if [ -z "$end_raw" ]; then
    reason="تعذّرَ قراءةُ شهادةِ TLS على $host:$port — المنفذُ لا يجيبُ أو الجلسةُ تُغلقُ قبلَ التسليمِ."
    echo "$reason" >&2
    if [ "$notify" != "0" ]; then
        bash "$HERE/notify-wa.sh" critical "$reason" >/dev/null 2>&1
    fi
    exit 3
fi

end_epoch="$(date -d "$end_raw" +%s 2>/dev/null)"
if [ -z "$end_epoch" ]; then
    echo "تاريخُ نهايةٍ غيرُ مفهومٍ من openssl: $end_raw" >&2
    exit 3
fi
now_epoch="$(date +%s)"
days=$(( (end_epoch - now_epoch) / 86400 ))
expiry_human="$(date -d "@$end_epoch" '+%Y-%m-%d %H:%M' 2>/dev/null || echo "$end_raw")"

level=""
if [ "$days" -le "$crit_days" ]; then
    level="critical"
elif [ "$days" -le "$warn_days" ]; then
    level="warning"
fi

if [ "$days" -lt 0 ]; then
    msg="شهادةُ TLS على $host منتهيةٌ منذ $(( -days )) يومًا (انتهتْ $expiry_human) — HTTPSُ يقعُ الآن."
else
    msg="شهادةُ TLS على $host تنتهي خلال $days يومًا ($expiry_human)."
fi

if [ -z "$level" ]; then
    echo "✓ $msg  (سقفُ التحذيرِ $warn_days، الحرجُ $crit_days)"
    exit 0
fi

echo "! $level: $msg" >&2
if [ "$notify" != "0" ]; then
    bash "$HERE/notify-wa.sh" "$level" "$msg" >/dev/null 2>&1 || echo "لم يبلغِ الإنذارُ جسرَ واتسابَ." >&2
fi
[ "$level" = "critical" ] && exit 2
exit 1
