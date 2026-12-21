#!/usr/bin/env bash
# ============================================================================
# مراجعةُ سجلِّ التدقيقِ أسبوعيّاً — البندُ 5.2 من الدفعةِ الثالثةِ (#258)
#
# الاستخدام:
#   bash Scripts/audit-weekly-review.sh
#   bash Scripts/audit-weekly-review.sh --days 30 --no-notify
#   AUDIT_DAYS=3 DENIED_WARN=5 bash Scripts/audit-weekly-review.sh --emit
#
# لماذا رسالةٌ أسبوعيةٌ ولا شيءَ يُفتَحُ على الشاشةِ؟ لأنَّ السجلَّ يُكتَبُ ولا يُقرَأُ:
# القياسُ على الإنتاجِ 2026-12-21 (قراءةٌ فقط) أعطى **3,981 سطراً في 23 يوماً**، أحدثُها
# لحظةَ الكتابةِ، ولا مرةً فتحَها أحدٌ. المراجعةُ الدوريةُ هي العينُ التي تسألُ السؤالَ
# الذي لا يسألُهُ أحدٌ: مَن فعَلَ هذا؟ ولماذا لا اسمَ له؟ وهل بقيَ سرٌّ في النصِّ؟
#
# ما قِيَسَ في نافذةِ سبعةِ أيامٍ (2,252 سطراً) ويُقرَأُ منه الحكمُ:
#   · 1,706 سطراً (76%) من `IngestPunches` — بصَّامةُ الحضورِ تكتبُ باسمِ عنوانِها لا باسمِ
#     إنسانٍ، فعدُّ الأسطرِ وحدَهُ يصفُ حركةَ المكنِ لا حركةَ الموظفينَ. لذلكَ تُفصَلُ
#     الكتابةُ الآليّةُ عن اليدِ البشريّةِ في أولِ سطرٍ من الملخّصِ.
#   · 102 سطراً بلا اسمٍ — 101 منها `BillingAutomation` وواحدٌ `FridayGrant`: كتّابٌ
#     آليّونَ بلا متّصلٍ لهم، لا مجهولٌ دخلَ اللوحةَ. السطرُ بلا اسمٍ في صفةٍ يدويّةٍ هو
#     الذي يُقلِقُ، فحدُّهُ واحدٌ.
#   · 455 سطراً (نافذةُ ثلاثينَ يوماً، وكلُّها) بـ`UserId` لا يوجدُ في `Users`،
#     وجميعُها يوجدُ في `Clients`:
#     التوكنُ الوظيفيُّ يضعُ `Users.Id` في `NameIdentifier` وتوكنُ بوابةِ العميلِ يضعُ
#     `Clients.Id` في الحقلِ نفسِهِ (Services/JwtService.cs). فالمعرّفُ رقمٌ في فضاءينِ،
#     ولا يُعرَّفُ الفاعلُ منهُ وحدهُ — الاسمُ المكتوبُ في `Username` هو الشاهدُ.
#   · 6 قيمٍ لـ`Outcome` (Success/Denied/Failed/Failure/Unauthenticated/Warning)، منها
#     ثلاثٌ خارجَ العقدِ المكتوبِ في `Models/AuditLog.cs`. قيمةٌ سابعةٌ تظهرُ بلا سببٍ = مسارُ
#     كتابةٍ جديدٌ لم يقرأهُ أحدٌ، لذلكَ تُعرَضُ القائمةُ كلَّ أسبوعٍ لا الرقمُ وحدَهُ.
#   · 4 عناوينَ مميّزةً في نافذةِ الأسبوعِ (خمسةٌ على الجدولِ كلِّهِ) و102 سطراً بلا
#     عنوانٍ: `Login` بثمانيةِ أسماءَ مختلفةٍ كلُّها من عنوانٍ واحدٍ. عمودُ العنوانِ
#     يصفُ القفزةَ لا المكانَ، فلا يُذكَرُ في الملخّصِ شاهداً على أحدٍ.
#   · صفرُ أسطرٍ فيها قيمةُ سرٍّ بعدَ تسميةِ سرٍّ (الشكلُ الصارمُ). الشكلُ الواسعُ أعطى
#     17 ظنّاً، جميعُها `secret_source: جهاز` — اسماً يحتويَ «secret» لا قيمةَ سرٍّ؛ ومنهُ
#     جاءَ الشكلُ الصارمُ: تسميةٌ ثمَّ «=» أو «:» ثمَّ ثمانيَ رموزٍ صالحةٍ لقيمةٍ.
#
# لا يكتبُ هذا السكربتُ شيئاً: `SELECT` على `AuditLogs` وحدها (معَ `Users`/`Clients`
# للتحقّقِ من المعرّفاتِ)، ولا يحذفُ سطراً قديماً، ولا يمسُّ جدولاً آخرِ. الاحتفاظُ
# قرارٌ للمالكِ لا لمهمّةِ cron: لا سياسةَ حذفٍ في المستودعِ حتى اليومَ (قِيِسَ: لا عاملةَ
# تلمسُ `AuditLogs` كتابةً إلا `AuditService`).
#
# ولا يُرسِلُ نصَّ الأسطرِ إلى واتسابَ: الأرقامُ والأسماءُ والصفاتُ فقط. عمودُ `Details`
# يدخلُ في شرطِ الاستعلامِ لعدِّ الشكوكِ، ولا يخرجُ في أيِّ عمودٍ مقروءٍ — لأنَّ السطرَ
# نفسهَ قد يحملُ ما لا يجبُ أن يقرأَهُ طرفٌ ثالثٌ.
#
# سقفُ النصِّ 3,900 حرفٍ: الجسرُ يردُّ 400 على ما يزيدُ على 4,000 بعدَ إضافةِ وسومِهِ،
# والردُّ 400 ليس تأجيلاً بل إلقاءً في القمامةِ — فملخّصٌ طويلٌ رسالةٌ لا تصلُ أبداً.
# عندَ التجاوزِ تُطاحُ الأقسامُ الوصفيّةُ بالترتيبِ: أسماءُ الأكثرِ حركةً، ثمَّ أهدافُ
# المحاولاتِ الفاشلةِ، ثمَّ ما حرّكَ مالاً، ثمَّ قائمةُ الأفعالِ، ثمَّ مفرداتُ `Outcome`.
#
# الخروجُ: 0 لا شيءَ يستحقُّ الوقوفَ عليه (ملخّصٌ بمعلوماتٍ)، 1 بندٌ يحتاجُ نظرةً،
# 2 نسبةٌ مفقودةٌ أو صحوٌ انكسرَ، 3 لم تُقرَأِ `AuditLogs`.
# ============================================================================
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}" )" && pwd)"
mysql_container="${MYSQL_CONTAINER:-isp_mysql}"
database="${AUDIT_DB:-isp_system}"
days="${AUDIT_DAYS:-7}"
leak_crit="${LEAK_CRIT:-1}"
unattr_warn="${UNATTR_WARN:-1}"
sens_blank_crit="${SENSITIVE_BLANK_CRIT:-1}"
denied_warn="${DENIED_WARN:-40}"
login_fail_warn="${LOGIN_FAIL_WARN:-25}"
silent_warn="${SILENT_DAYS_WARN:-1}"
text_max="${AUDIT_TEXT_MAX:-3900}"
notify="${WA_NOTIFY:-1}"
emit=0

