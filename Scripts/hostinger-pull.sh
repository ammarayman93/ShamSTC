#!/usr/bin/env bash
# ============================================================================
# سحبُ قاعدةِ الإنتاجِ من سحابةِ Hostinger إلى هذا الجهاز (#158/#160).
#
# الوضعانِ مستقلانِ: الاكتشافُ يحتاجُ مفتاحَ API، والسحبُ يحتاجُ SSH فقط.
#
#   bash Scripts/hostinger-pull.sh                       # سيرفراتي + لقطاتُهم ونسخُهم (قراءةٌ فقط)
#   bash Scripts/hostinger-pull.sh --vps <id>            # تفاصيلُ سيرفرٍ واحد
#   bash Scripts/hostinger-pull.sh --dump root@IP        # mysqldump من السيرفر مضغوطاً إلى ./ ثم فحصُه
#   bash Scripts/hostinger-pull.sh --dump root@IP --db isp_system --compose /root/ShamSTC
#   bash Scripts/hostinger-pull.sh --pull root@IP:/root/backup.sql.gz   # سحبُ ملفٍّ جاهزٍ ثم فحصُه
#
# المفتاحُ من البيئةِ فقط، ولا يُكتبُ في ملفٍّ ولا في سجلِّ الأوامر:
#   HOSTINGER_API_TOKEN=...   (اللوحة ← API & Settings ← VPS، صلاحياتُ قراءة)
#   HOSTINGER_API_BASE=https://developers.hostinger.com/api/vps/v1   (افتراضيٌّ صحيح)
#
# السكربتُ لا يستدعي snapshot/restore ولا actions/* ولا أيَّ POST: الاسترجاعُ
# بلقطةٍ يمحو قرصَ السيرفرِ كلَّه، فهو قرارٌ يُتّخذُ في اللوحةِ بعينَين مفتوحتَين.
# كلُّ ما هنا GET أو scp أو ssh mysqldump --single-transaction (لا يقفلُ الجدول).
# ============================================================================
set -u

API_BASE="${HOSTINGER_API_BASE:-https://developers.hostinger.com/api/vps/v1}"
MODE="discover"
TARGET=""
VPS_ID=""
DB="${DB_NAME:-isp_system}"
COMPOSE_DIR="/root/ShamSTC"
TO_DIR="${HOME}/Downloads"

while [ $# -gt 0 ]; do
  case "$1" in
    --dump)  MODE="dump";  TARGET="${2:-}"; shift ;;
    --pull)  MODE="pull";  TARGET="${2:-}"; shift ;;
    --vps)   MODE="vps";   VPS_ID="${2:-}";  shift ;;
    --db)    DB="${2:-isp_system}"; shift ;;
    --compose) COMPOSE_DIR="${2:-/root/ShamSTC}"; shift ;;
    --to)    TO_DIR="${2:-$HOME/Downloads}"; shift ;;
    -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
    *) echo "؟ خيارٌ غيرُ معروف: $1 (انظر --help)"; exit 2 ;;
  esac
  shift
done

FAILS=0
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1"; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1"; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1"; FAILS=$((FAILS + 1)); }
head2(){ printf '\n\033[1m%s\033[0m\n' "$1"; }

mkdir -p "$TO_DIR" 2>/dev/null
HERE="$(cd "$(dirname "$0")/.." && pwd)"

