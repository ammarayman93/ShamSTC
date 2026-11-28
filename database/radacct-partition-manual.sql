-- ============================================================================
-- radacct-partition-manual.sql  —  MySQL 8.0
-- تقسيم جدول radacct شهرياً (RANGE على TO_DAYS(acctstarttime)).
--
-- شغّله يدوياً في نافذة صيانة هادئة — الخطوتان 2 و3 يعيدان بناء الجدول كامل
-- (قفل كتابة مؤقت على radacct فقط). كل التسلسل مُختبَر على MySQL 8.0.45.
--
-- التشغيل (على قاعدة RADIUS يلي فيها radacct — عدّل -D):
--   mysql -h 127.0.0.1 -u root -p -D radius < database/radacct-partition-manual.sql
--
-- بديل آلي: RadacctMaintenanceService عند الإقلاع مع
-- "Radacct": { "PartitioningEnabled": true } — يطبق نفس التسلسل بالضبط،
-- وبعدها يضمن أقسام الشهور القادمة تلقائياً كل ليلة الساعة 2.
-- ============================================================================

-- ---------------------------------------------------------------------------
-- خطوة 1: صفوف بدون acctstarttime تمنع إضافة الـ PK (خطأ 1138 Invalid use of NULL)
-- نعوّض بآخر تحديث جلسة، أو بالوقت الحالي إن ما في.
-- ---------------------------------------------------------------------------
UPDATE radacct
SET acctstarttime = COALESCE(acctupdatetime, NOW())
WHERE acctstarttime IS NULL;

-- ---------------------------------------------------------------------------
-- خطوة 2: المفتاح الأساسي لازم يشمل عمود التقسيم، وكل مفتاح فريد لازم يحويه
-- (قيود MySQL على التقسيم). acctuniqueid يتحول من UNIQUE لعادي بنفس الاسم —
-- ملاحظة سلوك: بعدها يصير مسموح تكرار acctuniqueid.
-- ---------------------------------------------------------------------------
ALTER TABLE radacct
  DROP PRIMARY KEY,
  DROP INDEX acctuniqueid,
  ADD PRIMARY KEY (radacctid, acctstarttime),
  ADD INDEX acctuniqueid (acctuniqueid);

-- ---------------------------------------------------------------------------
-- خطوة 3: التقسيم الشهري. عدّل التواريخ:
--   p_history    يمسك كل التاريخ الأقدم (قبل الشهر الحالي)
--   p<YYYYMM>    قسم كل شهر — RadacctMaintenanceService بإنشائهم للشهور الجاية تلقائياً
--   p_future     صيدة الجدول (MAXVALUE) — الأقسام الجديدة بتنفصل منها
-- ---------------------------------------------------------------------------
ALTER TABLE radacct
  PARTITION BY RANGE (TO_DAYS(acctstarttime)) (
    PARTITION p_history VALUES LESS THAN (TO_DAYS('2026-11-01')),
    PARTITION p202611   VALUES LESS THAN (TO_DAYS('2026-12-01')),
    PARTITION p202612   VALUES LESS THAN (TO_DAYS('2027-01-01')),
    PARTITION p_future  VALUES LESS THAN (MAXVALUE)
  );

-- ---------------------------------------------------------------------------
-- تحقق: لازم تشوف 4 أقسام والـ PK بيحوي radacctid وacctstarttime
-- ---------------------------------------------------------------------------
SELECT partition_name, partition_description
FROM information_schema.partitions
WHERE table_schema = DATABASE() AND table_name = 'radacct';

SHOW CREATE TABLE radacct;
