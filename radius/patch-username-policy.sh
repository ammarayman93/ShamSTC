#!/bin/sh
set -eu

fail() {
    printf '%s\n' "$1" >&2
    exit 1
}

[ "$#" -eq 1 ] || fail 'الاستخدام: مرّر مسار ملف سياسة أسماء المستخدمين فقط.'
filter=$1
case $filter in -*) filter=./$filter ;; esac
[ -f "$filter" ] && [ ! -L "$filter" ] && [ -r "$filter" ] ||
    fail 'ملف السياسة غير صالح أو غير قابل للقراءة.'

temporary=$(mktemp "${filter}.XXXXXX") || fail 'تعذّر إنشاء ملف مؤقت بجوار السياسة.'
trap 'rm -f "$temporary"' 0
trap 'exit 1' HUP INT TERM
cp -p "$filter" "$temporary"

# لا يُستبدل الأصل إلا بعد التحقق من الفرع كاملاً ومن تفرّده.
# يمنع BINMODE تحويل نهايات الأسطر تلقائياً في awk على ويندوز.
# قاعدتان تُطالان هنا، لا واحدة:
#   ١) لاحقة النطاق — الأصل يرفض كل اسم فيه «@» بلا نقطة، وأسماءُ اللوحةِ
#      «رقم@اسم_الحيّ» بلا نقطةٍ، فتُرفَض حزمٌ صحيحةٌ.
#   ٢) المسافة — الأصلُ يرفض أيَّ اسمٍ فيه مسافةٍ في أيِّ موضعٍ، وأسماءُ
#      مشتركين كُتبتْ بمسافةٍ في الحيّ («… Soq hall») فتُرفَض قبلَ أن تُقرأَ
#      كلمةُ المرورِ أصلاً. المسافةُ الداخليةُ لا تُخلُّ بشيءٍ، أمّا طرفا الاسمِ
#      فساحَةٌ انتحالٍ («user » مقابل «user»)، فالضيقُ إلى الطرفينِ لا الإسقاطُ.
if awk -v BINMODE=3 '
BEGIN {
    quote = sprintf("%c", 39)
    n = 2

    old_condition[1] = "if ((&User-Name =~ /@/) && (&User-Name !~ /@(.+)\\.(.+)$/))  {"
    new_condition[1] = "if (&User-Name =~ /@$/) {"
    old_message[1] = "&Module-Failure-Message += " quote "Rejected: Realm does not have at least one dot separator" quote
    new_message[1] = "&Module-Failure-Message += " quote "مرفوض: لاحقة النطاق فارغة" quote

    old_condition[2] = "if (&User-Name =~ / /) {"
    new_condition[2] = "if (&User-Name =~ /^[ ]|[ ]$/) {"
    old_message[2] = "&Module-Failure-Message += " quote "Rejected: User-Name contains whitespace" quote
    new_message[2] = "&Module-Failure-Message += " quote "مرفوض: اسم المستخدم يبدأ أو ينتهي بمسافة" quote

    for (i = 1; i <= n; i++) conditions[i] = 0
}
{
    lines[NR] = $0
    text = $0
    sub(/^[ \t]*/, "", text)
    sub(/[ \t]*$/, "", text)
    trimmed[NR] = text
    if (text == "filter_username {") {
        policies++
        policy_start = NR
    }
    if ($0 == "}" && policy_start && !policy_end) policy_end = NR
    for (i = 1; i <= n; i++) {
        if (text == old_condition[i] || text == new_condition[i]) {
            conditions[i]++
            condition_line[i] = NR
            patched[i] = (text == new_condition[i])
        }
        if (text == old_message[i] || text == new_message[i]) {
            messages[i]++
            message_line[i] = NR
            translated[i] = (text == new_message[i])
        }
    }
}
END {
    if (policies != 1) exit 1
    for (i = 1; i <= n; i++) {
        if (conditions[i] != 1 || messages[i] != 1 || patched[i] != translated[i] ||
            condition_line[i] <= policy_start || condition_line[i] + 5 >= policy_end ||
            message_line[i] != condition_line[i] + 2 ||
            trimmed[condition_line[i] + 1] != "update request {" ||
            trimmed[condition_line[i] + 3] != "}" ||
            trimmed[condition_line[i] + 4] != "reject" ||
            trimmed[condition_line[i] + 5] != "}") exit 1
    }

    all_patched = 1
    for (i = 1; i <= n; i++) if (!patched[i]) all_patched = 0
    # البنية المصححة تُقبل دون إعادة كتابة الملف.
    if (all_patched) exit 10

    for (i = 1; i <= NR; i++) {
        for (r = 1; r <= n; r++) {
            if (i == condition_line[r] || i == message_line[r]) {
                indent = lines[i]
                sub(/[^ \t].*$/, "", indent)
                lines[i] = indent (i == condition_line[r] ? new_condition[r] : new_message[r])
            }
        }
        print lines[i]
    }
}
' < "$filter" > "$temporary"; then
    mv -f "$temporary" "$filter"
else
    result=$?
    [ "$result" -eq 10 ] || fail 'توقيع سياسة أسماء المستخدمين غير متوافق؛ لم يُعدّل الأصل.'
fi