while [ $# -gt 0 ]; do
    case "$1" in
        --days) days="${2:-}"; shift 2 ;;
        --days=*) days="${1#*=}"; shift ;;
        --no-notify) notify=0; shift ;;
        --emit) emit=1; shift ;;
        --container) mysql_container="${2:-}"; shift 2 ;;
        --db) database="${2:-}"; shift 2 ;;
        -h|--help) sed -n '2,53p' "$0"; exit 0 ;;
        *) echo "خيارٌ غيرُ معروفٍ: $1" >&2; exit 3 ;;
    esac
done

for n in "$days" "$leak_crit" "$unattr_warn" "$sens_blank_crit" "$denied_warn" "$login_fail_warn" "$silent_warn" "$text_max"; do
    case "$n" in
        ''|*[!0-9]*) echo "النوافذُ والأسقافُ أرقامٌ صحيحةٌ فقط (days=$days صحوٌ=$leak_crit بلااسمٌ=$unattr_warn مرفوضٌ=$denied_warn دخولٌ=$login_fail_warn صمتٌ=$silent_warn سقفُالنصِّ=$text_max)." >&2; exit 3 ;;
    esac
done
[ "$days" -lt 1 ] && { echo "النافذةُ لا تكونُ صفراً." >&2; exit 3; }

