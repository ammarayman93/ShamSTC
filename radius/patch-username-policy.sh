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
if awk -v BINMODE=3 '
BEGIN {
    quote = sprintf("%c", 39)
    old_condition = "if ((&User-Name =~ /@/) && (&User-Name !~ /@(.+)\\.(.+)$/))  {"
    new_condition = "if (&User-Name =~ /@$/) {"
    old_message = "&Module-Failure-Message += " quote "Rejected: Realm does not have at least one dot separator" quote
    new_message = "&Module-Failure-Message += " quote "مرفوض: لاحقة النطاق فارغة" quote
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
    if (text == old_condition || text == new_condition) {
        conditions++
        condition_line = NR
        patched = (text == new_condition)
    }
    if (text == old_message || text == new_message) {
        messages++
        message_line = NR
        translated = (text == new_message)
    }
}
END {
    if (policies != 1 || conditions != 1 || messages != 1 || patched != translated ||
        condition_line <= policy_start || condition_line + 5 >= policy_end ||
        message_line != condition_line + 2 ||
        trimmed[condition_line + 1] != "update request {" ||
        trimmed[condition_line + 3] != "}" ||
        trimmed[condition_line + 4] != "reject" ||
        trimmed[condition_line + 5] != "}") exit 1

    # البنية المصححة تُقبل دون إعادة كتابة الملف.
    if (patched) exit 10
    for (i = 1; i <= NR; i++) {
        if (i == condition_line || i == message_line) {
            indent = lines[i]
            sub(/[^ \t].*$/, "", indent)
            lines[i] = indent (i == condition_line ? new_condition : new_message)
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
