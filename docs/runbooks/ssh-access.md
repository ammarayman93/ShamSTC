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

## تثبيتُ المسارِ الافتراضيِّ وssh (قِيسَ 2026-12-21)

درسُ 2026-12-20 تركَ السيرفرَ بلا بوابةٍ ولا ssh بعدَ ترقيةِ الحزم. التثبيتُ الآنَ
في ملفٍّ واحدٍ، فلا رجوعَ إلى `ip route add` يدويٍّ يموتُ مع أولِ إقلاعٍ:
`/root/50-cloud-init.yaml` فيه `routes: - to: default via: 179.67.210.254`، ونسخةُ ما قبلَ
التطبيقِ `50-cloud-init.yaml.bak-20261221-0734`. بعدَ `netplan apply` صارَ المسارُ
مملوكاً لـ networkd، والفرقُ يظهرُ في كلمةٍ واحدةٍ:

```bash
ip route show default        # المفروض: default via 179.67.210.254 dev eth0 proto static
```

لو جاءَ السطرُ بلا `proto static` فالمسارُ يدويٌّ أُعيدَ إدخالُهُ، لا netplanٍ كتبَهُ —
أي أنّهُ سيضيعُ مرةً أخرى. لم يُنفَّذ reboot بعدَ التثبيتِ (بأمرِ المالكِ)، فالثباتُ عبرَ
إقلاعٍ حقيقيٍّ لم يُختبَرْ بعدَ. بعدَ أولِ إقلاعٍ طبيعيٍّ — تحديثٍ أو انقطاعٍ من Hostinger:

```bash
ip route show default | grep -c 'proto static'   # 1 = الإعدادُ ثبت
systemctl is-enabled ssh                          # enabled = لن يموتَ الدخولُ بتكرارِ 2026-12-20
```

إن خرجَ الأولُ صفراً أو الثانيُ `disabled`: كونسول VNC، ثمَّ `netplan generate && netplan apply`
و`systemctl enable ssh` — لا `ip route add` ثمَّ نوم.

## أقرانُ wg0 (المقيسُ 2026-12-21، وإزالةُ rb5009-test)

المرجعُ الحيُّ ثلاثةُ أقرانَ، لكلِّ راوترٍ نصفُ /24 الخاصُّ بهِ إضافةً إلى شبكاتِ الأبراج:

| peer | الملصقُ في `wg0.conf` | AllowedIPs | الحالةُ عندَ الفحصِ |
|---|---|---|---|
| 10.200.0.3 | `# HamVilat` (CCR2004) | /32 + 11 شبكةَ أبراجٍ | handshake حيّ، rx 1.39 GiB |
| 10.200.0.4 | `# Ham_Rihane` | /32 + 5 شبكات | handshake حيّ، rx 513 MiB |
| 10.200.0.5 | `# EynTarma` | /32 + 9 شبكات | handshake حيّ، rx 380 MiB |

الملصقُ يسبقُهُ `[Peer]` لا العكسُ: من يقرأُ الوصفَ على أنّهُ سطرُ الكتلةِ السابقةِ يُزيحُ
كلَّ الأسماءِ عن عناوينِها.

**أُزيلَ القرانُ الرابعُ `10.200.0.2` (`# rb5009-test`) في 2026-12-21 بأمرِ المالكِ** بعدَ أن
قرّرتِ الأدلةُ أنّهُ بقايا نفقِ إدارةٍ من راوترٍ اختباريٍّ: صفرُ handshake وصفرُ بايتٍ
مستقبلاً على مدى تسعةَ عشرَ ساعةً من عملِ الحاوية، آخرُ جلسةِ محاسبةٍ منهُ 2026-12-07 12:05
(يومَ مسحِ الأقرانِ)، ولا صفَّ لهُ في `nasrouters` ولا في `mikrotikdevices`، ولا ذكرَ لهُ في
`clients.conf` (المدخلُ `peer_1 = 10.200.0.0/24`) ولا في مجموعةِ `radius_wan_clients`.

الفخُّ الذي يُفسدُ الحذفَ لو نُفِّذَ بالأمرِ وحدَهُ: `add-peer.sh` يكتبُ في
`infra/wireguard/config/wg0.conf` (المرجعُ)، بينما الصورةُ عندَ الإقلاعِ تقرأُ
`infra/wireguard/config/wg_confs/wg0.conf`. فمن حذفَ بالـ`wg set` فقط، أو عدَّلَ ملفَّ
الإقلاعِ فقط، أعادَ القرانَ أولُ تشغيلٍ أو أولُ إضافةِ peerٍ. الصحيحُ ما عُمِلَ:

```bash
docker exec shamstc-wireguard cp -a /etc/wireguard/wg0.conf /etc/wireguard/wg0.conf.bak-del-20261221
docker exec shamstc-wireguard wg set wg0 peer <PUBKEY> remove
cp -p /root/ShamSTC/infra/wireguard/config/wg0.conf{,.bak-del-20261221}; chmod 600 /root/ShamSTC/infra/wireguard/config/wg0.conf.bak-del-20261221
sed -i '37,42d' /root/ShamSTC/infra/wireguard/config/wg0.conf          # كتلة rb5009-test وحدَها
cp -p /root/ShamSTC/infra/wireguard/config/wg0.conf /root/ShamSTC/infra/wireguard/config/wg_confs/wg0.conf
```

الإثباتُ بعدَ التنفيذِ (لا `wg show` وحدَهُ — هو حالٌ لا قرارٌ):

```bash
docker exec shamstc-wireguard sh -c 'wg show wg0 peers | wc -l'                     # 3
docker exec shamstc-wireguard sh -c 'wg-quick strip /config/wg0.conf | grep -c "^PublicKey"'   # 3 = ما سيُحمَّلُ عندَ الإقلاعِ
md5sum /root/ShamSTC/infra/wireguard/config/wg0.conf /root/ShamSTC/infra/wireguard/config/wg_confs/wg0.conf   # بصمتانِ متطابقتانِ
docker exec -i isp_mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -N -B isp_system -e \
 "SELECT NASIPAddress,COUNT(*) FROM radacct WHERE AcctUpdateTime>NOW()-INTERVAL 3 MINUTE GROUP BY NASIPAddress;"'  # 3 سيرفراتٍ تُحاسبُ
nft list chain ip radius_guard input | grep tunnel        # عدّادُ radius-via-tunnel يزيدُ بعدَ الحذفِ
```

التراجعُ سطرانِ فقط (الملفانِ محفوظانِ، والحلقةُ لم تُمَسّ):

```bash
cp -p /root/ShamSTC/infra/wireguard/config/wg0.conf.bak-del-20261221 /root/ShamSTC/infra/wireguard/config/wg0.conf
cp -p /root/ShamSTC/infra/wireguard/config/wg0.conf /root/ShamSTC/infra/wireguard/config/wg_confs/wg0.conf
```

**بندٌ معروفٌ لا عطلٌ**: `clients.conf` يقبلُ `10.200.0.0/24` كلَّها عميلاً واحدَ بصيغةٍ
واحدةٍ، فأيُّ قرانٍ على النفقِ يستطيعُ أن يُصدرَ محاسبةً بأيِّ اسمِ NASٍ شاء. تضييقُ السطرِ
إلى /32 لكلِّ راوترٍ قرارُ المالكِ، لا يُنفَّذُ في جولةِ توثيقٍ.