# اسمُ القاعدةِ وحاويتُها يدخلانِ أمرَ المضيفِ: ما ليسَ حرفاً أو رقماً أو _ أو - لا
# مكانَ لَهُ هنا، وإلا صارَ سطرُ cron — أو بيئةٌ ملوّثةٌ — باباً يقرّرُ ما يُنفَّذُ.
case "$database" in
    ''|*[!A-Za-z0-9_-]*) echo "اسمُ القاعدةِ لا يحملُ إلا حروفاً وأرقاماً و_ و-." >&2; exit 3 ;;
esac
case "$mysql_container" in
    ''|*[!A-Za-z0-9_.-]*) echo "اسمُ الحاويةِ لا يحملُ إلا حروفاً وأرقاماً و_ و. و-." >&2; exit 3 ;;
esac

# الكتّابُ الآليّونَ المعلومونَ: سطرٌ بلا اسمٍ من هؤلاءِ حركةُ مكنٍ لا وصولٌ مجهولٌ.
MACHINE_ACTIONS="IngestPunches BillingAutomation FridayGrant"
# الأفعالُ التي تُريدهُ المالكُ تحتَ العينِ كلَّ أسبوعٍ: كشفُ سرٍّ، تغييرُ سرٍّ، ما يمسُّ
# الشبكةَ أو المالَ مباشرةً.
SENSITIVE_ACTIONS="ViewPassword RevealSecret SetPassword RotateSecret RadiusGlobalSecret"
POWER_ACTIONS="Renew Suspend Activate Activate24h SpeedBoost UpdateSpeed DisconnectUser/CoA Move Create Update Delete SetPassword GeneratePayroll CancelPayroll RebuildAttendance ApproveHandover RequestHandover AdoptTower RadioUpdate"
# ما عرفَهُ المستودعُ من `Outcome` حتى اليومِ (قيسَ 2026-12-21). كلُّ قيمةٍ خارجَهُ مسارُ
# كتابةٍ جديدٌ لم يُقرَأْ.
KNOWN_OUTCOMES="Success Denied Failed Failure Unauthenticated Warning Info"

W="Date >= now() - interval ${days} day"
# الاسمُ كما يُعرَضُ: بلا تابعٍ ولا مسافةِ سطرٍ تُفسدُ التقسيمَ بالجدولِ، وبعلامةٍ صريحةٍ
# حيثُ لا اسمَ — لأنَّ «فارغاً» و«لا اسمَ» شيءٌ واحدٌ في الملخّصِ لا شيئانِ.
NAME="replace(replace(ifnull(nullif(Username,''),'(بلا اسم)'),char(9),' '),char(10),' ')"
# قائمةُ الأفعالُ تُبنى من المتغيّرِ الذي يقرؤهُ الحارسُ، فلا تنفصلُ القائمةُ التي يُحاسَبُ
# عليها المشغّلُ عن التي تُسألُ عنها القاعدةُ.
sql_list() {
    local out="" x
    for x in $1; do out="${out:+$out,}'$x'"; done
    printf '%s' "$out"
}
SENS_SQL="$(sql_list "$SENSITIVE_ACTIONS")"
POWER_SQL="$(sql_list "$POWER_ACTIONS")"
sql="
select 'span', count(*), ifnull(date(min(Date)),'-'), ifnull(date(max(Date)),'-'), to_days(max(Date))-to_days(min(Date))+1 from AuditLogs;
select 'win', count(*), ifnull(sum(Action='IngestPunches'),0), ifnull(sum(Username is null or Username=''),0), count(distinct nullif(Username,'')), ifnull(count(distinct case when Action<>'IngestPunches' and Date < curdate() then date(Date) end),0) from AuditLogs where ${W};
select 'outcome', ifnull(Outcome,'(null)'), count(*) from AuditLogs where ${W} group by Outcome order by count(*) desc;
select 'action', Action, count(*) from AuditLogs where ${W} group by Action order by count(*) desc limit 12;
select 'entry', ifnull(sum(Action='Login'),0), ifnull(sum(Action='LoginFailed'),0), ifnull(sum(Action='ClientLogin'),0), ifnull(sum(Action='ClientLoginFailed'),0), ifnull(sum(Action='Http401'),0), ifnull(sum(Action='Http403'),0) from AuditLogs where ${W};
select 'failtarget', ${NAME} t, count(*) c from AuditLogs where ${W} and Action in ('LoginFailed','ClientLoginFailed') group by t order by c desc limit 5;
select 'deniedby', ${NAME} t, count(*) c from AuditLogs where ${W} and Outcome='Denied' group by t order by c desc limit 5;
select 'sens', Action, ${NAME} t, count(*) c from AuditLogs where ${W} and Action in (${SENS_SQL}) group by Action, t order by c desc limit 10;
select 'blankact', Action, count(*) from AuditLogs where ${W} and (Username is null or Username='') group by Action order by count(*) desc limit 12;
select 'power', Action, count(*) from AuditLogs where ${W} and Action in (${POWER_SQL}) group by Action order by count(*) desc;
select 'orphan', count(*), ifnull(sum(exists(select 1 from Clients c where c.Id = a.UserId)),0) from AuditLogs a where a.UserId is not null and ${W} and not exists (select 1 from Users u where u.Id = a.UserId);
select 'ipcard', count(distinct IPAddress), ifnull(sum(IPAddress is null),0) from AuditLogs where ${W};
select 'leak', count(*) from AuditLogs where ${W} and Details regexp '(password|passwd|secret|token|api_?key|community|challenge|naspassword)[a-z_]{0,20}[[:space:]]*[=:][[:space:]]*.{0,2}[A-Za-z0-9+/=_.-]{8,}';
select 'topactor', ${NAME} t, count(*) c from AuditLogs where ${W} and Action<>'IngestPunches' group by t order by c desc limit 6;
"

