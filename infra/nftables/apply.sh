#!/usr/bin/env bash
# ============================================================================
# تثبيتُ حواجزِ ShamSTC على nftables — وإيقاظُها عندَ كلِّ إقلاعٍ لا مرةً واحدة.
#
# الاستخدامُ على السيرفر، من جذرِ المستودع:
#   bash infra/nftables/apply.sh            # طبّق الحواجزَ الآن
#   bash infra/nftables/apply.sh --boot     # طبّق + وحدةُ systemd تُعيدُ القيام
#   bash infra/nftables/apply.sh --check     # تقريرٌ عمّا حيٌّ وما ناقصٌ (لا يلمسُ)
#   bash infra/nftables/apply.sh --dry       # اطبع ما سيُطبَّقُ فقط (لا يلمسُ)
#
# لماذا لا nftables.service نفسُها؟ قِيستِ الحالةُ (2026-12-09):
#   • systemctl is-enabled nftables → disabled، فالحواجزُ الموجودةُ حيّةً في
#     الذاكرةِ تُمسحُ كلُّها عندَ أولِ إعادةِ تشغيلٍ للسيرفرِ — وتنفتحُ 1812/1813
#     على الإنترنتِ في اليومِ الذي يُفترَضُ فيه أن تكونَ الجلسةُ محاولةَ دخولٍ لا باباً.
#   • /etc/nftables.conf على Debian هو الملفُ الافتراضيُّ ويبدأُ بـ «flush ruleset».
#     تفعيلُ خدمتِها كما هي كان سيمسحُ سلاسلَ دوكر عندَ كلِ إقلاعٍ (ومرّةٍ عندَ
#     reload) فتتوقّفُ الشبكةُ عن الحاوياتِ كلِّها. لا يُمسُّ ما لا نملكُه: جدولُ
#     nat وجدولُ filter يكتبُهما دوكرُ نفسُه، ولا flush هنا إطلاقاً.
#
# لماذا تُعادُ المحاولةُ عندَ الفشل؟ لأنَّ قاعدةَ «iif "wg0"» ترفضُها nft نفسُها
# إن لم تكنِ الواجهةُ موجودةً بعدُ (قِيست: Error: Interface does not exist).
# النفقَ ترفعُهُ حاويةٌ، فترتيبُ الإقلاعِ يسبقُها أحياناً — والمُخرجُ أن تفشلَ
# الوحدةُ وتعيدَ كلَّ عشرِ ثوانٍ حتى يقومَ النفقُ، لا أن يقومَ حاجزٌ أنقصُ
# ممّا كُتبَ في الملفِ ويصمت.
# ============================================================================
set -u

