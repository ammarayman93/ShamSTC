# خطّ النسخ الاحتياطي المشفّر — عربي

المسار كامل: `mysqldump` ← ملف `.sql` ← ضغط gzip ← تشفير AES‑256‑GCM ← تحقق بالفتح
والبصمة ← تغليف حلقة مفاتيح Data Protection ← دفع خارجي عبر `rclone` ← احتفاظ بعددي.

كل الخطوات الجديدة **مطفأة افتراضياً**. التشغيل الحالي لسلوكه القديم لا يتغيّر حتى ترفع
الأعلام بنفسك، وإطفاء أي علم يرجّع الحالة السابقة بلا حذف ملفات.

## 1) الأعلام والقيم الافتراضية

| المفتاح | الافتراضي | ماذا يفعل |
| --- | --- | --- |
| `Backup:Directory` | `<مجلد التطبيق>/Backups` (في الحاوية `/app/Backups` على volume `backend_backups`) | أين تُحفظ النسخ |
| `Backup:CreateDaily` | `true` | نسخة يومية من `BackupMaintenanceService` (فحص كل 24 ساعة) |
| `Backup:MinIntervalHours` | `20` | لا نسخة مجديدة إن كان أحدث `backup_*` أصغر من هذه المدة — يمنع ازدحام المجلد عند إعادة الإقلاع |
| `Backup:RetentionDays` | `30` | عمر ملفات `backup_*.sql` الصريحة قبل الحذف |
| `Backup:Encryption:Enabled` | `false` | **مفتاح التشفير**. مطفأ = النسخة تُترك `.sql` صريحة |
| `Backup:Encryption:Verify` | `true` | بعد التشفير: فكّ في ملف مؤقت + مقارنة SHA‑256 بالأصل، ثم حذف المؤقت |
| `Backup:Encryption:Passphrase` أو `PassphraseFile` | فارغ | بلا كلمة مرور لا تشفير إطلاقاً (تُترك النسخة صريحة ويُسجَّل تحذير) |
| `Backup:IncludeKeyRing` | `true` | حزمة `keyring_<stamp>.zip.gz.enc` داخل نفس المجلد (تُنتَج مشفّرة فقط) |
| `Backup:EncryptedKeepCount` | `30` | أحدث 30 ملفاً لكل عائلة (`backup_*` و`keyring_*`) محلياً |
| `Backup:DeletePlainAfterEncrypt` | `false` | حذف نصّ `.sql` بعد تأكيد فتح النسخة المشفّرة |
| `Backup:Offsite:Enabled` | `false` | الدفع الخارجي (لن يعمل إلا إذا كان التشفير مفعّلاً والنسخة متحقَّقاً منها) |
| `Backup:Offsite:Tool` | `rclone` | أمر الرفع |
| `Backup:Offsite:Remote` | فارغ | وجهة مثل `offsite:shamstc-backups` |
| `Backup:Offsite:KeepCount` | `30` | عدد الملفات المتروكة خارجياً |
| `Backup:HealthMaxAgeHours` | `36` | فوق هذا العمر/failing يصبح `/health` غير سليم |

اسم الملف: `backup_YYYYMMDD_HHMMSS.sql` → `backup_YYYYMMDD_HHMMSS.sql.gz.enc`.

## 2) صيغة `SHAMBAK1`

```
magic "SHAMBAK1" (8) | version (1) | flags (1) | iterations (u32 LE) | salt (16)
ثم إطارات:  length (u32 LE) | nonce (12) | ciphertext + tag (16)
إطار بطول 0 ينهي الملف — إطار أخير ناقص = نسخة مبتورة.
```

- المشتق: PBKDF2‑SHA256، **310,000 تكرار**، salt عشوائي 16 بايت لكل ملف (ملفان بنفس
  المحتوى لا يتطابقان بايتاً واحداً).
- كل إطار AES‑256‑GCM بحجم 1 MiB، والـ AAD يربط رقم الإطار برأس الملف: إعادة ترتيب
  الإطارات أو نقل كتلة من ملف إلى ملف آخر تُفشل التحقق.
- `flags & 1` = المحتوى gzip (نص `mysqldump` ينكمش لأقل من الربع).
- النسخ لا يمسّ قاعدة البيانات: `mysqldump --single-transaction --routines --triggers --events`،
  ويُضاف `--set-gtid-purged=OFF` فقط إن كان `mysqldump --version` من إصدار Oracle — عميل
  MariaDB المرفق مع صورة الخلفية لا يعرف هذا الخيار ويرفض النسخة كلها بدونه.

## 3) التفعيل

### أ) كلمة المرور — لا تكتبها في مستودع

الأفضل ملف خارجي (تستطيع تدويره دون لمس compose):

```bash
# على السيرفر، داخل مسار لا يُنسخ إلى المستودع
printf '%s' 'passphrase-قوية-لا-تُسترجع-إن-ضاعت' > /etc/shamstc/backup.pass
chmod 600 /etc/shamstc/backup.pass
```

ثم في `docker-compose.yml` service الـ backend:

