# gdrive-migration.md — ترحيل Google Drive إلى Service Account

## الحالة الحالية (2026-12-20)

- rclone يستخدم OAuth token (ليس Service Account)
- `RCLONE_CONFIG_DRIVE_ROOT_FOLDER_ID` فارغ في .env
- `gdrive-sa.json` موجود داخل علبة backend لكن غير مُشار إليه في rclone.conf
- client_id المشترك يظهر فيه تنبيه "shared client" — الموعد النهائي 2027-04-01

## التشخيص المطلوب (قبل التنفيذ)

### أ. تحقق من وجود SA file داخل العلبة
```bash
docker exec isp_backend ls -la /run/secrets/gdrive-sa.json
# أو أي مسار آخر لـ gdrive-sa.json
```

### ب. شارك مجلد shamstc-backups مع بريد SA
1. افتح `gdrive-sa.json` → اقرأ `client_email`
2. افتح Google Drive → مجلد `shamstc-backups` → Share
3. أضف `client_email` بصلاحية "Content Manager"

### ج. ثبّت ROOT_FOLDER_ID
1. افتح مجلد `shamstc-backups` في المتصفح
2. انسخ الـID من URL (بعد `/folders/`)
3. أضف في `.env`:
```
RCLONE_CONFIG_DRIVE_ROOT_FOLDER_ID=<folder-id>
```

### د. أثبت أن rclone يرى النسخ
```bash
docker exec isp_backend rclone lsd drive:shamstc-backups
# يجب أن يرى 27+ نسخة
```

### هـ. نسخة اختبار واحدة بتحقق MD5
```bash
# ارفع نسخة صغيرة
docker exec isp_backend rclone copy /tmp/test.txt drive:shamstc-backups/test/
# تحقق
docker exec isp_backend rclone md5sum drive:shamstc-backups/test/test.txt
```

## التنفيذ (بعد نجاح التشخيص)

### 1. أضف service_account_file في rclone.conf
```bash
docker exec isp_backend rclone config update drive \
  service_account_file=/run/secrets/gdrive-sa.json \
  root_folder_id=<folder-id>
```

### 2. تحقق من التكوين
```bash
docker exec isp_backend rclone config show drive
```

### 3. اختبر الرفع
```bash
docker exec isp_backend rclone copy /app/Backups/latest.enc drive:shamstc-backups/test/
```

### 4. تحقق من /health/backup
```bash
curl https://shamstc.tech/health/backup
# يجب أن يعود 200 OK
```

### 5. حدّث .env
```
RCLONE_CONFIG_DRIVE_SERVICE_ACCOUNT_FILE=/run/secrets/gdrive-sa.json
RCLONE_CONFIG_DRIVE_ROOT_FOLDER_ID=<folder-id>
```

### 6. أعد تشغيل backend
```bash
docker compose restart backend
```

## التراجع

إن فشل أي شيء:
```bash
# احذف service_account_file من rclone.conf
docker exec isp_backend rclone config update drive \
  service_account_file=""
# أعد token القديم (إن كان محفوظاً)
```

## نقاط التوقف

❌ توقف إن:
- SA file غير موجود داخل العلبة
- لا يمكنك مشاركة المجلد مع بريد SA
- `rclone lsd` لا يرى النسخ بعد التكوين
- نسخة الاختبار تفشل بتحقق MD5

## المراجع

- [rclone Google Drive](https://rclone.org/drive/)
- [Google Service Accounts](https://cloud.google.com/iam/docs/service-accounts)