# JSON غيرُ متوقّعِ الشكل؟ الباحثُ عن المفتاحِ يتحمّلُ result/data وقوائمَ عشيقة.
jrows() {
  python -c '
import sys, json
try:
    d = json.load(sys.stdin)
except Exception as e:
    sys.stderr.write("  ? ليس JSON: %s\n" % e); sys.exit(3)
rows = d
if isinstance(d, dict):
    rows = d.get("result")
    if rows is None:
        rows = d.get("data")
if isinstance(rows, dict):
    rows = [rows]
if not isinstance(rows, list):
    rows = []

def find(o, keys):
    if isinstance(o, dict):
        for k, v in o.items():
            if k in keys and isinstance(v, (str, int, float)):
                return v
        for v in o.values():
            r = find(v, keys)
            if r is not None:
                return r
    elif isinstance(o, list):
        for v in o:
            r = find(v, keys)
            if r is not None:
                return r
    return None

for r in rows:
    if not isinstance(r, dict):
        print("   %s" % r); continue
    print("   id=%s | %s | ip=%s | حالة=%s | %s | %s" % (
        find(r, {"id", "virtual_machine_id", "vm_id"}) or "?",
        find(r, {"name", "hostname", "label", "snapshot_name", "backup_name"}) or "-",
        find(r, {"ipv4", "ip", "ip_address", "address"}) or "-",
        find(r, {"state", "status", "operation", "active"}) or "-",
        find(r, {"plan", "os", "template", "city", "location", "country", "created_at", "date", "created"}) or "-",
        find(r, {"size", "disk_size", "memory", "ram"}) or ""))
' "$@"
}

# ============================================================================
case "$MODE" in
# ----------------------------------------------------------------------------
discover|vps)
  printf '\033[1mاستكشافُ سحابةِ Hostinger (قراءةٌ فقط)\033[0m\n'
  if [ -z "${HOSTINGER_API_TOKEN:-}" ]; then
    bad "HOSTINGER_API_TOKEN غيرُ موجودٍ في البيئة"
    echo "   خيارٌ أسرعُ بلا مفتاح: افتحِ اللوحةَ بيدِك — VPS ← Manage ← Backups & Monitoring"
    echo "   وإن أردتَ السكربتَ: اللوحة ← API & Settings ← Add API token (نطاقُ VPS)، ثم:"
    echo "     export HOSTINGER_API_TOKEN=<المفتاحُ الذي يظهرُ مرةً واحدة>"
    exit 1
  fi
  command -v curl >/dev/null 2>&1 || { bad "curl غيرُ مثبتة"; exit 1; }

  api() {
    curl -sS --max-time 45 -H "Authorization: Bearer $HOSTINGER_API_TOKEN" \
         -H "accept: application/json" -w '\n%{http_code}' "$API_BASE$1"
  }
  get() {
    # التحذيرُ إلى stderr وإلا ابتلعَهُ $( ) الذي يجمعُ الجسمَ.
    resp="$(api "$1")"; code="${resp##*$'\n'}"; body="${resp%$'\n'*}"
    if [ "$code" != 200 ]; then
      printf '  \033[33m!\033[0m %s → HTTP %s: %s\n' "$1" "$code" "$(printf '%s' "$body" | head -c 200)" >&2
      return 1
    fi
    printf '%s' "$body"
  }

  if [ "$MODE" = vps ] && [ -n "$VPS_ID" ]; then
    IDS="$VPS_ID"
  else
    head2 "1) السيرفراتُ على الحساب"
    raw="$(get /virtual-machines)" || exit 1
    printf '%s\n' "$raw" | jrows
    IDS="$(printf '%s' "$raw" | python -c '
import sys, json
d = json.load(sys.stdin)
rows = d.get("result") if isinstance(d, dict) else d
for r in rows or []:
    if isinstance(r, dict):
        v = r.get("id")
        if v is None:
            for k in ("virtual_machine_id", "vm_id"):
                if r.get(k) is not None:
                    v = r[k]; break
        if v is not None:
            print(v)