```yaml
    environment:
      Backup__Encryption__Enabled: "true"
      Backup__Encryption__PassphraseFile: /run/secrets/backup.pass
    volumes:
      - /etc/shamstc/backup.pass:/run/secrets/backup.pass:ro
```

أو المتغير المباشر `Backup__Encryption__Passphrase` (يظهر في `docker inspect` — أخطر).

> أسماء متغيرات البيئة بقوسين مزدوجين لكل مستوى: `Backup__Encryption__Passphrase`
> و`Backup__Encryption__PassphraseFile`. الاسم بلا قوسين مزدوجين لا يقرأه التطبيق.

### ب) التحقق قبل الاعتماد

```bash
curl -H "Authorization: Bearer <token-admin>" -X POST http://localhost:5000/api/backup/run
curl -H "Authorization: Bearer <token-admin>" http://localhost:5000/api/backup/status
```

`status` يُرجع الإعدادات الفعّالة وتقرير آخر تشغيل: `success`، `verified`، `sha256`،
`localKept`، `remoteKept`، وقائمة `offsite` لكل ملف مع سبب الفشل.

### ج) الدفع الخارجي (Google Drive أو أي وجهة rclone)

طريقٌ واحدٌ لا يحتاج إعادةَ بناءِ الصورة — السكربتُ يهيّئ الوجهةَ والطبقةُ تُركّب
الأداةَ داخل الحاوية للقراءة فقط:

```bash
bash Scripts/drive-setup.sh --install          # rclone على المضيف (مرة واحدة)
bash Scripts/drive-setup.sh --test             # رفعٌ وحيدٌ ثم حذفٌ للتأكد من الوجهة
bash Scripts/drive-setup.sh --apply            # مفاتيح .env غير السرّية
docker compose -f docker-compose.yml -f infra/rclone/docker-compose.offsite.yml up -d --build
```

الوجهةُ تُعرَّفُ في `.env` بلا ملفّ إعدادٍ على السيرفر (rclone يقرأ البيئة قبل ملفّه):

```
BACKUP_ENCRYPT=true
BACKUP_ENCRYPTION_PASSPHRASE=<كلمةٌ لا تُستعاد، خارج السيرفر أيضاً>
BACKUP_OFFSITE=true
BACKUP_OFFSITE_REMOTE=drive:shamstc-backups
RCLONE_CONFIG_DRIVE_TYPE=drive
RCLONE_CONFIG_DRIVE_SCOPE=drive
RCLONE_CONFIG_DRIVE_TOKEN=<ما يُطبعه «rclone authorize "drive"» على جهازٍ فيه متصفح>
```

**شرطانِ يغلط فيهما الناس:**
1. الدفعُ الخارجي لا يعمل إلا والتشفيرُ يعمل (`EncryptedBackupService.OffsiteEnabled`) —
   `BACKUP_OFFSITE=true` وحدها تعني نسخةً محليةً ناجحةً ولا شيءَ في Drive. الإقلاعُ
   يُنذِر، و`Scripts/preflight.sh` يرفض، وتقريرُ النسخة يقولها في `note`.
2. اسمُ الوجهةِ في `BACKUP_OFFSITE_REMOTE` (قبل النقطتين) يجب أن يطابقَ بادئةَ
   المتغيّرات `RCLONE_CONFIG_<الاسم>_*` واسمَ remote في rclone.

ولمن يفضّل ملفّ rclone التقليدي: `rclone config` على المضيف ثم `RCLONE_CONFIG_DIR`
إلى مجلده — الطبقةُ تركّبه للقراءة. وبـ Google Service Account بلا متصفح:
`RCLONE_CONFIG_DRIVE_SERVICE_ACCOUNT_FILE=/root/gdrive-sa.json` مع سطرِ تركيبٍ له.

الرفع `rclone copyto` ثم `rclone lsjson --files-only --hash` للتأكد أن الملف ظهر وأن حجمه
البعيد يساوي الحجم المحلي وبصمته MD5 تطابق المحلية — البصمة تُقرأ من `Hashes.md5` (أو `Md5`
في الإصدارات القديمة). بدون التطابقين تُعدّ الخطوة فاشلة ويُسجَّل الخطأ، ولا يُحذف أي شيء.
الراية `--hash` لا `--md5`: المثبَّت في الحاوية rclone 1.76.1 لا يعرف الثانية أصلاً (rc=2
`unknown flag`)، ومن يكتبها لا يفشل بل يسقط إلى سؤال بلا بصمة، فتُعلَّم كل نسخة سليمة
«غير موثَّقة» ويحمرّ `/health/backup`. التنظيفُ البعديّ `rclone lsf` ثم `deletefile` على أسماء `backup_*` و
`keyring_*` وحدها، فلا يمسّ مجلداً ولا ملفاً غيرَها.

## 4) حلقة مفاتيح Data Protection — لا تهملها

`Backup:IncludeKeyRing=true` يغلّف مجلد `DataProtection:KeyPath` داخل حزمة مشفّرة بنفس
كلمة مرور النسخ. السبب: كلمات مرور أجهزة المايكروتيك و`radius_secret` مخزّنة داخل
القاعدة مشفّرة بتلك المفاتيح (`dp:v1:`). نسخة قاعدة كاملة + الحلقة في مكان آخر آمن =
ترميم. نسخة قاعدة بلا الحلقة = أسرار لا تُفتح حتى بعد فكّ تشفير النسخة.

