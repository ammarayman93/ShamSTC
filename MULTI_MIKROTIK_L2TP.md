# دعم عدة أجهزة MikroTik عبر L2TP — دليل التطبيق

## ما الذي تغيّر في الكود؟

1. **MikroTikService** أصبح يدعم:
   - الجهاز الافتراضي من `appsettings` / متغيرات البيئة (كما كان).
   - أي جهاز من جدول `MikroTikDevices` عبر `VpnIp` أو `IpAddress`.

2. **واجهات API** تقبل `deviceId` اختياري:
   - `GET /api/mikrotik/active?deviceId=2`
   - `GET /api/mikrotik/active?all=true`  ← من كل الأجهزة
   - `POST /api/mikrotik/user` مع `"deviceId": 2` في الـ body
   - `POST /api/mikrotik/disable/{user}?deviceId=2`
   - وهكذا لباقي العمليات.

3. حقل جديد اختياري في الجهاز: `ConnectionType` = `L2TP` | `WireGuard` | `Direct`

---

## خطوات التشغيل على الـ VPS (Hostinger)

### أ) إعداد L2TP Server على الـ VPS

على السيرفر (Ubuntu عادة):

```bash
# مثال مبسّط — يُفضّل استخدام strongSwan + xl2tpd
sudo apt update
sudo apt install -y strongswan xl2tpd ppp

# إعداد IPSec (PSK مشترك) و L2TP
# عيّن:
# - IPSEC_PSK = مفتاح قوي
# - نطاق عناوين النفق مثل 10.50.0.0/24
# - المستخدمين (كل راوتر = مستخدم L2TP)
```

أو استخدم حاوية جاهزة مثل:
- `hwdsl2/docker-ipsec-vpn-server`
- أو `linuxserver/openswan` + xl2tpd

**النتيجة المطلوبة:**
كل راوتر MikroTik يتصل كـ L2TP Client ويحصل على IP ثابت داخل النفق، مثلاً:
- Damascus → `10.50.0.2`
- Daraa     → `10.50.0.3`
- Homs      → `10.50.0.4`

افتح على الراوتر منفذ API `8728` ليكون متاحاً من عنوان النفق فقط (أو من شبكة الـ VPS).

### ب) إعداد L2TP Client على كل MikroTik

```routeros
/interface l2tp-client
add name=to-isp-vps connect-to=YOUR_VPS_PUBLIC_IP \
    user=YOUR_TUNNEL_USER password=YOUR_TUNNEL_PASS \
    use-ipsec=yes ipsec-secret=YourIpsecPsk \
    disabled=no add-default-route=no

# عنوان داخل النفق (إن لم يُعطَ تلقائياً من الـ pool)
/ip address add address=10.50.0.2/24 interface=to-isp-vps
```

تأكد أن API يعمل:

```routeros
/ip service set api address=10.50.0.0/24 disabled=no
```

### ج) تسجيل الأجهزة في النظام

من الواجهة أو API:

```http
POST /api/mikrotik-devices
{
  "name": "Damascus-MT-01",
  "region": "Damascus",
  "vpnIp": "10.50.0.2",
  "ipAddress": "10.50.0.2",
  "publicIp": "x.x.x.x",
  "username": "admin",
  "password": "router-password",
  "apiPort": 8728,
  "connectionType": "L2TP",
  "radiusSecret": "radius-secret-for-this-router",
  "isEnabled": true
}
```

ثم افحص الاتصال:

```http
POST /api/mikrotik-devices/{id}/check
```

### د) ربط العملاء بالراوتر

عند إنشاء/تعديل عميل ضع `mikroTikServerId` = معرّف الجهاز.
العمليات على ذلك العميل يجب أن تمر بـ `deviceId` المناسب.

---

## الملفات المعدّلة

- `Services/MikroTikService.cs` — دعم multi-device
- `Controllers/MikroTikController.cs` — `deviceId` و `all=true`
- `Models/MikroTikDevice.cs` — حقل `ConnectionType`
- `Services/MikroTikDeviceService.cs` — حفظ `ConnectionType`

---

## ملاحظات مهمة

1. **الجهاز الافتراضي** من env/`appsettings` ما زال يعمل للتوافق.
2. إذا أضفت أجهزة في الجدول، استخدم `deviceId` أو `all=true`.
3. L2TP أبطأ وأثقل من WireGuard؛ إن أمكن لاحقاً يُفضّل WireGuard لنفس الفكرة (VpnIp).
4. تأكد أن الـ VPS يرى عناوين `10.50.0.x` وأن الجدار الناري يسمح بـ TCP 8728 من شبكة النفق.
5. بعد رفع الكود أعد بناء حاوية الـ backend:

```bash
docker compose build backend && docker compose up -d backend
```

---

## اختبار سريع

```bash
# نشطون على جهاز 2
curl -H "Authorization: Bearer TOKEN" \
  "http://YOUR_VPS:5000/api/mikrotik/active?deviceId=2"

# نشطون من كل الأجهزة
curl -H "Authorization: Bearer TOKEN" \
  "http://YOUR_VPS:5000/api/mikrotik/active?all=true"
```
