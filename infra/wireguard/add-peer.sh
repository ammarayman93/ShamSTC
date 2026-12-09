#!/usr/bin/env bash
# ============================================================================
# add-peer.sh — تهيئة سيرفر WireGuard + توليد Peer لكل راوتر CCR2004
#
# الاستخدام:
#   ./add-peer.sh <اسم-الراوتر> <ip-النفق> [شبكات-VLAN مفصولة بفواصل] [ip-VPS-العام]
#
# مثال:
#   ./add-peer.sh damascus-ccr 10.200.0.2 172.16.10.0/24 203.0.113.10
#   ./add-peer.sh homs-ccr     10.200.0.3 172.16.20.0/24,172.16.21.0/24 203.0.113.10
#
# ما يفعله:
#   1. أول تشغيل: ينسخ القالب ويولّد مفتاح السيرفر الخاص → config/wg0.conf
#   2. يولّد زوج مفاتيح للراوتر، يضيف [Peer] للسيرفر، ويعيد تحميل WG دون قطع
#   3. يطبع + يحفظ peers/<اسم>.rsc — سكربت RouterOS جاهز للصق على الراوتر
#
# تحذير: peers/*.rsc و config/wg0.conf يحتويان مفاتيح خاصة — ممنوع رفعهما
# إلى git أو مشاركتهما؛ .gitignore يمنعهما، والتثبيت chmod 700 على المجلد.
# ============================================================================
set -euo pipefail

NAME="${1:?الاستخدام: add-peer.sh <اسم> <ip-النفق> [شبكات-VLAN] [ip-VPS]}"
TUNNEL_IP="${2:?عنوان الراوتر داخل النفق مطلوب (مثل 10.200.0.2)}"
VLANS="${3:-}"
VPS_ENDPOINT="${4:-${VPS_ENDPOINT:-}}"

WG_DIR="$(cd "$(dirname "$0")" && pwd)"
CONF="$WG_DIR/config/wg0.conf"
PEERS_DIR="$WG_DIR/peers"
COMPOSE="docker compose -f $WG_DIR/docker-compose.wireguard.yml"

# --- تحققات مبكرة -----------------------------------------------------------
case "$TUNNEL_IP" in
  10.200.0.*) ;;
  *) echo "خطأ: عنوان النفق يجب أن يكون داخل 10.200.0.0/24 (مثل 10.200.0.2)" >&2; exit 1 ;;
esac
[ -n "$VPS_ENDPOINT" ] || { echo "خطأ: مرّر ip الـ VPS العام كوسيط رابع أو متغير VPS_ENDPOINT" >&2; exit 1; }

mkdir -p "$WG_DIR/config" "$PEERS_DIR"
chmod 700 "$WG_DIR/config" "$PEERS_DIR"
umask 077

# --- أول تشغيل: إنشاء إعدادات السيرفر ---------------------------------------
# الحارسُ ليسَ رفاهيةً: التوليدُ من القالبِ يمحو كلَّ [Peer] قائمٍ، فيبقى كلُّ
# راوترٍ بمفتاحٍ لا يعرفُهُ السيرفرُ — وهوَ ما أسقطَ نفقَ راوترٍ كاملٍ حينَ أُعيدَ
# إنشاءُ config/wg0.conf بعدَ حذفِهِ (قياسٌ 2026-12-07: peerٌ واحدٌ بقيَ من ثلاثةٍ).
if [ ! -f "$CONF" ]; then
  # peers/*.rsc مقيدةٌ بـ .gitignore وتضيعُ مع الجهاز، فليست دليلاً على أن النفقَ فارغ.
  # الحكمُ للسيرفرِ الحيِّ نفسه: إن كان فيه peerٌ واحدٌ فالتوليدُ من القالبِ يمحوهُ.
  LIVE_PEERS=0
  if docker ps --format '{{.Names}}' | grep -q '^shamstc-wireguard$'; then
    LIVE_PEERS="$($COMPOSE exec -T wireguard wg show wg0 peers 2>/dev/null | grep -c . || true)"
  fi
  if compgen -G "$PEERS_DIR/*.rsc" > /dev/null || [ "${LIVE_PEERS:-0}" != "0" ]; then
    echo "خطأ: $CONF مفقودٌ، والراوتراتُ قائمةٌ ($LIVE_PEERS peerٌ على السيرفر الحيّ، وملفاتُ peers/ موجودةٌ) — التوليدُ من القالبِ يتركُ كلَّ راوترٍ بمفتاحٍ لا يعرفُهُ السيرفرُ." >&2
    echo "أرجِعِ الملفَ من نسخةٍ احتياطيةٍ في config/backups/، أو أعدْ توليدَ كلِّ راوترٍ بـ$0 بعدَ التوليدِ الأولِ." >&2
    exit 1
  fi
  echo "» أول تشغيل: توليد مفتاح السيرفر..."
  SERVER_PRIV="$(wg genkey)"
  sed "s|{{SERVER_PRIVATE_KEY}}|$SERVER_PRIV|" "$WG_DIR/wg0.conf.template" > "$CONF"
  echo "✓ تم إنشاء $CONF — عنوان السيرفر 10.200.0.1"
