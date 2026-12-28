-- حصرٌ للقراءةِ فقط: رسمُ الدورِ في قاعدةِ الإنتاجِ.
-- لا يُطبَعُ اسمُ موظفٍ ولا كلمةُ مرورٍ؛ المخرَجُ عدّاداتٌ ورسومُ الأدوارِ نفسِها.
-- الهدفُ رقمٌ واحدٌ: كم صفّاً تتحرّكُ وسُمُ جلستِهِ عندَ أولِ طلبٍ بعدَ النشرِ؟
--
-- التعريفُ المعتمدُ هنا هوَ الفرقُ بينَ الصيغتَينِ لا بينَ الورقةِ والكتالوجِ:
--   ما قبلَ الوصلِ:  الختمُ يحملُ (الدورُ مجرَّدٌ من البياضِ) أو «Employee» إن فرغَ
--   ما بعدَ الوصلِ:  الختمُ يحملُ رسمَ الكتالوجِ إن عرفَ الكتالوجُ حروفَ المجرَّدِ،
--                    والمجرَّدُ نفسُهُ إن جهلَهُ، و«Employee» إن فرغَ.
-- لذلكَ البياضُ يُحذَفُ من الطَّرفينِ معاً لا من القلبِ (w)، كما يفعلُ «Trim» في الشيفرةِ،
-- فلا يُنسَبَ تحرُّكٌ لبياضٍ لأنَّ الفرقَ بينَ الصيغتَينِ في البياضِ الطَّرفيِّ معدومٌ أصلاً.
-- والبياضُ الداخليُّ يبقى في الصيغتَينِ: من خزَّنَ «sales person» يقرَأُ لهُ الكتالوجُ
-- جهلاً، فلو حُذِفَ كلُّ بياضٍ لانضمَّتِ الحروفُ وصارَ رسمُهُ مطابقاً لـ«SalesPerson»
-- فعُدَّ متحرِّكاً وهوَ لا يتحرَّكُ. والمقيسُ إذنْ:
--   • محارفُ التنسيقِ الخفيَّةُ (U+200B/200C/200D/FEFF) — تُحذَفُ عندَ حدودِ الكتالوجِ لا عندَ الصيغةِ القديمةِ
--   • خلافُ الأحرفِ الكبيرةِ والصغيرةِ عن رسمِ الكتالوجِ
-- وكلُّ نقوشِ الأنماطِ والكتاباتِ صريحةُ التسويةِ (utf8mb4، لا سلاسلُ ثنائيَّةٌ) لأنَّ
-- تسويةَ الإنتاجِ مجهولةٌ حتّى يُعلنَها الفصلُ صفرٌ، والمقصودُ قاعدةُ الشيفرةِ لا العمودِ.
-- USE `isp_system`;
START TRANSACTION READ ONLY;

-- ===== صفرٌ: البصمةُ قبلَ الافتراضِ =====
-- اسمُ الجدولِ وتسويتُهُ وقاعدةُ الاتصالِ تُقرَآنِ من هذا القرصِ لا من شيفرةٍ: دقةُ كلِّ
-- عدٍّ تحتَها تعتمدُ على أنَّ المقارنةَ الافتراضيَّةً تُساوي الحروفَ وتُهملُ الفراغَ اللاحقَ.
-- الأولى تُعلنُ أينَ تسكنُ الجدوالُ فعلاً؛ إن خالفَ اسمُها قاعدةَ الاتصالِ فألغِ التعليقَ عن
-- السطرِ فوقَ «START TRANSACTION» وأعدِ التشغيلَ، وإلا كانَ كلُّ عدٍّ صفراً على جدولٍ فارغٍ.
SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_COLLATION
FROM information_schema.TABLES
WHERE TABLE_NAME IN ('Users', 'RolePermissions')
ORDER BY TABLE_SCHEMA, TABLE_NAME;
SELECT DATABASE() AS connected_schema, @@collation_database AS db_collation,
       @@lower_case_table_names AS lctn, @@character_set_client AS client_charset;
SELECT TABLE_NAME, TABLE_COLLATION
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME IN ('Users', 'RolePermissions');

-- ===== د١) الجردُ الحرفيُّ: كلُّ رسمٍ موجودٍ في عمودِ الدورِ، بايتً بايتً =====
-- التجميعُ على CAST(... AS BINARY) لأنَّ تسويةَ الجدولِ تدمجُ «employee» معَ «Employee»
-- وتُذيبُ الفراغَ اللاحقَ، فلا يظهرُ فرقٌ لو تُرِكَتِ المقارنةُ على راحتِها.
-- هذه القائمةُ هي المرجعُ: كلُّ رسمٍ فيها يُعرَفُ مصيرُ ختمِهِ بحارسِ التطبيعِ
-- (RoleCanonicalisationTests)، فالعدُّ هنا يُقلُّ والشرحُ هناك.
SELECT CAST(u.Role AS BINARY) AS role_spelling,
       LENGTH(u.Role)         AS bytes,
       COUNT(*)               AS rows_total,
       SUM(u.Status = 'Active') AS rows_active