raw="$(printf '%s' "$sql" | docker exec -i "$mysql_container" sh -c \
    'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql --default-character-set=utf8mb4 -N -B "$1"' _ "$database" 2>/dev/null)"
status=$?

if [ "$status" != "0" ] || [ -z "$raw" ]; then
    # «لم نقرأْ» ليستْ «لا شيءَ يستحقُّ»: الفحصُ الذي ينجحُ حين تسقطُ القاعدةُ يُطمئنُ
    # المشغّلَ إلى الشيءِ الذي يجبُ أن يُقلِقَهُ.
    echo "تعذّرَ قراءةُ \`AuditLogs\` من الحاويةِ «$mysql_container» — لا مراجعةَ هذا الأسبوعَ." >&2
    [ "$notify" = "1" ] && bash "$HERE/notify-wa.sh" warning "مراجعةُ التدقيقِ: لم تُقرَأْ \`AuditLogs\` من ${mysql_container} — لا حكمَ على الأسبوعِ." >/dev/null 2>&1
    exit 3
fi

total_rows=0; first_date='-'; last_date='-'; span_days=0
win_rows=0; ingest_rows=0; blank_rows=0; actor_count=0; human_days=0
login_ok=0; login_bad=0; portal_ok=0; portal_bad=0; http_unauth=0; http_forbidden=0
orphan_rows=0; orphan_client=0; ip_card=0; ip_null=0; leak_rows=0
sens_total=0; sens_blank=0; unattributed=0
outcome_list=""; action_list=""; failtarget_list=""; deniedby_list=""; sens_list=""
power_list=""; topactor_list=""; unknown_outcome_list=""

is_machine() {
    case " $MACHINE_ACTIONS " in *" $1 "*) return 0 ;; *) return 1 ;; esac
}
is_known_outcome() {
    case " $KNOWN_OUTCOMES " in *" $1 "*) return 0 ;; *) return 1 ;; esac
}

while IFS=$'\t' read -r tag a b c d e f g; do
    [ -n "$tag" ] || continue
    case "$tag" in
        span) total_rows="$a"; first_date="$b"; last_date="$c"; span_days="$d" ;;
        win) win_rows="$a"; ingest_rows="$b"; blank_rows="$c"; actor_count="$d"; human_days="$e" ;;
        outcome)
            outcome_list="${outcome_list:+$outcome_list، }$a=$b"
            is_known_outcome "$a" || unknown_outcome_list="${unknown_outcome_list:+$unknown_outcome_list، }$a"
            ;;
        action) action_list="${action_list:+$action_list، }$a=$b" ;;
        entry)
            login_ok="$a"; login_bad="$b"; portal_ok="$c"; portal_bad="$d"
            http_unauth="$e"; http_forbidden="$f"
            ;;
        failtarget) failtarget_list="${failtarget_list:+$failtarget_list، }$a($b)" ;;
        deniedby) deniedby_list="${deniedby_list:+$deniedby_list، }$a($b)" ;;
        sens)
            case "$c" in ''|*[!0-9]*) echo "جوابُ القاعدةِ غيرُ رقميٍّ في حسّاسٍ: $c" >&2; exit 3 ;; esac
            sens_list="${sens_list:+$sens_list، }$a: $b($c)"
            sens_total=$(( sens_total + c ))
            [ "$b" = "(بلا اسم)" ] && sens_blank=$(( sens_blank + c ))
            ;;
        blankact)
            case "$b" in ''|*[!0-9]*) echo "جوابُ القاعدةِ غيرُ رقميٍّ في بلااسمٍ: $b" >&2; exit 3 ;; esac
            is_machine "$a" || unattributed=$(( unattributed + b ))
            ;;
        power) power_list="${power_list:+$power_list، }$a=$b" ;;
        orphan) orphan_rows="$a"; orphan_client="$b" ;;
        ipcard) ip_card="$a"; ip_null="$b" ;;
        leak) leak_rows="$a" ;;
        topactor) topactor_list="${topactor_list:+$topactor_list، }$a($b)" ;;
    esac
