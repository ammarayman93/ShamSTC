# ssh-access.md — إجراءات الدخول للطوارئ

## المفتاح الحالي

- النوع: ed25519
- المسار المحلي: `~/.ssh/shamstc_vps_ed25519`
- البصمة: SHA256:aYnDskYL8/kz3RT9DzL88hUNjQdvPikZZLUOkV+J5nQ
- التعليق على السيرفر: shamstc-vps-2026

## المنافذ

| المنفذ | الحالة | ملاحظة |
|--------|--------|--------|
| 22 | مفتوح | يُسقَط بعد أسبوع مستقر على 2222 |
| 2222 | مفتوح | المنفذ الأساسي الجديد |

## كسر الزجاج (break-glass)

إن فشل المفتاح أو أُغلق الدخول:

1. **كونسول المزوّد**: السيرفر KVM + qemu-guest-agent مثبت ⇒ كونسول المزوّد متاح من لوحة التحكم
2. **من الكونسول**: `systemctl restart sshd` أو عدّل `/etc/ssh/sshd_config.d/50-cloud-init.conf`
3. **استعادة كلمة مرور**: من الكونسول فقط — `passwd root` — ثم `PasswordAuthentication yes` مؤقتاً

## النسخة الاحتياطية للمفتاح

نسخة مشفرة من المفتاح الخاص موجودة على جهاز ثانٍ. لاستعادتها:
- فك التشفير بالمفتاح الرئيسي
- انسخها إلى `~/.ssh/shamstc_vps_ed25519`
- `chmod 600 ~/.ssh/shamstc_vps_ed25519`

## fail2ban

- banaction: nftables (لا iptables-multiport)
- jail: sshd على المنفذين 22 و 2222
- maxretry: 3
- bantime: تصاعدي (10د → 1س → 24س)

## التحقق السريع

```bash
# من جهاز خارجي
ssh -p 2222 -i ~/.ssh/shamstc_vps_ed25519 root@179.67.210.56

# تحقق من	fail2ban
ssh root@179.67.210.56 "fail2ban-client status sshd"
```

## درس ssh.socket (اكتُشف 2026-12-20)

Ubuntu 24.04 يستخدم systemd socket activation افتراضياً: `ssh.socket` يسمع على المنفذ 22 فقط
ويُمرّر الاتصالات لـ sshd. هذا يعني:

- **تعديل `sshd_config` وحده لا يكفي**: لو أضفت `Port 2222` في `/etc/ssh/sshd_config.d/`
  فإن `ss -tlnp` سيُظهر المنفذ 22 فقط (لأن ssh.socket هو الذي يربط، لا sshd مباشرة).
- **الحل**: `systemctl stop ssh.socket && systemctl disable ssh.socket && systemctl restart ssh`
  — بعد هذا يربط sshd مباشرة حسب التكوين.
- **اسم الخدمة**: على Ubuntu هو `ssh` وليس `sshd`. أي `systemctl restart sshd` سيفشل.
- **لا تُمكّن ssh.socket مرة أخرى** إلا إذا أردت منفذاً واحداً فقط (22).

## درس apt upgrade (2026-12-20)

`apt upgrade` على Ubuntu 24.04 قد يُحدّث النواة ويُعيد التشغيل تلقائياً. بعد reboot:

### الأعراض
- SSH لا يستجيب على أي منفذ (22 أو 2222)
- ICMP (ping) فاشل
- HTTP/HTTPS فاشل
- من كونسول VNC: `systemctl status ssh` يُظهر `disabled`
- من كونسول VNC: `ip route show` لا يُظهر `default via ...`
- من كونسول VNC: `ping 8.8.8.8` → `Network is unreachable`

### السبب
1. `ssh.service` كان `disabled` (ربما بسبب ssh.socket أو إعداد سابق)
2. `apt upgrade` حدّث حزمة شبكة أو نواة وأزال المسار الافتراضي

### الاستعادة (من كونسول VNC في Hostinger)
1. **تسجيل الدخول**: `root` + كلمة المرور (من لوحة Hostinger → الإعدادات → تحديث كلمة المرور)
2. **إعادة SSH**:
   ```bash
   systemctl enable ssh
   systemctl restart ssh
   ```