fi

# --- فحص التكرار (فقط داخل أسطر بيانات الـ peers — النثر في التعليقات لا يُحسب) ---
if grep -q "^# $NAME\$" "$CONF"; then
  echo "خطأ: الاسم \"$NAME\" مستخدم مسبقاً في wg0.conf" >&2; exit 1
fi
ESC_TUNNEL_IP=$(printf '%s' "$TUNNEL_IP" | sed 's/\./\\./g')
if grep -Eq "^AllowedIPs = $ESC_TUNNEL_IP/32" "$CONF"; then
  echo "خطأ: العنوان $TUNNEL_IP محجوز لـ peer آخر" >&2; exit 1
fi
IFS=',' read -ra VLAN_LIST <<< "$VLANS"
for vlan in "${VLAN_LIST[@]:-}"; do
  [ -n "$vlan" ] || continue
  ESC_VLAN=$(printf '%s' "$vlan" | sed 's/\./\\./g')
  if grep -Eq "^AllowedIPs = .*, $ESC_VLAN(,|\$)" "$CONF"; then
    echo "خطأ: الشبكة $vlan موجودة عند peer آخر — شبكة الإدارة لا تتشارك بين راوترين" >&2; exit 1
  fi
done

# --- توليد مفاتيح الراوتر وإضافته --------------------------------------------
ROUTER_PRIV="$(wg genkey)"
ROUTER_PUB="$(printf '%s' "$ROUTER_PRIV" | wg pubkey)"
SERVER_PRIV="$(sed -n 's/^PrivateKey = //p' "$CONF")"
SERVER_PUB="$(printf '%s' "$SERVER_PRIV" | wg pubkey)"

ALLOWED_IPS="$TUNNEL_IP/32"
for vlan in "${VLAN_LIST[@]:-}"; do
  [ -n "$vlan" ] && ALLOWED_IPS="$ALLOWED_IPS, $vlan"
done

# قاعدة masquerade مستقلة لكل شبكة إدارة — تُبنى خارج الـ heredoc
# لأن ${VAR:+word} يشيل التنصيص و$( ) يشيل السطر الأخير
NAT_BLOCK=""
for vlan in "${VLAN_LIST[@]:-}"; do
  [ -n "$vlan" ] || continue
  printf -v NAT_RULE '/ip firewall nat\nadd chain=srcnat src-address=%s dst-address=10.200.0.0/24 action=masquerade \\\n    comment="ShamSTC: %s to VPN tunnel"\n' "$vlan" "$vlan"
  NAT_BLOCK+="$NAT_RULE"
done

BACKUP_DIR="$WG_DIR/config/backups"
mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"
cp -p "$CONF" "$BACKUP_DIR/wg0.conf.$(date +%Y%m%d-%H%M%S)"
ls -1t "$BACKUP_DIR" | tail -n +21 | while read -r old; do rm -f "$BACKUP_DIR/$old"; done

PEERS_BEFORE="$(grep -c '^\[Peer\]' "$CONF" || true)"
{
  echo ""
  echo "[Peer]"
  echo "# $NAME"
  echo "PublicKey = $ROUTER_PUB"
  echo "AllowedIPs = $ALLOWED_IPS"
} >> "$CONF"
PEERS_AFTER="$(grep -c '^\[Peer\]' "$CONF" || true)"
if [ "$PEERS_AFTER" -ne "$((PEERS_BEFORE + 1))" ]; then
  cp -p "$BACKUP_DIR/wg0.conf.$(ls -1t "$BACKUP_DIR" | head -1)" "$CONF"
  echo "خطأ: لم تُضَفْ كتلةُ [Peer] واحدةٌ ($PEERS_BEFORE ← $PEERS_AFTER) — أُعيدَ الملفُّ من $BACKUP_DIR" >&2
  exit 1
fi