- الحزمة لا تُنتَج أبداً بلا تشفير، ويحذف الـ `.zip` الصريح بعد التشفير مباشرة.
- **إن ضاعت كلمة مرور النسخ أو فُقدت الحلقة بلا نسخة خارجية، فالأسرار ضائعة فعلياً.**
  احتفظ بنسخة من `backup.pass` في مكان منفصل (مدير كلمات مرور / ظرف ورقم في الخزنة).

## 5) الاحتفاظ — معنى «30»

| ما | القاعدة |
| --- | --- |
| `backup_*.sql.gz.enc` | أحدث 30 (حسب `Backup:EncryptedKeepCount`) |
| `keyring_*.zip.gz.enc` | أحدث 30 مستقلة عن عائلة الـ backups |
| خارجياً | أحدث 30 (`Backup:Offsite:KeepCount`) بعد حذف الأقدم بـ `rclone deletefile` |
| `backup_*.sql` الصريحة | تُحذف بعد `Backup:RetentionDays` يوم (لا يشمل ملفات `.enc`) |

الترتيب الزمني يُقرأ من `LastWriteTimeUtc` للملف، والتنظيف يعمل بعد كل نسخة ناجحة.
لإبقاء نسخة للأبد: انقلها خارج المجلد أو ارفع `EncryptedKeepCount`.

## 6) استعادة

من الواجهة/الـ API (الأدمن فقط — `[Authorize(Roles = "Admin")]`):

```bash
# 1) إثبات أن نسخة بعينها تُفتح (يفكّ في مؤقت ويقارن البصمة ويحذف المؤقت)
curl -H "Authorization: Bearer <token>" -X POST \
  http://localhost:5000/api/backup/verify/backup_20261118_013000.sql.gz.enc

# 2) استعادة من ملف مشفّر مرفوع
curl -H "Authorization: Bearer <token>" -F "file=@backup_20261118_013000.sql.gz.enc" \
  http://localhost:5000/api/backup/restore-encrypted
```

`restore-encrypted` يفكّ في ملف مؤقت ويمرّره إلى `mysql` على نفس قاعدة الاتصال الحالية —
**هذا يستبدل بيانات الإنتاج**. قبله: أوقف الكتابة، وخذ نسخة من الحالة الحالية، وتأكد
أن `DataProtection:KeyPath` يشير إلى الحلقة الصحيحة (لا يمكن استيراد حلقة بمفتاح
تشفير مختلف).

ونقطة `/api/backup/restore` تقرأ النصّ كما هو أو مضغوطاً (`sql` و`sql.gz`)؛ تكشف الضغط
ببصمة الثنائيّ لا بالاسم لأن الملف المرفوع يصل بلا امتداد، وترفض نسخة كُتبت لقاعدة
باسم آخر لأن سطر `USE` فيها ينقل الكتابة إلى غير ما تنظر فيه. للاستعادة الباردة من ملف
على القرص، بلا رفع من اللوحة: `bash Scripts/restore-dump.sh نسخة.sql.gz` ثم `--apply`
(§9.1 من `DEPLOY-AR.md`). وفي الحالتين: أشعل التطبيق بعد الاستعادة ثم ادخل — الترقية
تجري عند الإقلاعِ، فالدخول على مخطط نسخة قديمة يردّ `Unknown column`.

قائمة الملفات وتحميلها: `GET /api/backup/list` و`GET /api/backup/download/{اسم الملف}`
(اسم الملف يُنقّى بـ `Path.GetFileName` ولا يُقبل مسار خارج مجلد النسخ).

## 7) المراقبة

- `GET /health` يشمل فحص `backup`: غير سليم إن لم يكن في المجلد أي `backup_*`/`keyring_*`،
  أو إن كان عمر أحدثها أكبر من `Backup:HealthMaxAgeHours`، أو إن كان التشفير مفعّلاً
  وآخر تشغيل فشل. مع `Backup:CreateDaily=false` يعتبر الفحص سليم دائماً (لا يُتوقَّع
  ملفات جديدة) — لا تعتمد عليه لمراقبة النسخ اليدوية.
- سجل التطبيق يطبع سطراً واحداً لكل تشغيل: نجاح/مشفّرة/متحقق/خارجي/محلي_محفوظ/خارجي_محفوظ/خطأ.

## 8) التراجع

أطفئ الأعلام ترجع الحالة السابقة بلا أي حذف:

```yaml
      Backup__Encryption__Enabled: "false"
      Backup__Offsite__Enabled: "false"
```

النسخ ترجع نصّاً صريحاً، والملفات المشفّرة تبقى مكانها. ملفات `.enc` القديمة لا تُفتح
بعد إطفاء `Encryption:Enabled` عبر الـ API (تحتاج كلمة المرور نفسها) — لا تحذفها
حتى تتأكد أنك احتفظت بكلمة المرور.