done <<EOF
$raw
EOF

denied_rows="$(printf '%s\n' "$raw" | awk -F'\t' '$1=="outcome" && ($2=="Denied"){d=$3} $1=="outcome" && ($2=="Unauthenticated"){u=$3} $1=="outcome" && ($2=="Failed"){f=$3} END{print d+0" "u+0" "f+0}')"
read -r denied_count unauth_count failed_count <<EOF
$denied_rows
EOF

# الأرقامُ أرقامٌ أو لا حكمَ: قيمةٌ غيرُ رقميّةٍ تعني أنَّ الجوابَ لم يكنْ ما انتظرَهُ
# السكربتُ (مخططٌ مختلفٌ، قاعدةٌ أخرى)، والحسابُ بعدها يبنى على وهمٍ.
for v in total_rows win_rows ingest_rows blank_rows actor_count human_days login_ok login_bad \
         portal_ok portal_bad http_unauth http_forbidden orphan_rows orphan_client ip_card \
         ip_null leak_rows sens_total sens_blank unattributed denied_count unauth_count failed_count; do
    case "${!v}" in
        ''|*[!0-9]*) echo "جوابُ القاعدةِ غيرُ رقميٍّ في «$v»: ${!v}" >&2; exit 3 ;;
    esac
done

human_rows=$(( win_rows - ingest_rows ))
[ "$human_rows" -lt 0 ] && human_rows=0
full_days=$(( days - 1 ))
[ "$full_days" -lt 1 ] && full_days=1
silent_days=$(( full_days - human_days ))
[ "$silent_days" -lt 0 ] && silent_days=0

# ===== بناءُ الملخّصِ: سطرٌ لكلِّ قسمٍ، والأقسامُ الوصفيّةُ تُطاحُ عندَ السقفِ =====
sec_head="مراجعةُ التدقيقِ (${days} يوماً حتى ${last_date}): ${win_rows} سطراً — ${ingest_rows} بصمةٌ آليّةٌ و${human_rows} بيدِ إنسانٍ لـ${actor_count} اسماً. الجدولُ ${total_rows} سطراً منذُ ${first_date} (${span_days} يوماً)."
sec_entry="دخولٌ: ${login_ok} نجاحاً و${login_bad} محاولةً فاشلةً؛ بوابةُ العميلِ ${portal_ok} دخولاً و${portal_bad} محاولةً؛ ${http_unauth} بلا مصادقةٍ (401) و${http_forbidden} بصلاحيةٍ ناقصةٍ (403). مرفوضٌ ${denied_count} وغيرُ مُصادَقٍ عليهِ ${unauth_count} وفشلٌ تشغيليٌّ ${failed_count}."
sec_sens="حسّاسٌ: ${sens_list:-لا كشفَ ولا تغييرَ سرٍّ} — ${sens_blank} منها بلا اسمٍ."
sec_attr="النسبةُ: ${blank_rows} سطراً بلا اسمٍ، ${unattributed} منهُ خارجَ الكتّابِ الآليّينَ؛ ${orphan_rows} سطراً بـUserId لا يوجدُ في Users (${orphan_client} منهُ موجودٌ في Clients — معرّفُ البوابةِ ومعرّفُ الموظفِ في حقلٍ واحدٍ). العناوينُ: ${ip_card} قيمةً مميزةً و${ip_null} بلا عنوانٍ، فلا مكانَ في هذا العمودِ."
sec_red="صحوُ الأسرارِ: ${leak_rows} سطراً فيه قيمةٌ بعدَ تسميةِ سرٍّ."
sec_silent="أيامٌ كاملةٌ بلا سطرٍ يدويٍّ: ${silent_days} من ${full_days}."
sec_actions="أفعالٌ: ${action_list}."
sec_power="حرّكَ مالاً أو شبكةً: ${power_list}."
sec_targets="أهدافُ المحاولاتِ الفاشلةِ: ${failtarget_list:-لا شيءَ}. أكثرُ مَن لاقَ رفضَ صلاحيةٍ: ${deniedby_list:-لا شيءَ}."
sec_actors="الأكثرُ حركةً (بلا بصمةٍ): ${topactor_list}."
sec_vocab="مفرداتُ Outcome: ${outcome_list}."
[ -n "$unknown_outcome_list" ] && sec_vocab="${sec_vocab} خارجَ العقدِ: ${unknown_outcome_list}."