# --- إعادة تحميل دون قطع الجلسات القائمة --------------------------------------
# الصورةُ المطابقةُ ضرورةٌ لا نظامٌ: الحاويةُ عندَ الإقلاعِ تقرأُ /config/wg_confs
# وحدهُ (svc-wireguard/run يُعدُّ *.conf فيه ثمَّ wg-quick up)، فمن يُحدِّثْ
# config/wg0.conf وحدهُ يفقدِ الـ peers كلَّها عندَ أولِ إعادةِ تشغيلٍ.
BOOT_CONF="$WG_DIR/config/wg_confs/wg0.conf"
mkdir -p "$WG_DIR/config/wg_confs"
cp -p "$CONF" "$BOOT_CONF" 2>/dev/null || cp "$CONF" "$BOOT_CONF"
chmod 600 "$BOOT_CONF" 2>/dev/null || true
if [ "$(grep -c '^\[Peer\]' "$BOOT_CONF" || true)" != "$PEERS_AFTER" ]; then
  echo "خطأ: wg_confs/wg0.conf فيه $(grep -c '^\[Peer\]' "$BOOT_CONF") peer بدل $PEERS_AFTER — إعادةُ التشغيلِ ستَمحو أحدهم" >&2
  exit 1
fi

if docker ps --format '{{.Names}}' | grep -q '^shamstc-wireguard$'; then
  $COMPOSE exec -T wireguard bash -c \
    'wg syncconf wg0 <(wg-quick strip /config/wg0.conf)' \
    && echo "✓ تم تحميل الـ Peer الجديد على السيرفر (دون قطع أي اتصال قائم)"
  # wg-quick ينصبُّ الطرقِ في «up» لا في syncconf: بلا هذه الحلقةِ يبقى برجٌ أُضيف
  # للتوِّ بلا طريقٍ حتى تُعادَ تشغيلَ الحاويةُ (قياسٌ 2026-12-09: 12 بطاقةٍ كانت
  # تصلُ إلى البوابةِ العامَّةِ لا إلى النفقِ لأن لا routeٌ لشبكاتِها).
  for net in $(printf '%s' "$ALLOWED_IPS" | tr ',' '\n' | tr -d '[:space:]' | grep -v '/32$'); do
    $COMPOSE exec -T wireguard ip route replace "$net" dev wg0 \
      && echo "✓ طريقٌ: $net dev wg0"
  done
else
  echo "! الحاوية غير مشغّلة — شغّلها ثم أعد التحميل: $COMPOSE up -d"
fi

# --- توليد سكربت RouterOS جاهز للصق -------------------------------------------
RSC="$PEERS_DIR/$NAME.rsc"
cat > "$RSC" <<EOF
# ============================================================================
# سكربت تثبيت WireGuard على: $NAME
# نفق: $TUNNEL_IP  |  الشبكات المُدارة: ${VLANS:-لا يوجد}
# ينشأ من add-peer.sh — يحتوي مفتاحاً خاصاً: لا ترفعه لأي مكان عام
# الصق بالترتيب عبر Winbox/Terminal ثم تحقق بالأوامر في نهاية الملف
# ============================================================================

/interface wireguard
add name=wg-shamstc listen-port=13231 mtu=1420 private-key="$ROUTER_PRIV" \\
    comment="ShamSTC central VPN"

/interface wireguard peers
add interface=wg-shamstc name=vps-shamstc \\
    public-key="$SERVER_PUB" \\
    endpoint-address=$VPS_ENDPOINT endpoint-port=51820 \\
    allowed-address=10.200.0.0/24 \\
    persistent-keepalive=25s \\
    comment="Hostinger VPS — 10.200.0.1"

/ip address
add address=$TUNNEL_IP/24 interface=wg-shamstc comment="ShamSTC tunnel IP"

${NAT_BLOCK}
# --- RADIUS عبر النفق (أضفه عند الترحيل فقط — انظر دليل النقل) ---------------
# /radius
# add address=10.200.0.1 service=ppp secret="{{RADIUS_SECRET}}" \\
#     src-address=$TUNNEL_IP comment="ShamSTC RADIUS via WireGuard" disabled=yes

# --- حماية: لا يصل أحد إلى API الراوتر إلا من داخل النفق --------------------
# فعّلها بعد التأكد من عمل كل شيء عبر النفق:
# /ip service set api address=10.200.0.0/24
# /ip service set winbox address=10.200.0.0/24

# --- التحقق -----------------------------------------------------------------
# :put [:ping 10.200.0.1 count=3]
# /ip address print where interface=wg-shamstc   ← يجبُ أن يطابقَ $TUNNEL_IP حرفيّاً
# /interface wireguard peers print status
EOF

chmod 600 "$RSC"
echo "✓ سكربت الراوتر: $RSC"
echo ""
echo "الخطوة التالية:"
echo "  1. انقل $RSC إلى جهازك والصقه في طرفية RouterOS للراوتر $NAME"
echo "  2. تحقق من الراوتر: :put [:ping 10.200.0.1 count=3]"
echo "  3. تحقق من الـ VPS: ping 10.200.0.${TUNNEL_IP##*.}"
echo "  4. أضف رد السيرفر: wg show wg0 latest-handshakes"