' 2>/dev/null)"
    [ -n "$IDS" ] || warn "لا سيرفراتٍ على هذا المفتاحِ — راجعْ نطاقَ المفتاحِ في اللوحة"
  fi

  for id in $IDS; do
    head2 "سيرفرٌ $id"
    get "/virtual-machines/$id" | jrows
    head2 "  اللقطاتُ (snapshot)"
    get "/virtual-machines/$id/snapshot" | jrows
    head2 "  النسخُ الدوريةُ (backups)"
    get "/virtual-machines/$id/backups" | jrows
  done

  printf '\n'
  echo "  ماذا بعد؟"
  echo "  أ) السيرفرُ القديمُ ما زال يعملَ أو أُعيدَ تشغيله:  bash Scripts/hostinger-pull.sh --dump root@IP"
  echo "  ب) لقطةٌ فقط في اللوحة: استرجعْها على السيرفرِ الجديدِ من اللوحةِ بنفسِك (تمحو قرصَه)،"
  echo "     ثمّ مباشرةً --dump لتثبيتِ أنّ البياناتِ خرجتْ قبلَ أن تُعيدَ تركيبَ التطبيق."
  echo "  ج) ملفٌّ نُزِّلَ من اللوحةِ أو من Drive:      bash Scripts/hostinger-pull.sh --pull root@IP:/path/backup.sql.gz"
  echo "  د) وصلَ الملفُ إلى الجهازِ بأيِّ طريقة:       bash Scripts/dump-check.sh <الملف> --import"
  ;;
# ----------------------------------------------------------------------------
dump)
  [ -n "$TARGET" ] || { bad "--dump يحتاج user@host"; exit 2; }
  printf '\033[1mسحبُ نسخةٍ حيّةٍ من %s\033[0m\n' "$TARGET"
  command -v ssh >/dev/null 2>&1 || { bad "ssh غيرُ متاح"; exit 1; }
  if ! ssh -o BatchMode=yes -o ConnectTimeout=12 "$TARGET" 'echo ok' >/dev/null 2>&1; then
    bad "لا دخولَ SSH بمفتاحٍ إلى $TARGET — أضِف المفتاحَ أو جرّبْ --pull على ملفٍ جاهز"
    exit 1
  fi
  ok "SSH يعمل"
  STAMP="$(date +%Y%m%d_%H%M%S)"
  OUT="$TO_DIR/shamstc_from_cloud_$STAMP.sql.gz"
  case "$DB" in
    *[!A-Za-z0-9_]*) bad "اسمُ قاعدةٍ غيرُ مقبولٍ للأمرِ عن بُعد: $DB"; exit 1 ;;
  esac
  # سرُّ القاعدةِ لا يغادرُ السيرفرَ ولا يدخلُ سطرَ أوامرِكم عندَنا: يُقرأُ من بيئةِ
  # حاويةِ mysql نفسِها (MYSQL_ROOT_PASSWORD وضعُها compose)، و--single-transaction
  # لا يقفلُ جداولِ InnoDB فلا يتعطّلُ الدخولُ أثناءَ النسخ.
  printf '  … أُنسخُ الآنَ إلى %s (لا يكتبُ شيئاً على السيرفر)\n' "$OUT"
  R_OK=0
  if ssh "$TARGET" "cd $COMPOSE_DIR && docker compose exec -T mysql sh -c 'MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysqldump -h127.0.0.1 -uroot --single-transaction --routines --triggers --default-character-set=utf8mb4 --databases $DB'" | gzip >"$OUT"; then
    R_OK=1
  fi
  if [ ! -s "$OUT" ] || ! gzip -t "$OUT" 2>/dev/null; then
    warn "نسخُ الحاويةِ لم يُخرجْ شيئاً — أُجرّبُ mysqldump من السيرفرِ نفسِه"
    rm -f "$OUT"
    if ssh "$TARGET" "set -a; . ./.env 2>/dev/null; set +a; MYSQL_PWD=\"\$DB_ROOT_PASSWORD\" mysqldump -h127.0.0.1 -uroot --single-transaction --routines --triggers --default-character-set=utf8mb4 --databases $DB" | gzip >"$OUT"; then
      R_OK=1
    fi
  fi
  # على مضيفٍ سُندِبَ حجمُه بمفتاحٍ مختلفٍ عن .env يُرفضُ root بالرمزِ 1045 وإن كانتْ
  # صحّةُ الحاويةِ خضراء (mysqladmin ping ينجحُ حتى مع رفضِ الدخول). مستخدمُ التطبيقِ
  # يملكُ القاعدةَ كلَّها فيكفي للنسخِ، وحاويةُ mysql تحملُ اسمه وسرَّه في بيئتِها أصلاً،
  # فلا يخرجُ سرٌّ في سطرِ الأوامرِ لا هنا ولا هناك.
  if [ ! -s "$OUT" ] || ! gzip -t "$OUT" 2>/dev/null; then
    warn "نسخُ root مرفوضٌ على هذا المضيفِ — أُجرّبُ مستخدمَ التطبيقِ داخلَ حاويةِ mysql"
    rm -f "$OUT"
    if ssh "$TARGET" "cd $COMPOSE_DIR && docker compose exec -T mysql sh -c 'MYSQL_PWD=\"\$MYSQL_PASSWORD\" mysqldump -h127.0.0.1 -u\"\$MYSQL_USER\" --single-transaction --routines --triggers --default-character-set=utf8mb4 --databases $DB'" | gzip >"$OUT"; then
      R_OK=1
    fi
  fi
  if [ -s "$OUT" ] && gzip -t "$OUT" 2>/dev/null; then
    ok "الملفُ سليمٌ ($(wc -c <"$OUT" | tr -d ' ') بايت)"
    gunzip -c "$OUT" | tail -n 5 | grep -q 'Dump completed' \
      && ok "مختومٌ بـ Dump completed" \
      || bad "الملفُ مقطوعٌ — انقطعَ النقلُ أو فشلَ mysqldump على السيرفرِ (راجعْ --compose و--db)"
    bash "$HERE/Scripts/dump-check.sh" "$OUT"
    printf '  الملفُ على جهازِك: %s\n' "$OUT"
    printf '  ولِاستيرادِهِ في قاعدةٍ رميَّةٍ وعدٌّ دقيق:  bash Scripts/dump-check.sh %s --import\n' "$OUT"
  else
    rm -f "$OUT" 2>/dev/null
    bad "لم يخرجْ شيءٌ من السيرفرِ — تحقّقْ من $COMPOSE_DIR ومن اسمِ القاعدةِ ($DB) ومن أن الحاويةَ اسمُها mysql"
  fi
  ;;