keep_actors=1; keep_targets=1; keep_power=1; keep_actions=1; keep_vocab=1

assemble() {
    local out="$sec_head
$sec_entry
$sec_sens
$sec_attr
$sec_red
$sec_silent"
    [ "$keep_actions" = "1" ] && out="$out
$sec_actions"
    [ "$keep_power" = "1" ] && out="$out
$sec_power"
    [ "$keep_targets" = "1" ] && out="$out
$sec_targets"
    [ "$keep_actors" = "1" ] && out="$out
$sec_actors"
    [ "$keep_vocab" = "1" ] && out="$out
$sec_vocab"
    printf '%s' "$out"
}

digest="$(assemble)"
for victim in actors targets power actions vocab; do
    [ "${#digest}" -le "$text_max" ] && break
    case "$victim" in
        actors) keep_actors=0 ;;
        targets) keep_targets=0 ;;
        power) keep_power=0 ;;
        actions) keep_actions=0 ;;
        vocab) keep_vocab=0 ;;
    esac
    digest="$(assemble)"
done
if [ "${#digest}" -gt "$text_max" ]; then
    # لا مفرَّ: الأقسامُ الستةُ الباقيةُ أطولُ من السقفِ وحدَها. الحذفُ من الآخرِ معَ
    # علامةٍ صريحةٍ، لا كتمانُ أنَّ شيئاً لم يصلْ.
    digest="${digest:0:$(( text_max - 24 ))}… (بُترَ النصُّ)"
fi

# ===== الحكمُ =====
level="info"
notes=""
if [ "$leak_rows" -ge "$leak_crit" ]; then
    level="critical"
    notes="${notes}صحوٌ انكسرَ: ${leak_rows} قيمةً سرٍّ مكشوفةً في Details. "
fi
if [ "$sens_blank" -ge "$sens_blank_crit" ]; then
    level="critical"
    notes="${notes}كشفٌ أو تغييرُ سرٍّ بلا اسمٍ (${sens_blank}). "
fi
if [ "$level" != "critical" ]; then
    if [ "$unattributed" -ge "$unattr_warn" ]; then
        level="warning"; notes="${notes}${unattributed} سطراً يدويّاً بلا اسمٍ. "
    fi
    if [ $(( denied_count + unauth_count )) -ge "$denied_warn" ]; then
        level="warning"; notes="${notes}${denied_count} رفضاً و${unauth_count} غيرُ مُصادَقٍ عليه في النافذةِ. "
    fi
    if [ "$login_bad" -ge "$login_fail_warn" ]; then
        level="warning"; notes="${notes}${login_bad} محاولةَ دخولٍ فاشلةً. "
    fi
    if [ "$silent_days" -ge "$silent_warn" ]; then
        level="warning"; notes="${notes}${silent_days} يوماً بلا كتابةٍ يدويّةٍ — اللوحةُ استُخدِمَتْ أم كاتبُ التدقيقِ صامتٌ؟. "
    fi
    if [ -n "$unknown_outcome_list" ]; then
        level="warning"; notes="${notes}قيمةُ Outcome خارجَ العقدِ: ${unknown_outcome_list}. "
    fi
fi

case "$level" in
    critical) code=2 ;;
    warning) code=1 ;;
    *) code=0 ;;
esac

printf '%s\n' "$digest"
if [ -n "$notes" ]; then
    printf '\n%s: %s\n' "$level" "$notes" >&2
fi

if [ "$emit" = "1" ]; then
    exit "$code"
fi

if [ "$notify" = "1" ]; then
    printf '%s' "$digest" | bash "$HERE/notify-wa.sh" "$level" >/dev/null 2>&1 \
        || echo "لم يبلغِ الإنذارُ جسرَ واتسابَ: المراجعةُ لم تصلْ أحداً." >&2
fi

exit "$code"