FROM Users u
GROUP BY CAST(u.Role AS BINARY), LENGTH(u.Role)
ORDER BY rows_total DESC;

-- ===== د٢) الحصيلةُ: كم ختمًا يتحرّكُ وكم يبقى =====
WITH base AS (
  SELECT u.Id, u.Status,
         CAST(u.Role AS BINARY) AS spelling,
         REPLACE(REPLACE(REPLACE(REPLACE(IFNULL(u.Role, ''),
             _utf8mb4 0xE2808B, ''), _utf8mb4 0xE2808C, ''),
             _utf8mb4 0xE2808D, ''), _utf8mb4 0xEFBBBF, '') AS stripped,
         IFNULL(u.Role, '') AS untouched
  FROM Users u
), norm AS (
  SELECT b.Id, b.Status, b.spelling,
         -- الحذفُ عندَ الطَّرفينِ لا من القلبِ: «Trim» في الشيفرةِ يتركُ الفراغَ الداخليَّ،
         -- فمن خزَّنَ «sales person» يبقى مجهولاً عندَ الكتالوجِ هنا أيضًا — والحذفُ العامُ
         -- كانَ يجمعُ الحروفَ فيصنعُ مطابقَةً لا تراها الشيفرةُ ويُبالِغُ في العددِ.
         REGEXP_REPLACE(REPLACE(b.stripped,  _utf8mb4 0xC2A0, ' '),
                        '^[[:space:]]+|[[:space:]]+$', '') AS w_new,
         REGEXP_REPLACE(REPLACE(b.untouched, _utf8mb4 0xC2A0, ' '),
                        '^[[:space:]]+|[[:space:]]+$', '') AS w_old
  FROM base b
), cut AS (
  SELECT n.Id, n.Status, n.spelling, n.w_new, n.w_old,
         -- المطابقةُ الحسّاسةُ للأحرفِ صريحةُ التسويةِ: القرصُ قد يكونُ «_ai_ci» أو
         -- «_unicode_ci» أو حسّاسًا أصلاً، والمقصودُ هنا قاعدةُ الشيفرةِ لا قاعدةُ العمودِ.
         (SELECT c.canonical FROM (
              SELECT 'Admin' AS canonical UNION ALL SELECT 'Accountant' UNION ALL SELECT 'Employee'
              UNION ALL SELECT 'Support' UNION ALL SELECT 'Technician' UNION ALL SELECT 'SalesPerson') c
          WHERE c.canonical = n.w_new COLLATE utf8mb4_unicode_ci
          LIMIT 1) AS cat_hit
  FROM norm n
), stamp AS (
  SELECT s.Id, s.Status, s.spelling,
         CASE WHEN s.w_old = '' THEN 'Employee' ELSE s.w_old END AS old_paper,
         CASE WHEN s.cat_hit IS NOT NULL THEN s.cat_hit
              WHEN s.w_new = '' THEN 'Employee'
              ELSE s.w_new END AS new_paper
  FROM cut s
)
SELECT IF(CAST(old_paper AS BINARY) = CAST(new_paper AS BINARY),
          'keeps_the_stamp', 'moves_the_stamp') AS stamp_fate,
       COUNT(*)                                  AS rows_total,
       SUM(Status = 'Active')                    AS rows_active
FROM stamp
GROUP BY stamp_fate
ORDER BY stamp_fate;