# ----------------------------------------------------------------------------
pull)
  [ -n "$TARGET" ] || { bad "--pull يحتاج user@host:/path/file"; exit 2; }
  case "$TARGET" in
    *:*) : ;;
    *) bad "--pull يريدُ صيغةَ user@host:/path/backup.sql.gz"; exit 2 ;;
  esac
  printf '\033[1mسحبُ ملفٍّ من %s\033[0m\n' "$TARGET"
  NAME="$(basename "${TARGET#*:}")"
  DEST="$TO_DIR/$NAME"
  command -v scp >/dev/null 2>&1 || { bad "scp غيرُ متاح"; exit 1; }
  if scp -o BatchMode=yes -C "$TARGET" "$DEST"; then
    ok "نُزِّلَ إلى $DEST ($(wc -c <"$DEST" | tr -d ' ') بايت)"
    bash "$HERE/Scripts/dump-check.sh" "$DEST"
  else
    bad "فشلَ scp — إن كانَ الملفُ في سحابةِ Drive فاستخدمْ Scripts/drive-setup.sh، وإن كانَ في اللوحةِ فنزّلْه بيدِك من Files"
  fi
  ;;
esac

printf '\n'
if [ "$FAILS" -gt 0 ]; then printf '\033[31m✗ %s حاجز.\033[0m\n' "$FAILS"; exit 1; fi
printf '\033[32m✓ انتهى السحبُ/الاكتشافُ بلا أخطاء.\033[0m\n'