HERE="$(cd "$(dirname "$0")" && pwd)"
MODE="apply"
[ "${1:-}" = "--check" ] && MODE="check"
[ "${1:-}" = "--boot" ] && MODE="boot"
[ "${1:-}" = "--dry" ] && MODE="dry"
[ $# -gt 1 ] && { echo "؟ خيارٌ واحدٌ فقط: --check أو --boot أو --dry"; exit 2; }

NET="${SHAMSTC_NETWORK:-shamstc_isp_network}"
UNIT_NAME="shamstc-nftables"
UNIT_PATH="/etc/systemd/system/${UNIT_NAME}.service"

# رسائلُ الحالةِ إلى stderr: stdout هنا نصٌّ يُبنى (قواعدُ nft وعناوينُ القائمةِ)،
# فلو مُزجَتِ الرسالةُ بهِ لدخلتِ الرسالةُ نفسها في ملفِّ القواعدِ.
ok()   { printf '  \033[32m✓\033[0m %s\n' "$1" >&2; }
warn() { printf '  \033[33m!\033[0m %s\n' "$1" >&2; }
bad()  { printf '  \033[31m✗\033[0m %s\n' "$1" >&2; }

ENV_FILE="${ENV_FILE:-$(dirname "$HERE")/../.env}"

# قراءةُ مفتاحٍ من .env دونَ تنفيذِ الملفِ (قد يحملُ أوامرَ): awk يفصلُ القيمةَ عن
# التعليقِ ويفكُّ الاقتباسَ — لا source ولا eval، فسرٌّ في الجوارِ لا يُنفَّذُ ليُقرأَ.
env_get() {
    [ -f "$ENV_FILE" ] || return 1
    awk -v key="$1" '
        BEGIN { sq = sprintf("%c", 39); found = 0; value = "" }
        {
            line = $0
            sub(/^[[:space:]]+/, "", line)
            if (line !~ ("^" key "=")) next
            sub("^" key "=", "", line)
            sub(/[[:space:]]+$/, "", line)
            if (substr(line, 1, 1) == "\"") { sub(/^"/, "", line); sub(/".*$/, "", line) }
            else if (substr(line, 1, 1) == sq) { sub("^" sq, "", line); sub(sq ".*$", "", line) }
            else { sub(/[[:space:]]+#.*$/, "", line); sub(/[[:space:]]+$/, "", line) }
            value = line; found = 1
        }
        END { if (found) print value }
    ' "$ENV_FILE"
}

# عناوينُ apply.sh المسموحُ لها بالوصولِ إلى 1812 من الإنترنتِ: أسماءُ قائمةٍ
# فارغةِ في radius_guard.nft يملؤها apply.sh من هنا. الرموزُ ذاتُها تُقَبَلُ مفصولةً
# بمسافةٍ أو فاصلةٍ، ولا يُقبَلُ منها مدىً (سلاش) لأنَّ مجموعةَ ipv4_addr بلا
# flags interval لا تحمِلُهُ — فمن كتبَ 203.0.113.0/24 هنا يريدُ شيئاً لا يقرؤُهُ الحارس.
wan_clients() {
    local raw tok o good
    raw="$(env_get RADIUS_WAN_CLIENTS 2>/dev/null)" || return 0
    [ -n "${raw:-}" ] || return 0
    for tok in ${raw//,/ }; do
        [ "$tok" != "#" ] || break
        case "$tok" in
            */*) warn "RADIUS_WAN_CLIENTS: «$tok» مدىً لا عنواناً — تخطّيتُهُ (الحارسُ يقبلُ عناوينَ مفردةً فقط)"; continue ;;
            *:*) warn "RADIUS_WAN_CLIENTS: «$tok» عنوانٌ سادسٌ — تخطّيتُهُ (جدولُ ipv6 منفصلٌ بسياسةِ إسكاتٍ)"; continue ;;
        esac
        good=1
        if [[ ! "$tok" =~ ^[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}$ ]]; then
            good=0
        else
            for o in ${tok//./ }; do
                [ "$o" -le 255 ] 2>/dev/null || good=0
            done
        fi
        if [ "$good" = 1 ]; then
            printf '%s\n' "$tok"
        else
            warn "RADIUS_WAN_CLIENTS: «$tok» ليس عنواناً رباعياً صحيحاً — تخطّيتُهُ"
        fi
    done
}

# نصُّ الحارسِ بعدَ حقنِ العناصرِ: السطرُ الناسخُ في radius_guard.nft يتحوَّلُ إلى
# elements = { … } عندَ وجودِ قائمةٍ، ويسقطُ إن لم تكنْ. الحقنُ نصيٌّ لا nft add element،
# لأنَّ العناصرَ تُرادُ داخلَ العمليةِ الواحدةِ التي تُنشئُ الجدولَ — لا بعدها بنصفِ ثانيةٍ.
guard_file() {
    local joined
    joined="$(wan_clients | tr '\n' ',' | sed 's/,*$//; s/,/, /g')"
    awk -v el="$joined" '
        /@WAN_ELEMENTS@/ {
            if (el != "") printf "        elements = { %s }\n", el
            next
        }
        { print }
    ' "$HERE/radius_guard.nft"
}

report_wan() {
    local want live
    want="$(wan_clients | tr '\n' ' ')"
    live="$(nft list set ip radius_guard radius_wan_clients 2>/dev/null | tr -d '\n' | sed 's/.*elements = {//; s/}.*//; s/[[:space:]]//g')"
    if [ -z "${want// /}" ] && [ -z "${live// /}" ]; then
        ok 'radius_wan_clients فارغةٌ: النفقُ والعناوينُ الخاصةُ وحدَها تُسمَعُ (لا RADIUS_WAN_CLIENTS في .env)'
    elif [ -z "$live" ]; then
        if [ -z "${want// /}" ]; then
            ok 'لا عنوانَ عاماً في القائمةِ — الحارسُ لا يسمعُ من الإنترنتِ أحداً'
        else
            bad "في .env: ${want} — والمجموعةُ الحيّةُ فارغةٌ: الحارسُ يردُّ هذا الراوترَ الآن"
        fi
    else
        ok "عناصرُ المجموعةِ العامّةِ حيّةٌ: ${live//,/ }"
        [ -z "${want// /}" ] && warn 'عناصرُ حيّةٌ مع قائمةٍ فارغةٍ في .env — أُضيفتْ يدوياً أو من .env قديم'
    fi
}

have_docker=0
command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1 && have_docker=1

# ── جدولُ المنافذِ المطبوعةِ على الحلقةِ المحليّة ─────────────────────────────
# دوكرُ يتجاوزُ سلسلةَ INPUT عندَ المنافذِ المنشورةِ (يقفزُ من PREROUTING إلى
# الحاويةِ مباشرةً)، فعبارةُ «127.0.0.1» في compose وحدها لا تكفي حاجزاً: أيُّ
# حاويةٍ أخرى على المضيفِ تقدرُ أن تقرعَ 3309 أو 5000 من جوارِها. هذا الجدولُ
# يولّدُ من docker نفسِهِ لا من ملفٍ ثابت، فعنوانُ حاويةٍ تغيّرَ بعدَ إعادةِ
# إنشاءٍ لا يتركُ قاعدةً يتيمةً تحكمُ على جارٍ جديدٍ بالخطأ.
raw_ip_rules() {
    [ "$have_docker" = 1 ] || return 1
    local n net net_id bridge ip seen
    seen=""
    for n in $(docker ps --format '{{.Names}}' 2>/dev/null); do
        # كلُّ شبكاتِ كلِّ حاويةٍ عاملةٍ، لا شبكةَ المركّبِ وحدَها: القواعدُ الحيّةُ
        # اليومَ تحملُ جسورَ docker0 أيضاً، ومن يولّدْ نصفَها يفتحُ نصفَها.
        while read -r net ip; do
            [ -n "${net:-}" ] || continue
            # «invalid IP» نصٌّ يطبعُهُ docker نفسه للحاويةِ بلا عنوانٍ على هذه الشبكةِ
            # (host-network مثلاً)، فتمريرُهُ يبني قاعدةً ترفضُها nft — والقائمةُ كلُّها
            # عمليةٌ واحدةٌ، أي سطرٌ ميتٌ يُبطِلُ الحارسَ كلَّهُ.
            [[ "$ip" =~ ^[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}$ ]] || continue
            case "$seen" in *"|$net $ip|"*) continue ;; esac
            seen="$seen|$net $ip|"
            net_id="$(docker network inspect "$net" --format '{{.Id}}' 2>/dev/null)" || continue
            [ -n "$net_id" ] || continue
            bridge="$(docker network inspect "$net" --format '{{index .Options "com.docker.network.bridge.name"}}' 2>/dev/null)"
            [ -n "${bridge:-}" ] && [ "$bridge" != "<no value>" ] || bridge="br-$(printf '%s' "$net_id" | cut -c1-12)"
            printf '    ip daddr %s iifname != "%s" counter drop comment "shamstc-internal-only"\n' "$ip" "$bridge"
        done < <(docker inspect "$n" --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{.IPAddress}}{{"\n"}}{{end}}' 2>/dev/null)
    done
}

# الملفُّ كلُّهُ عمليةٌ واحدةٌ عندَ nft -f: حذفُ جداولِنا ثمَّ إنشاؤها ثمَّ حقنُ
# عناصرِ القائمةِ العامّةِ — فلا تنفتحَ 1812 في لحظةٍ بينَ حذفٍ وإنشاءٍ، ولا يقومَ
# نصفُ الحارسِ إن فشلَ نصفُهُ. الحذفُ مشروطٌ بوجودِ الجدولِ: nft يرفضُ حذفَ مفقودٍ
# ويُبطِلُ العمليةَ كلَّها، والحارسُ أولَ مرةٍ ليس موجوداً بطبيعةِ الحالِ.
combined() {
    local raw_ok=1
    nft list table ip radius_guard >/dev/null 2>&1 && printf 'delete table ip radius_guard\n'
    nft list table ip6 radius_guard >/dev/null 2>&1 && printf 'delete table ip6 radius_guard\n'
    if nft list table ip raw 2>/dev/null | grep -q 'chain DOCKER'; then
        warn 'جدولُ ip raw فيه سلاسلُ دوكر: لن يُمسَّ — طُبِّقَ حارسُ RADIUS وحدَهُ'
        raw_ok=0
    else
        nft list table ip raw >/dev/null 2>&1 && printf 'delete table ip raw\n'
    fi
    guard_file
    printf '\n'
    if [ "$raw_ok" = 1 ]; then
        local raw
        raw="$(raw_ip_rules)"
        if [ -n "$raw" ]; then
            printf 'table ip raw {\n  chain PREROUTING {\n    type filter hook prerouting priority raw; policy accept;\n'
            printf '    # عناوينُ الحاوياتِ لا تُبلَغُ إلا من جسرها — لا من docker0 ولا من wg0.\n'
            printf '%s\n' "$raw"
            printf '    # منافذُ مطبوعةٌ على 127.0.0.1 في compose: لا تُقرَعُ من واجهةٍ خارجَ الحلقة.\n'
            for n in $(docker ps --format '{{.Names}}' 2>/dev/null); do
                ports="$(docker port "$n" 2>/dev/null | grep -oE '127\.0\.0\.1:[0-9]+' | cut -d: -f2 | sort -un)"
                for ip in $ports; do
                    printf '    ip daddr 127.0.0.1 iifname != "lo" tcp dport %s counter drop comment "shamstc-loopback-only"\n' "$ip"
                done
            done
            printf '  }\n}\n'
        else
            printf '# لا docker مقروءٌ الآن: جدولُ raw لم يُولَّدْ، والحواجزُ الأُخرى تعملُ.\n' >&2
        fi
    fi
}

check_only() {
    printf 'الحالةُ الحيّةُ:\n'
    if nft list table ip radius_guard >/dev/null 2>&1; then
        ok 'جدولُ ip radius_guard قائم'
        nft list table ip radius_guard | sed 's/^/    /'
    else
        bad 'جدولُ ip radius_guard مفقودٌ — RADIUS مكشوفٌ على الإنترنتِ العامِّ الآن'
    fi
    if nft list table ip6 radius_guard >/dev/null 2>&1; then
        ok 'جدولُ ip6 radius_guard قائم'
    else
        bad 'جدولُ ip6 radius_guard مفقودٌ'
    fi
    if nft list table ip raw >/dev/null 2>&1; then
        ok 'جدولُ ip raw قائم'
    else
        warn 'جدولُ ip raw غيرُ قائم — المنافذُ المطبوعةُ محليّاً بلا حاجزٍ داخليّ'
    fi
    printf '\nالقائمةُ العامّةُ (من .env لا من المستودعِ):\n'
    report_wan

    printf '\nالإقلاعُ:\n'
    if command -v systemctl >/dev/null 2>&1 && [ "$(systemctl is-enabled "$UNIT_NAME" 2>/dev/null)" = "enabled" ]; then
        ok "وحدةُ $UNIT_NAME مثبّتةٌ وتقومُ معَ الإقلاع"
    else
        bad "لا وحدةَ $UNIT_NAME — كلُّ ما فوقَهُ يُمسحُ عندَ أولِ إعادةِ تشغيل"
    fi
    if [ -f /etc/nftables.conf ]; then
        grep -q 'flush ruleset' /etc/nftables.conf \
            && warn '/etc/nftables.conf ما يزالُ يبدأُ بـ flush ruleset — لا تُفعّلْ nftables.service كما هي' \
            || ok '/etc/nftables.conf لا يمسحُ قواعدَ دوكر'
    fi
}

apply_now() {
    local tmp
    tmp="$(mktemp /tmp/shamstc-nft.XXXXXX)"
    if ! combined > "$tmp"; then
        rm -f "$tmp"; return 1
    fi
    if ! nft -c -f "$tmp" 2>/dev/null; then
        bad 'الملفُ المجمّعُ مرفوضٌ من nft نفسِها — لم يُمسَّ شيء:'
        nft -c -f "$tmp" 2>&1 | sed 's/^/    /'
        rm -f "$tmp"; return 1
    fi
    # نسخةٌ قبلَ اللمسِ: حذفُ جدولٍ سهواً يُستردُّ منها، ولا شيءَ يُعادُ تشغيلُه.
    nft list ruleset > "/root/nftables-before-$(date +%Y%m%d_%H%M%S).nft" 2>/dev/null \
        && ok 'نُسختِ القاعدةُ الحيّةُ إلى /root قبلَ التغيير'
    # أمرٌ واحدٌ: إن رفضَ nft سطراً سقطتِ العمليةُ كلُّها ولم يبقَ نصفُ حاجزٍ في الجوارِ.
    if ! nft -f "$tmp"; then
        bad 'فشلَ التطبيقُ — لم يُنفَّذْ من الملفِ شيءٌ (عمليةٌ واحدةٌ لا نصفَها)'
        rm -f "$tmp"; return 1
    fi
    rm -f "$tmp"
    ok 'radius_guard (v4+v6) قائمٌ من عمليةٍ واحدةٍ لا نافذةَ بينَ حذفٍ وخلقٍ'
    nft list table ip radius_guard | grep -c 'counter' | xargs printf '    قواعدُ الحارسِ: %s\n'
    report_wan
    nft list table ip raw >/dev/null 2>&1 && ok 'جدولُ raw وُلّدَ من حاوياتِ دوكر الحيّة'
    return 0
}

install_unit() {
    command -v systemctl >/dev/null 2>&1 || { bad 'لا systemctl — التثبيتُ وحدَهُ بلا فائدةٍ عندَ الإقلاع'; return 1; }
    cat > "$UNIT_PATH" <<EOF
[Unit]
Description=ShamSTC nftables guards (RADIUS + published ports)
Documentation=file:${HERE}/radius_guard.nft
After=network-online.target docker.service
Wants=network-online.target
StartLimitIntervalSec=0

[Service]
Type=oneshot
RemainAfterExit=yes
WorkingDirectory=$(dirname "$HERE")
ExecStart=/usr/bin/env bash ${HERE}/apply.sh
Restart=on-failure
RestartSec=10

[Install]
WantedBy=multi-user.target
EOF
    systemctl daemon-reload
    systemctl enable "$UNIT_NAME" >/dev/null 2>&1 || { bad 'تعذّرَ التفعيل'; return 1; }
    ok "وحدةُ $UNIT_NAME مثبّتةٌ ومُفعّلةٌ معَ الإقلاع"
}

case "$MODE" in
    check) check_only; exit 0 ;;
    dry)   combined; exit 0 ;;
    apply) apply_now || exit 1 ;;
    boot)  apply_now || exit 1; install_unit || exit 1 ;;
esac

printf '\nللتحقّقِ بعدَ إعادةِ تشغيلٍ مفترضة:  bash infra/nftables/apply.sh --check\n'
exit 0
