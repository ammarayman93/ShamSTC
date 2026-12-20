# mysql-memory.md — تعارض innodb_buffer_pool_size vs mem_limit

## المشكلة

- `mem_limit: 2g` في docker-compose.yml
- `innodb_buffer_pool_size` الافتراضي في MySQL 8.0 = 128M × (عدد المعالجات) = قد يصل لـ4GB
- القياس الحي (2026-12-20):
  - `Innodb_buffer_pool_pages_total`: 262,144 (4GB)
  - `Innodb_buffer_pool_pages_data`: 12,406 (194MB)
  - `Innodb_buffer_pool_pages_free`: 249,155 (95% فارغ)
  - حجم قاعدة البيانات: 233MB
  - نسبة الإصابة: 99.998% (174,845,694 طلب، 3,484 قراءة قرص)
  - `Max_used_connections`: 38

## القرار

**خيار B**: `innodb_buffer_pool_size=512M`

### السبب

- قاعدة البيانات 233MB فقط — 512M يكفي مرتين
- 95% من المجمّع الحالي فارغ — رفعه بلا فائدة
- نسبة الإصابة 99.998% — الأداء ممتاز حتى مع تقليل المجمّع
- `mem_limit: 2g` يبقى آمناً (512M BP + overhead MySQL + حاويات أخرى)

### التطبيق (الدفعة 2)

أضف في `docker-compose.yml` تحت `command:` لـMySQL:
```yaml
command:
  - --innodb_buffer_pool_size=512M
  - --innodb_log_file_size=128M
  - --innodb_flush_log_at_trx_commit=2
```

أو عبر متغير بيئة:
```yaml
environment:
  - INNODB_BUFFER_POOL_SIZE=512M
```

### معيار القبول

- `docker stats isp_mysql` يظهر استخدام < 1.5GB
- MySQL مستقر (لا restart loop)
- `/health` = 200
- نسبة الإصابة تبقى > 99%

## مؤجل

- **ضغط binlog**: لا (3.7GB على قرص 17% — لا حاجة)
- **تقليل binlog retention**: لا (30 يوم = نافذة استرجاع آمنة)
- **فهارس radacct**: لا (10 فهارس موجودة، 3 تغطي acctstoptime — كافية)

## مراجع

- [MySQL Memory Configuration](https://dev.mysql.com/doc/refman/8.0/en/innodb-configuration.html)
- [Docker Memory Limits](https://docs.docker.com/config/containers/resource_constraints/)
