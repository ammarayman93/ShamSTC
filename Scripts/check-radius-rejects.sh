#!/usr/bin/env bash
# ============================================================================
# فحصُ رفضِ RADIUS — البندُ أ.10 من الدفعةِ الثالثةِ (#257)
#
# الاستخدام:
#   bash Scripts/check-radius-rejects.sh
#   bash Scripts/check-radius-rejects.sh --window 15 --top
#   VALID_REJECT_WARN=20 UNKNOWN_NAME_WARN=100 bash Scripts/check-radius-rejects.sh
#   bash Scripts/check-radius-rejects.sh --total-gate          # الحكمُ بالمجموعِ أيضاً
#
# لماذا عدٌّ من `radpostauth` لا من سجلِّ الحاويةِ؟ لأنَّ السجلَّ يدورُ أو يملأُ القرصَ
# (قيسَ 166 ميغابايت/يومٍ لراوترٍ واحدٍ معَ التحديثاتِ الدوريةِ)، أمَّا الجدولُ فسطرٌ لكلِّ
# محاولةِ مصادقةٍ قبولاً أو رفضاً — ولا يقرأُ منهُ أحدٌ كلمةَ مرورٍ (`pass` ثابتُ
# `SQL-Removed`).
#
# ولماذا لا يكفِي رقمٌ واحدٌ؟ القياسُ على الإنتاجِ 2026-12-21 (نافذةُ 60 دقيقةً، قراءةٌ
# فقط): **2,462 رفضاً مقابلَ 63 قبولاً** — أيْ 97% من المحاولاتِ رفضٌ في ساعةٍ عاديةٍ تماماً.
# من هذا العددِ: 725 لبطاقاتٍ مثبَّتٌ رفضُها (`Auth-Type = Reject`)، و1,146 لبطاقاتٍ
# منتهيةٍ، و583 على 120 اسماً لا بطاقةَ لها أصلاً (`stc` و`test` وعناوينُ MAC أكثرُها)،
# و8 فقط لحسابٍ ساريِ التاريخِ لا ترفضُهُ بطاقةٌ. فالعددُ وحدَهُ يصرخُ كلَّ ساعةٍ على
# شيءٍ يعرفُ المشغّلُ أنَّهُ عاديٌّ، ويغيبُ عنهُ الشيءُ الذي ليس عاديّاً: الثمانيةُ.
#
# لذلكَ الحكمُ على أصنافٍ لا على مجموعٍ:
#   · سارٍ — رفضٌ لحسابٍ بطاقةُ لهُ ساريةٌ وغيرُ مرفوضةٍ: هذا بابٌ انكسرَ (سرٌّ تغيّرَ،
#     بروفايلٌ خلطَ، سجلُّ NAS سقطَ). عتبةٌ منخفضةٌ: 50 تحذيرٌ، 200 حرجٌ في الساعةِ.
#   · بلا بطاقةٍ — رفضٌ لأسماءٍ لا بطاقةَ لها: تخمينُ بياناتٍ أو راوترٌ يبعثُ أسماءً لا
#     وجودَ لها. العبرةُ بعددِ الأسماءِ لا بعددِ المحاولاتِ، لأنَّ علبةً واحدةً تُعيدُ
#     الطلبَ كلَّ ثلاثِ ثوانٍ تصنعُ مئاتِ الرفضِ باسمٍ واحدٍ: 200 اسمٍ تحذيرٌ، 600 حرجٌ.
#   · المجموعُ — مطفأٌ افتراضياً: قرارُ المالكِ 2026-12-21 بعدَ قياسِ 2,478 رفضاً في الساعةِ
#     خطَّ أساسٍ. عتبةُ التكليفِ الأولى (1,000) كانتْ تحتَ خطِّ الأساسِ فتوقظُ المشغّلَ
#     كلَّ ساعةٍ على رقمٍ هو عاديٌّ؛ صارَ المجموعُ سقفَ أمانٍ وحدَهُ، لا يُشعَّلُ إلا
#     بـ`--total-gate` صراحةً، وحينَ يُشعَّلُ يعطي تحذيراً عندَ `TOTAL_REJECT_WARN` (6,000)
#     ولا يعطي حرجاً أبداً — الحرجُ للأصنافِ وحدَها.
#
# تحذيرٌ من نافذةٍ واسعةٍ: لا تُقسِمْ «السارِيَ» على يومٍ كاملٍ بمقارنةِ `Expiration`
# بوقتِنا الآنَ — القياسُ أعطى 63,429 «سارياً» في 24 ساعةً مقابلَ 8 في 60 دقيقةً، لأنَّ
# الاشتراكاتِ تُجدَّدُ، فكلُّ رفضٍ حدثَ قبلَ التجديدِ يُرى بعدَهُ كأنَّهُ لحسابٍ حيٍّ.
# الصنفُ يصلحُ لنافذةٍ قصيرةٍ (دقائقَ إلى ساعتينِ) لا لأكثرَ.
#
# لا يكتبُ هذا السكربتُ شيئاً: `SELECT` واحدٌ على `radpostauth` و`radcheck`، ولا يلمسُ
# `radcheck` كتابةً، ولا يقطعُ جلسةً، ولا يُغلِقُ باباً. قرارُ الإغلاقِ في
# docs/runbooks/radius-down.md §٦، وقرارُ من يُبلَّغُ في `notify-wa.sh`.
#
# الخروجُ: 0 تحتَ العتباتِ، 1 تحذيرٌ، 2 حرجٌ، 3 لم تُقرَأِ القاعدةُ.
# ============================================================================
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
mysql_container="${MYSQL_CONTAINER:-isp_mysql}"
database="${RADIUS_DB:-isp_system}"
window="${WINDOW_MINUTES:-60}"
total_warn="${TOTAL_REJECT_WARN:-6000}"
# 2026-12-22: رُفِعَ «السارِيَ» من 50 إلى 200 بأمرِ المالكِ بعدَ قياسِ نافذةِ 14:00–15:00 UTC:
# 375 رفضاً على أربعةِ أسماءٍ (239 لاسمٍ واحدٍ)، لكلِّ اسمٍ جلسةٌ مفتوحةٌ الآنَ، وصفرُ شبحٍ من
# 324 سطراً مفتوحاً، وصفرٌ في الساعةِ الحيّةِ — أي علبةٌ تُعيدُ الطلبَ على «جلسةٌ واحدةٌ»، لا عطلُ مصادقةٍ.
# ملاحظةٌ: رُفِعَ الحرجُ إلى 600 بالتزامنِ، وإلا انطبقتِ الدرجتانِ لهذهِ الفئةِ (التحذيرُ يُقيَّمُ بعدَ
# الحرجِ، فجعلُهُما 200 يُلغي الدرجةَ الوسطى). عاصفةُ 2026-12-20 بلغتْ 79,746 رفضاً سارياً في يومٍ.
valid_warn="${VALID_REJECT_WARN:-200}"
valid_crit="${VALID_REJECT_CRIT:-600}"
name_warn="${UNKNOWN_NAME_WARN:-200}"
name_crit="${UNKNOWN_NAME_CRIT:-600}"
notify="${WA_NOTIFY:-1}"
total_gate=0
show_top=0

