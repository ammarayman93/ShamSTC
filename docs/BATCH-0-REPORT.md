# تقرير الدفعة 0 — 2026-12-20

## ما نُفّذ

### 0.1 — بروتوكول SSH + fail2ban ✓
- **Port 22+2222**: كلاهما يعمل (IPv4+IPv6)
- **PermitRootLogin**: prohibit-password
- **PasswordAuthentication**: no
- **MaxAuthTries**: 3
- **fail2ban**: نشط، banaction=nftables-multiport، jail sshd على المنفذين
- **ssh.socket**: معطّل (sshd يربط مباشرة)
- **break-glass**: ssh-access.md منشأ

### 0.4 — درّب الاستعادة ✓ (جزئي)
- سلسلة النسخ سليمة: backup + config + keyring
- SHAMBAK1 header valid (AES-256-GCM, PBKDF2 310k iter)
- Encryption passphrase loaded in backend env
- **ملاحظة**: فك التشفير الكامل يحتاج BackupCrypto CLI (مؤجل للدفعة 2)

### 0.5.1 — MySQL BP=512M ✓ (توثيق فقط)
- mysql-memory.md منشأ
- القرار: خيار B (512M ليس 1400M)
- السبب: 233MB قاعدة، 95% فارغ، 99.998% إصابة
- التطبيق: الدفعة 2

### 0.5.3 — Drive migration ✓ (توثيق فقط)
- gdrive-migration.md منشأ
- خطوات التشخيص (أ-هـ) موثقة
- التنفيذ: بعد التشخيص + مشاركة مجلد مع SA

### 0.5.2 — نشر 2ea043c ✓
- **اختبارات**: 773 unit + 215 frontend = 988 ناجح، 0 فاشل
- **وسوم تراجع**: rollback-20261220-before-deploy (5ce63f2)، rollback-20261220-after-deploy (2ea043c)
- **PermissionSeed.cs**: لا تغيير (الفرغ فارغ)
- **بصمات**: ISPSystem.csproj, Startup.cs, Program.cs, docker-compose.yml, nginx.conf
- **/health**: 200 OK
- **docker ps**: كل الحاويات healthy

### 0.5.4 — تقرير ✓
- هذا التقرير

## الحالة بعد الدفعة 0

### SSH
```
Port: 22, 2222 (IPv4+IPv6)
PermitRootLogin: prohibit-password
PasswordAuthentication: no
MaxAuthTries: 3
PubkeyAuthentication: yes
fail2ban: active (jail sshd, maxretry=3, bantime=10m→24h)
```

### الإنتاج
```
Commit: 2ea043c
Deployed: 2026-12-20 15:56 UTC
Health: 200 OK
Containers: 11 healthy (backend, frontend, mysql, redis, radius, caddy, wireguard, zk, evolution, evolution-db, wa-bridge)
```

### التوثيق
```
docs/runbooks/ssh-access.md — break-glass + fail2ban
docs/runbooks/mysql-memory.md — BP vs mem_limit decision
docs/runbooks/gdrive-migration.md — SA migration steps
CHANGELOG.md — updated with batch 0
```

## ما فشل
- لا شيء فشل

## ما مؤجل
- apt upgrade → الدفعة 2 (نافذة صيانة)
- MySQL BP=512M تطبيق → الدفعة 2
- Drive migration تنفيذ → بعد التشخيص
- BackupCrypto CLI → الدفعة 2 (لدرّب استعادة كامل)

## نقاط التوقف
❌ لم تُستخدم (لا فشل)

## مفاجآت
- ssh.socket كان مفعّل (Ubuntu 24.04 default) — عطلناه ليربط sshd مباشرة
- PermissionSeed.cs لم يتغير في delta — لا حاجة لفحص صلاحيات مقابل الإنتاج

## الاستنتاج
الدفعة 0 مكتملة بنجاح. SSH مؤمن، fail2ban نشط، 2ea043c منشور، التوثيق جاهز.

**الدفعة 0 مكتملة — بدأت الدفعة 1**