-- ===== د٣) سببُ التحرُّكِ: محرفٌ خفيٌّ أمْ خلافُ حروفٍ فقط؟ =====
-- يفصلُ «إعادةُ دخولٍ لأنَّ أحداً لصقَ اسماً من مكانٍ آخرَ» عن «إعادةُ دخولٍ لأنَّ
-- أحداً كتبَ الدورَ صغيراً»، والأخيرةُ قد تكونُ صفراً على قرصٍ نظيفٍ فتسقطَ النافذةُ.
WITH base AS (
  SELECT u.Id, u.Status,
         REPLACE(REPLACE(REPLACE(REPLACE(IFNULL(u.Role, ''),
             _utf8mb4 0xE2808B, ''), _utf8mb4 0xE2808C, ''),
             _utf8mb4 0xE2808D, ''), _utf8mb4 0xEFBBBF, '') AS stripped,
         IFNULL(u.Role, '') AS untouched
  FROM Users u
), norm AS (
  SELECT b.Id, b.Status, b.stripped, b.untouched,
         -- والتسويةُ هنا كالتسويةِ في د٢ حرفٌ بحرفٍ: عدَدُ المتحرِّكينَ في د٢ هو مجموعُ
         -- أسبابِ د٣، فإنِ اختلَفَ المقيسانِ بسطرٍ واحدٍ كانَ الاختلافُ في الورقةِ لا في القرصِ.
         REGEXP_REPLACE(REPLACE(b.stripped,  _utf8mb4 0xC2A0, ' '),
                        '^[[:space:]]+|[[:space:]]+$', '') AS w_new,
         REGEXP_REPLACE(REPLACE(b.untouched, _utf8mb4 0xC2A0, ' '),
                        '^[[:space:]]+|[[:space:]]+$', '') AS w_old
  FROM base b
), cut AS (
  SELECT n.Id, n.Status, n.stripped, n.untouched, n.w_new, n.w_old,
         (SELECT c.canonical FROM (
              SELECT 'Admin' AS canonical UNION ALL SELECT 'Accountant' UNION ALL SELECT 'Employee'
              UNION ALL SELECT 'Support' UNION ALL SELECT 'Technician' UNION ALL SELECT 'SalesPerson') c
          WHERE c.canonical = n.w_new COLLATE utf8mb4_unicode_ci
          LIMIT 1) AS cat_hit
  FROM norm n
), stamp AS (
  SELECT s.Status, s.w_new, s.w_old,
         CASE WHEN s.w_old = '' THEN 'Employee' ELSE s.w_old END AS old_paper,
         CASE WHEN s.cat_hit IS NOT NULL THEN s.cat_hit
              WHEN s.w_new = '' THEN 'Employee'
              ELSE s.w_new END AS new_paper,
         CHAR_LENGTH(s.untouched) <> CHAR_LENGTH(s.stripped) AS had_invisible
  FROM cut s
)
SELECT CASE
         WHEN CAST(old_paper AS BINARY) = CAST(new_paper AS BINARY) THEN 'keeps_the_stamp'
         WHEN had_invisible THEN 'invisible_present'
         ELSE 'case_only'
       END AS reason,
       COUNT(*)                 AS rows_total,
       SUM(Status = 'Active')   AS rows_active
FROM stamp
GROUP BY reason
ORDER BY rows_total DESC;

-- ===== د٤) قوالبُ الأدوارِ القديمةُ: رسمُ الدورِ في لوحةِ المنحِ =====
-- الطورُ الثانيُ أثبتَ على القرصِ المعزولِ أنَّ صفّاً بـ«employee» صغيراً يعيشُ تحتَ
-- مفتاحٍ فريدٍ لا يميّزُ الحروفَ. هنا نقيسُ الإنتاجَ: كم زوجاً مخزَّنٌ برسمٍ خارجَ
-- الكتالوجِ بايتً بايتً؟ مثلُ هذا الدورِ لا تُرجِعُ لهُ القراءةَ الحسّاسةُ للحالَ شيئاً.
SELECT CAST(rp.Role AS BINARY) AS role_spelling,
       COUNT(*)                AS grants_total
FROM RolePermissions rp
GROUP BY CAST(rp.Role AS BINARY)
ORDER BY grants_total DESC;

SELECT SUM(CASE WHEN CAST(rp.Role AS BINARY) NOT IN
        ('Admin','Accountant','Employee','Support','Technician','SalesPerson')
        THEN 1 ELSE 0 END) AS grants_off_catalogue_bytes,
       COUNT(*)            AS grants_total
FROM RolePermissions rp;

-- ===== د٥) بصمةٌ إجماليةٌ للوحةِ (للتوثيقِ فقط) =====
SELECT COUNT(*) AS users_total,
       SUM(Status = 'Active') AS users_active,
       (SELECT COUNT(*) FROM RolePermissions) AS grants_total
FROM Users;

-- ونافذةُ إعادةِ الدخولِ تُعدُّ النشِطَ وحدَهُ بحرفِهِ: إن كانَ للحالةِ رسمٌ آخرُ في هذا
-- القرصِ كانَ العدُّ أقلَّ من الحقيقةِ بلا علمٍ، وهذا الجردُ يثبتُ الافتراضَ لا يفترضُهُ.
SELECT CAST(Status AS BINARY) AS status_spelling,
       COUNT(*)               AS rows_total
FROM Users
GROUP BY CAST(Status AS BINARY)
ORDER BY rows_total DESC;