while [ $# -gt 0 ]; do
    case "$1" in
        --window) window="${2:-}"; shift 2 ;;
        --window=*) window="${1#*=}"; shift ;;
        --total-warn) total_warn="${2:-}"; shift 2 ;;
        --container) mysql_container="${2:-}"; shift 2 ;;
        --db) database="${2:-}"; shift 2 ;;
        --total-gate) total_gate=1; shift ;;
        --top) show_top=1; shift ;;
        --no-notify) notify=0; shift ;;
        -h|--help) sed -n '2,44p' "$0"; exit 0 ;;
        *) echo "خيارٌ غيرُ معروفٍ: $1" >&2; exit 3 ;;
    esac
done

for n in "$window" "$total_warn" "$valid_warn" "$valid_crit" "$name_warn" "$name_crit"; do
    case "$n" in
        ''|*[!0-9]*) echo "النوافذُ والأسقافُ أرقامٌ صحيحةٌ فقط (window=$window سارٍ=$valid_warn/$valid_crit أسماءٌ=$name_warn/$name_crit)." >&2; exit 3 ;;
    esac
done
[ "$window" -lt 1 ] && { echo "النافذةُ لا تكونُ صفراً." >&2; exit 3; }
if [ "$window" -gt 120 ]; then
    echo "تحذيرٌ: نافذةٌ أوسعَ من ساعتينِ تُفسدُ صنفَ «السارِيَ» — الاشتراكاتُ تُجدَّدُ فيُحسَبُ الرفضُ القديمُ على حسابٍ حيٍّ." >&2
