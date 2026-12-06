# قائمةُ النشرِ وتفعيلِ المايكروتيك

## الحالةُ الحالية
- **GitHub**: `804f643` (آخرُ commit)
- **الإنتاج**: `1797460` (٢٠٢٦-١١-٣٠) — **٨+ commits متأخرة**
- **RADIUS**: ⚠️ `RADIUS_ALLOWED_CLIENTS` لا يحتوي IP الخلفية
- **MikroTik**: ❌ لا `nas` مسجَّل، لا جهازَ مرتبط

---

## الخطوة ١: النشر (يحتاج تصريحاً)

**الأمر:**
```bash
bash Scripts/sync-to-vps.sh root@179.67.210.56 --apply
```

**ثمَّ على السيرفر:**
```bash
cd /root/ShamSTC
docker compose build backend frontend
docker compose --profile tls up -d
```

**التحقق:**
```bash
curl -s https://shamstc.tech/api/health | jq .
```

---

## الخطوة ٢: إصلاح RADIUS

**المشكلة:**
- RADIUS على `network_mode: host`
- الخلفيةُ ترسلُ من Docker bridge (عادةً `172.17.0.0/16` أو `172.18.0.0/16`)
- `RADIUS_ALLOWED_CLIENTS` لا يحتوي هذه الشبكة

**الحل:**
```bash
# على السيرفر
cd /root/ShamSTC
nano .env
```

**أضف/عدّل:**
```
RADIUS_ALLOWED_CLIENTS="10.200.0.0/24 10.50.0.0/24 172.16.10.0/24 172.17.0.0/16 127.0.0.1"
```

**أعد تشغيل RADIUS:**
```bash
docker compose restart radius
```

**التحقق:**
```bash
# من داخل الحاوية
docker compose exec radius radclient -x 127.0.0.1 auth status-server
```

---

## الخطوة ٣: تسجيل MikroTik

**المعلومات المطلوبة:**
- IP المايكروتيك: `___.___.___.___`
- منفذ API: `8728` (أو `8729` لـ TLS)
- اسم المستخدم: `_______`
- كلمة المرور: `_______`

**في الواجهة:**
1. افتح `https://shamstc.tech/mikrotik`
2. اضغط «إضافة جهاز»
3. أدخل البيانات
4. اضغط «اكتشف»

**أو عبر API:**
```bash
curl -X POST https://shamstc.tech/api/mikrotik \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{
    "name": "مايكروتيك-الرئيسي",
    "host": "___.___.___.___",
    "port": 8728,
    "username": "_______",
    "password": "_______",
    "radiusSecret": "<نفس RADIUS_SHARED_SECRET>"
  }'
```

---

## الخطوة ٤: اختبار دورة حياة مشترك

**١. تفعيل اشتراك:**
- افتح مشتركاً في الواجهة
- فعّل اشتراكاً
- تحقق من `radcheck` و`radreply`

**٢. اختبار CoA (رفع سرعة):**
- ارفع سرعة مشترك
- تحقق من الجلسة الحيّة

**٣. اختبار Disconnect:**
- أنهِ اشتراكاً
- تحقق من إرسال Disconnect-Request

---

## ملاحظات أمنية

⚠️ **قبل النشر:**
- لا تُنشئ `--setup` (يُعيدُ توليد الأسرار)
- النسخُ الاحتياطيّ يعملُ (MariaDB-aware mysqldump)
- Drive push يحتاج `rclone` مُعدّ

⚠️ **RADIUS:**
- `read_clients = no` ⇒ الأسرار في `nas` زينة
- كل الأجهزة تستخدم `RADIUS_SHARED_SECRET` نفسه
- لتفعيل أسرارٍ مختلفة: `read_clients = yes` + `client_table = "nas"`

---

## الحالة بعد التنفيذ

- ✅ كلُّ commits على الإنتاج
- ✅ RADIUS يقبلُ من الخلفية
- ✅ مايكروتيك مسجَّل ومُكتشف
- ✅ دورةُ حياةِ مشتركٍ تعملُ (تفعيل/CoA/فصل)