-- ===== د٦) الأثرُ الثاني للنشرِ: كم سؤالِ تنفيذٍ كانَ فارغاً فرجعَ ممتلئاً؟ =====
-- «EffectiveAsync» هو الذي يُجيبُ عن «[HasPermission]»، وكانَ يسألُ جدولَ المنحِ بالرسمِ الخامِ.
-- فمن لا يُطابِقُ رسمُهُ اسمَ دورِهِ بميزانِ هذا القرصِ كانَ جوابُهُ فراغاً: بابٌ من الورقةِ
-- مفتوحٌ وقائمةُ الحارسِ فارغةٌ. بعدَ الطورِ الثالثِ ترجعُ لهُ قائمةُ دورِهِ، وهذا ليسَ
-- إعادةَ دخولٍ بل صلاحياتٌ تثبتُ لصاحبِها، فلا يُقرَّرُ النشرُ قبلَ معرفةِ عددِهِ.
-- وميزانُ السؤالِ القديمِ هنا هو تسويةُ عمودِ «Users.Role» لا عمودِ المنحِ: الطرفُ الآخرُ
-- حرفٌ من الكتالوجِ والعمودُ يُرجِّحُ تسويتَهُ عليهِ؛ فإن أعلنتْ «صفرٌ» تسويتين مختلفتينِ
-- للجدولينِ قُرِئَ هذا العددُ تقريباً لا حكماً، وعُبِّرَ عنهُ من د٤.
-- وأشكالُ الرسمِ مقيسةٌ لا مستقراةٌ، على تسويةٍ عابرةٍ للحروفِ وازنةٍ للطرفِ (unicode_ci):
-- البياضُ البادئُ ومحرفُ الجدولِ المتأخِّرُ لا تُجيبُ التسويةُ فيهما فيكسِبُ السؤالُ، وأمّا
-- متأخِّرُ المسافةِ و«nbsp» ومحارفُ التنسيقِ (U+200B/FEFF) فتُجيبُ فيهِ ولو جحدَتْهُ «Trim»
-- عندَ الختمِ. من هنا كانَ الكاسبونَ أقلَّ من المتحرِّكينَ في د٢: سؤالانِ لا سؤالٌ واحدٌ. على القرصِ
-- الصناعيِّ — ثمانيةَ عشرَ صفاً — يتحرَّكُ ختمُ سبعةٍ، ولا يكسِبُ السؤالُ التنفيذِيُّ إلّا
-- صفَّينِ (« ADMIN\t» و«  Support  »)، فلا يُكتَفى بأحدِهما عنِ الآخرِ قبلَ النافذةِ.
WITH base AS (
  SELECT u.Id, u.Status,
         REPLACE(REPLACE(REPLACE(REPLACE(IFNULL(u.Role, ''),
             _utf8mb4 0xE2808B, ''), _utf8mb4 0xE2808C, ''),
             _utf8mb4 0xE2808D, ''), _utf8mb4 0xEFBBBF, '') AS stripped,
         IFNULL(u.Role, '') AS untouched
  FROM Users u
), norm AS (
  SELECT b.Id, b.Status, b.untouched,
         REGEXP_REPLACE(REPLACE(b.stripped,  _utf8mb4 0xC2A0, ' '),
                        '^[[:space:]]+|[[:space:]]+$', '') AS w_new
  FROM base b
), asked AS (
  SELECT n.Id, n.Status,
         -- السؤالُ الجديدُ بقاعدةِ الشيفرةِ: حسّاسٌ للأحرفِ صريحُ التسويةِ.
         (SELECT c.canonical FROM (
              SELECT 'Admin' AS canonical UNION ALL SELECT 'Accountant' UNION ALL SELECT 'Employee'
              UNION ALL SELECT 'Support' UNION ALL SELECT 'Technician' UNION ALL SELECT 'SalesPerson') c
          WHERE c.canonical = n.w_new COLLATE utf8mb4_unicode_ci
          LIMIT 1) AS new_hit,
         -- والسؤالُ القديمُ بميزانِ العمودِ وحدَهُ: لا «COLLATE» هنا لأنَّ الصيغةَ كانتْ
         -- «rp.Role == raw» على القرصِ، والعمودُ يُرجِّحُ تسويتَهُ على حرفِ الاتصالِ.
         (SELECT c.canonical FROM (
              SELECT 'Admin' AS canonical UNION ALL SELECT 'Accountant' UNION ALL SELECT 'Employee'
              UNION ALL SELECT 'Support' UNION ALL SELECT 'Technician' UNION ALL SELECT 'SalesPerson') c
          WHERE c.canonical = n.untouched
          LIMIT 1) AS raw_hit
  FROM norm n
)
SELECT CASE WHEN a.new_hit IS NULL THEN 'no_template_to_gain'
            WHEN a.raw_hit IS NULL THEN 'enforcement_gains_the_template'
            ELSE 'enforcement_unchanged'
       END AS enforcement_fate,
       COUNT(*)                AS rows_total,
       SUM(a.Status = 'Active') AS rows_active
FROM asked a
GROUP BY enforcement_fate
ORDER BY enforcement_fate;

COMMIT;