fi

# اسمُ القاعدةِ واسمُ الحاويةِ يدخلانِ أمرَ الصدفِ الذي يُنفَّذُ داخلَ isp_mysql: ما ليسَ
# حرفاً أو رقماً أو _ أو - لا مكانَ لَهُ هنا، وإلا صارَ سطرُ cron — أو بيئةٌ ملوّثةٌ —
# باباً يقرّرُ ما يُنفَّذُ في قاعدةِ الإنتاجِ.
case "$database" in
    ''|*[!A-Za-z0-9_-]*) echo "اسمُ القاعدةِ لا يحملُ إلا حروفاً وأرقاماً و_ و-." >&2; exit 3 ;;
esac
case "$mysql_container" in
    ''|*[!A-Za-z0-9_.-]*) echo "اسمُ الحاويةِ لا يحملُ إلا حروفاً وأرقاماً و_ و. و-." >&2; exit 3 ;;
esac

# لا سرَّ في سطرِ الأمرِ: كلمةُ المرورِ تُقرَأُ من بيئةِ الحاويةِ نفسها، والطلبُ كلُّهُ
# داخلَ اقتباسينِ فلا يتمدّدُ من المضيفِ شيءٌ.
#
# `substring_index(username,'@',1)` يجمعُ «user» و«user@sham.net» تحتَ مفتاحٍ واحدٍ، لأنَّ
# العلبةَ تبعثُ الاسمَ تارةً بالحقلِ وتارةً بدونَها، والتوحيدُ هنا هو ما يعملُ بهِ
# المُصالِحُ (#255). وسببُ `str_to_date(..., '%d %b %Y %H:%i:%s')` أنَّ `Expiration` نصٌّ لا
# تاريخٌ وقيمتُهُ المكتوبةُ «01 Aug 2026 00:00:00» (مقيسةٌ 2026-12-21: 421 سطراً، أدناها
# 01 Aug 2026 وأقصاها 31 Dec 2026) — فالمقارنةُ النصيةُ بينَ «01 Aug...» و«2026-12-21...»
# تُعطي حكماً بالعكسِ تماماً.
R="p.reply='Access-Reject'"
sql="select count(*), sum(p.reply='Access-Accept'), sum(${R}), sum(${R} and r.k is null), sum(${R} and r.k is not null and r.blocked=1), sum(${R} and r.k is not null and r.blocked=0 and r.future=1), count(distinct case when ${R} and r.k is null then p.username end), sum(${R} and r.k is not null and r.blocked=0 and r.future=0 and r.hasexp=1) from radpostauth p left join (select substring_index(username,'@',1) k, max(attribute='Auth-Type' and value='Reject') blocked, max(attribute='Expiration') hasexp, max(attribute='Expiration' and str_to_date(value,'%d %b %Y %H:%i:%s') >= now()) future from radcheck group by substring_index(username,'@',1)) r on r.k = substring_index(p.username,'@',1) where p.authdate >= now() - interval ${window} minute"

raw="$(docker exec "$mysql_container" sh -c "MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -N -B ${database} -e \"$sql\"" 2>/dev/null)"
status=$?

if [ "$status" != "0" ] || [ -z "$raw" ]; then
    # «لم نقرأْ» ليستْ «لا رفضَ»: السكربتُ الذي يرجعُ ناجحاً حين تسقطُ القاعدةُ يطمئنُ
    # المشغّلَ إلى الشيءِ الذي يجبُ أن يُقلِقَهُ.
    echo "تعذّرَ قراءةُ \`radpostauth\` من الحاويةِ «$mysql_container» — لا حكمَ على الرفضِ." >&2
    [ "$notify" = "1" ] && bash "$HERE/notify-wa.sh" warning "فحصُ الرافضينَ: لم تُقرَأْ \`radpostauth\` من ${mysql_container}" >/dev/null 2>&1
    exit 3
fi

read -r attempts accepts rejects unknown blocked valid unknown_names expired <<EOF
$raw
EOF
for n in attempts accepts rejects unknown blocked valid unknown_names expired; do
    v="${!n}"
    case "$v" in
        NULL|'') v=0 ;;
        *[!0-9]*) echo "جوابُ القاعدةِ غيرُ رقميٍّ في «$n»: $v" >&2; exit 3 ;;
    esac
    printf -v "$n" '%s' "$v"
