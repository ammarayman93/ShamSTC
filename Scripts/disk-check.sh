#!/usr/bin/env bash
# ============================================================================
# فحصُ مساحةِ القرصِ وعقدِ inodes — البندُ 3.5 من الدفعةِ الثالثةِ (#253)
#
# الاستخدام:
#   bash Scripts/disk-check.sh                      # قرصُ / كما تراهُ MySQL والنسخُ
#   DISK_PATH=/var/lib/docker bash Scripts/disk-check.sh
#   WA_NOTIFY=0 bash Scripts/disk-check.sh --top    # قياسٌ محليٌّ مع أكبرِ ساكنٍ
#
# القرصُ الممتلئُ لا يرسلُ تنبيهاً: يتعثّرُ النسخُ أولاً بصمتٍ، ثم يمتلئُ binlog،
# ثم تُغلقُ MySQL بابَها بكسرٍ في الكتابةِ، ثم يسقطُ الراديوسُ فيرفضُ كلُّ مشتركٍ
# اتصالَهُ. كلُّ ذلكَ يبدو للمشتركِ «إنترنتٌ واقعةٌ»، ولا يبدو للمشغّلِ قرصاً.
#
# وعقدُ inodes مَعنيٌّ لا أقلَّ: تسعونَ بالمئةَ من مساحةٍ حرةٍ تكفي، ومئةُ ألفِ ملفٍ
# صغيرٍ (لقطاتُ نسخٍ قديمةٍ) يملأُ العقدَ والقرصُ فارغٌ ظاهريّاً — امتلاءُ inodes يمنعُ
# الكتابةَ كما تمنعُها المساحةُ، وهو أقلُّ ما يُفحصُ عادةً.
#
# السقفانِ قرارُ مشغّلٍ: DISK_WARN_PERCENT (80) للتنظيفِ الهادئِ، وDISK_CRIT_PERCENT
# (90) حين لا يبقى مجالٌ لقرارٍ. لا يحذفُ هذا السكربتُ شيئاً أبداً: هو عينٌ لا يدٌ —
# ما يُحذفُ يُختارُ في docs/runbooks/backup-restore.md لا من cron.
#
# الخروجُ: 0 سليمٌ، 1 تحذيرٌ، 2 حرجٌ، 3 لم يُقرأِ القرصُ.
# ============================================================================
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
disk_path="${DISK_PATH:-/}"
warn="${DISK_WARN_PERCENT:-80}"
crit="${DISK_CRIT_PERCENT:-90}"
inode_warn="${INODE_WARN_PERCENT:-85}"
notify="${WA_NOTIFY:-1}"
show_top=0

while [ $# -gt 0 ]; do
    case "$1" in
        --path) disk_path="${2:-}"; shift 2 ;;
        --path=*) disk_path="${1#*=}"; shift ;;
        --warn) warn="${2:-}"; shift 2 ;;
        --crit) crit="${2:-}"; shift 2 ;;
        --top) show_top=1; shift ;;
        --no-notify) notify=0; shift ;;
        -h|--help) sed -n '2,26p' "$0"; exit 0 ;;
        *) echo "خيارٌ غيرُ معروفٍ: $1" >&2; exit 3 ;;
    esac
done

if [ ! -d "$disk_path" ]; then
    echo "المسارُ «$disk_path» ليس دليلاً — لا قرصَ يُفحصُ." >&2
    exit 3
fi

used="$(df -P "$disk_path" 2>/dev/null | awk 'NR==2 {print $5}' | tr -dc '0-9')"
avail="$(df -hP "$disk_path" 2>/dev/null | awk 'NR==2 {print $4}')"
ino="$(df -Pi "$disk_path" 2>/dev/null | awk 'NR==2 {print $5}' | tr -dc '0-9')"

if [ -z "$used" ] || [ -z "$avail" ]; then
    echo "لم يُجِبْ df عن «$disk_path» — لا قياسَ." >&2
    exit 3
fi

if [ "$show_top" = "1" ]; then
    echo "أكبرُ خمسةِ ساكنينَ تحتَ $disk_path (قد يستغرقُ دقيقةً):"
    du -xsh "$disk_path"/* 2>/dev/null | sort -rh | head -5
fi

level=""
if [ "$used" -ge "$crit" ]; then
    level="critical"
elif [ "$used" -ge "$warn" ]; then
    level="warning"
fi
# العقدُ يُرفِعُ الخطرَ ولا يُخفِضُهُ: تسعونَ بالمئةَ مساحةً حرةً لا تنفعُ مع عقدٍ مليانٍ.
if [ -n "$ino" ]; then
    if [ "$ino" -ge 95 ]; then
        level="critical"
    elif [ "$ino" -ge "$inode_warn" ] && [ -z "$level" ]; then
        level="warning"
    fi
fi

msg="قرصُ $disk_path: ${used}% مستعملٌ، المتبقّي ${avail}، وعقدُ inodes ${ino:-غيرُ معروفٍ}."

if [ -z "$level" ]; then
    echo "✓ $msg  (سقفُ التحذيرِ ${warn}%، الحرجُ ${crit}%، inodes ${inode_warn}%)"
    exit 0
fi

echo "! $level: $msg" >&2
if [ "$notify" != "0" ]; then
    bash "$HERE/notify-wa.sh" "$level" "$msg" >/dev/null 2>&1 || echo "لم يبلغِ الإنذارُ جسرَ واتسابَ." >&2
fi
[ "$level" = "critical" ] && exit 2
exit 1