3. **إعادة المسار الافتراضي**:
   ```bash
   #gateway الصحيح لـ Hostinger:
   ip route add default via 179.67.210.254 dev eth0
   #أو تطبيق netplan (يُعيد كل شيء):
   netplan apply
   systemctl restart systemd-resolved
   ```
4. **التحقق**:
   ```bash
   ping -c 2 8.8.8.8
   curl -sS https://shamstc.tech -o /dev/null -w "%{http_code}"
   ```

### منع التكرار
- قبل `apt upgrade`: `systemctl is-enabled ssh` — إن كان `disabled`، فعّله أولاً
- `apt upgrade` على VPS يحتاج مراقبة: لا تتركه في الخلفية دون متابعة
- إن احتاج reboot: `systemctl enable ssh` قبل reboot

## درس sshd_config الفارغ (2026-12-20)

نفس الليلة، عَرَضٌ مختلفٌ تماماً: sshd **يعمل** والمنفذ 22 **يفتح**، لكن 2222 اختفى
والتحصين كله انقلب. لا شيء في السجل يشكو.

### الأعراض
- `ss -tlnp | grep 2222` → لا شيء، مع أن `70-shamstc-ports.conf` فيه `Port 2222`
- `sshd -T | grep -i '^port'` → `port 22` فقط (وهو الحكم، لا الملف)
- `sshd -T | grep -iE 'passwordauth|maxauth'` → `passwordauthentication yes`
  و`maxauthtries 6` — أي رجوعٌ إلى افتراضات البناء لا إلى ما كتبته

### السبب
`/etc/ssh/sshd_config` صار **0 بايت**. حزمة `openssh-server` عند الترقية تترك
الملف المعَدَّل محلياً كما هو وتنسخ الجديد إلى `sshd_config.dpkg-*` — لكن إن كان
المكتوبُ فيه كلُّه في أسطر `Include` فقط، أو تدخّلَ `cloud-init` بإعادة الكتابة،
يبقى ملفٌ فارغٌ بلا سطر `Include` إطلاقاً.

**القاعدة التي تُنسى**: sshd لا يقرأ `/etc/ssh/sshd_config.d/` إلا إذا أمرَهُ
`/etc/ssh/sshd_config` بذلك. لا وجود ضمنيّ للدليل. ملفٌ أمٌ فارغٌ = كل التحصين
المكتوب في الـdrop-ins معطَّلٌ بصمت، والمنفذ 2222 معها.

### الإصلاح (ثلاث لقطات)
```bash
# ١) تحقق أنه فارغ فعلاً — لا تفترض
wc -c /etc/ssh/sshd_config

# ٢) أعد سطر Include وحده، بعد نسخة احتياطية
cp -a /etc/ssh/sshd_config /root/sshd_config.bak.$(date +%Y%m%d)
printf 'Include /etc/ssh/sshd_config.d/*.conf\n' > /etc/ssh/sshd_config
chmod 644 /etc/ssh/sshd_config

# ٣) افحص قبل أن تُعيد التشغيل — sshd -t لا يقطع جلسة
sshd -t && sshd -T | grep -iE '^(port|passwordauth|permitrootlogin|maxauth|kbdinter)'
```

ثم أعد التحميل لا إعادة التشغيل: `systemctl reload ssh` يجعل sshd يُعيد تنفيذ
نفسه فيبقي الجلسات القائمة ويربط المنافيذ الجديدة. إعادة التشغيل تقطعك إن أخطأت.

**لا تُعد التشغيل قبل أن ترى `Port 22` في المخرجات.** إن كان 2222 هو المنفذ
الوحيد في الـdrop-in وأخطأتَ في مساره، فأنت خارج السيرفر وتحتاج VNC.

### الحارس
فحصٌ واحدٌ يكفي لأن يُجرى بعد كل ترقية حزم:

```bash
sshd -T 2>/dev/null | grep -qx 'passwordauthentication no' && echo OK || echo "تحصين SSH مطفأ"
test -s /etc/ssh/sshd_config || echo "sshd_config فارغ"
```

الترقية الآمنة على هذا السيرفر: `apt-get -o Dpkg::Options::="--force-confold" upgrade`
تُبقي ملفات الإعداد كما هي بدل أن تُدخل افتراضات الحزمة.
