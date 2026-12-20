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