done

pct=0
[ "$attempts" -gt 0 ] && pct=$(( rejects * 100 / attempts ))
per_name=0
[ "$unknown_names" -gt 0 ] && per_name=$(( unknown / unknown_names ))

msg="رفضٌ في ${window} دقيقةً: ${rejects} من ${attempts} محاولةً (${pct}%) وقبولٌ ${accepts} — منه: ${blocked} مرفوضٌ صراحةً، ${expired} منتهٍ، ${unknown} بلا بطاقةٍ على ${unknown_names} اسماً (${per_name} لكلِّ اسمٍ)، ${valid} لحسابٍ سارٍ."

level=""
reason=""
if [ "$valid" -ge "$valid_crit" ]; then
    level="critical"; reason="${valid} رفضاً لحساباتٍ ساريةٍ (من ${valid_crit}) — بابٌ انكسرَ لا اشتراكٌ منتهٍ"
elif [ "$unknown_names" -ge "$name_crit" ]; then
    level="critical"; reason="${unknown_names} اسماً بلا بطاقةٍ (من ${name_crit}) — توسّعَ النطاقُ لا علبةٌ واحدةٌ"
elif [ "$valid" -ge "$valid_warn" ]; then
    level="warning"; reason="${valid} رفضاً لحساباتٍ ساريةٍ (من ${valid_warn})"
elif [ "$unknown_names" -ge "$name_warn" ]; then
    level="warning"; reason="${unknown_names} اسماً بلا بطاقةٍ (من ${name_warn})"
elif [ "$total_gate" = "1" ] && [ "$rejects" -ge "$total_warn" ]; then
    level="warning"; reason="المجموعُ تجاوزَ ${total_warn} معَ --total-gate، والصنفُ وحدَهُ لا المجموعُ"
fi
# بلا بطاقةٍ تُرفَضُ ألفَ مرةٍ باسمٍ واحدٍ هي علبةٌ تُعيدُ الطلبَ، لا هجومٌ: لا تُرفَعُ
# إلى «حرجٍ» ما دامَ اسمٌ واحدٌ يغطّي نصفَ الرفضِ.
if [ -n "$level" ] && [ "$unknown" -gt $(( rejects / 2 )) ] && [ "$unknown_names" -le 5 ]; then
    reason="${reason} — وكثرةُ الرفضِ على ${unknown_names} اسماً، فأرجَّ علبةً تُعيدُ الطلبَ"
fi

if [ "$show_top" = "1" ] || [ -n "$level" ]; then
    top="$(docker exec "$mysql_container" sh -c "MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -N -B ${database} -e \"select substring_index(username,'@',1) n, count(*) c from radpostauth where reply='Access-Reject' and authdate >= now() - interval ${window} minute group by n order by c desc limit 10\"" 2>/dev/null)"
    if [ -n "$top" ]; then
        echo "أعلى عشرةِ أسماءٍ رفضاً:"
        printf '%s\n' "$top" | awk -F'\t' '{printf "  · %s — %s\n", $1, $2}'
    fi
fi

if [ -z "$level" ]; then
    echo "✓ $msg"
    echo "  (سارٍ: ${valid_warn}/${valid_crit} · بلا بطاقةٍ: ${name_warn}/${name_crit} اسماً · المجموعُ ${rejects} لا يحكمُ — بوابةُ المجموعِ مطفأةٌ، وتُشعَّلُ بـ--total-gate عندَ ${total_warn} تحذيراً فقط)"
    exit 0
fi

echo "! $level: $msg — $reason" >&2
echo "  الأصنافُ تُقرَأُ قبلَ أيِّ إغلاقٍ: docs/runbooks/radius-down.md §٦، والقيسُ 2026-12-21 أنَّ" >&2
echo "  أكثرَ الرفضِ اشتراكٌ منتهٍ أو بطاقةٌ مرفوضةٌ صراحةً، لا عطلُ مصادقةٍ." >&2
if [ "$notify" = "1" ]; then
    bash "$HERE/notify-wa.sh" "$level" "رافضو RADIUS: ${rejects} رفضاً في ${window}د — ${valid} سارياً و${unknown} بلا بطاقةٍ على ${unknown_names} اسماً" >/dev/null 2>&1 \
        || echo "لم يبلغِ الإنذارُ جسرَ واتسابَ." >&2
fi
[ "$level" = "critical" ] && exit 2
exit 1
