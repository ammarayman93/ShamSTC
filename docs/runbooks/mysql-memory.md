# mysql-memory.md — تعارض innodb_buffer_pool_size vs mem_limit

> صُحِّحت هذه الصفحة في 2026-12-21 لتطابق ما نُفِّذَ فعلاً في docker-compose.yml.
> النص القديم كان خطة (خيار B = 512M)؛ الملفُّ المنشورُ اليومَ يحدّد 1 GiB.

## المشكلة

- `mem_limit: 2g` لحاوية isp_mysql ([docker-compose.yml:98](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L98))
- `innodb_buffer_pool_size` الافتراضي في MySQL 8.0 = 128M × (عدد المعالجات) = قد يصل لـ4GB
- القياس الحي (2026-12-20):
  - `Innodb_buffer_pool_pages_total`: 262,144 (4GB)
  - `Innodb_buffer_pool_pages_data`: 12,406 (194MB)
  - `Innodb_buffer_pool_pages_free`: 249,155 (95% فارغ)
  - حجم قاعدة البيانات: 233MB
  - نسبة الإصابة: 99.998% (174,845,694 طلب، 3,484 قراءة قرص)
  - `Max_used_connections`: 38

## القرار وما نُفِّذَ

| البند | الخطة (2026-12-20) | المنشور اليوم | أين |
|---|---|---|---|
| حجم المجمّع | 512M | **1 GiB** (`1073741824`) | [docker-compose.yml:31](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L31) |
| سعة redo | 128M عبر `--innodb_log_file_size` | **256 MiB** عبر `--innodb-redo-log-capacity` | [docker-compose.yml:32](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L32) |
| `innodb_flush_log_at_trx_commit` | 2 | **لم يُغيَّر** (يبقى 1) | — |
| `max_connections` | — | **500** | [docker-compose.yml:33](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L33) |

### السبب

- قاعدة البيانات 233MB فقط، و95% من المجمّع القديم فارغ: المطلوب كان إخراجه من 4GB إلى ما دون سقف الحاوية، لا تصغيره إلى حدٍّ يلمسُ حرارةَ العمل.
- 1 GiB = نصف سقف الحاوية (2g) وهو التقسيم المعتاد، ويترك مجالاً لنموّ radacct/radpostauth بلا تعديلٍ ثانٍ. القيدُ مُعلَنٌ هكذا في [.env.example:31](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/.env.example#L31).
- الاسم `innodb_log_file_size` مهجور في 8.0.30+؛ السعة تُضبط بـ`innodb_redo-log-capacity` وحده.
- `flush_log_at_trx_commit` تُرِكَ على 1 عمداً: القيمة 2 تُسرّعُ الكتابة مقابل فقدان معاملةٍ عند سقوط العملية، والمنصّةُ تكتبُ مدفوعاتٍ وفواتيرَ — لا تُقبلُ خسارةُ سطرٍ هنا لتوفيرِ ميلي ثوانٍ.

### فجوة معروفة بين compose و.env.example

`INNODB_REDO_LOG_CAPACITY` في [.env.example:32](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/.env.example#L32) هو `536870912` (512M) بينما افتراضي compose `268435456` (256M). من نسخَ المثال حرفياً يحصل على ضعف ما قيس وقُرِّر. لا خطأ تنفيذياً — الرقمُ صريح في الاثنينِ — لكنه فرقٌ يجب أن يُرى قبل تغيير السقف.

## التصحيح الحيّ بلا إعادة تشغيل

المجمّعُ يتغيّر وهو يعمل: `SET GLOBAL innodb_buffer_pool_size = 1073741824;` (بوحدات chunk، والزيادةُ فورية أم النقصانُ فغيرُ مضمونٍ إن كانت الصفحاتُ مستعملة). هذا مفيدٌ للتجربة؛ الدوامُ يبقى في `command:` لأنَّ إعادةَ خَلق الحاوية تقرأُ `.env` لا ذاكرةَ MySQL.

## معيار القبول (قِيسَ كما في الأعلى)

- `docker stats isp_mysql` يبقى دون 1.5GB
- لا restart loop و`/health` = 200
- نسبة الإصابة تبقى > 99% بعد تقليل المجمّع

## مؤجل — وما تغيّرَ منهُ

- **ضغط binlog**: لا. القياس (2026-12-20): 3.93GB من أصل 4.6GB لمجلد القاعدة، بمعدل ~300MB/يوم.
- **تقليل binlog retention**: **نُفِّذَ**: العمرُ سبعةُ أيامٍ (`--binlog-expire-logs-seconds=${MYSQL_BINLOG_EXPIRE_SECONDS:-604800}`، [docker-compose.yml:56](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docker-compose.yml#L56)) بدل ثلاثين يوماً الافتراضية، لأنَّ النسخَ ليليٌّ والمدفوعَ خارجيٌّ فلا يُقرأ الأقدمُ من أسبوعٍ في استعادةٍ إلى لحظةٍ سابقة.
- **فهارس radacct**: **أُنجِزَت آليّاً**: `RadacctMaintenanceService` يُنشِئ `radacct_username_idx` و`radacct_acctstoptime_idx` و`radacct_user_stop_idx` عند 02:00 (`Radacct:IndexesEnabled=true`) — التفاصيل والفجوات في [radpostauth-partitioning.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radpostauth-partitioning.md).

## الشقيقة

[radpostauth-partitioning.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radpostauth-partitioning.md) لحجم الجدولين وسقف النموّ،
[database-down.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/database-down.md) إذا كانت الحاويةُ ساقطةً لا ثقيلةً،
[backup-restore.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/backup-restore.md) قبل أيّ قرارٍ يمسُّ القرصَ.

## مراجع

- [MySQL Memory Configuration](https://dev.mysql.com/doc/refman/8.0/en/innodb-configuration.html)
- [Docker Memory Limits](https://docs.docker.com/config/containers/resource_constraints/)
