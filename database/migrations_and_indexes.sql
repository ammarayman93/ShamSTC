-- ============================================================================
-- migrations_and_indexes.sql  —  MySQL 8.0
-- سكربت idempotent: يمكن تشغيله مرات عديدة دون أخطاء ولا يكرر فهارس موجودة.
-- ملاحظة: صيغة CREATE INDEX IF NOT EXISTS غير مدعومة في MySQL 8.0 (MariaDB فقط)،
-- لذلك نستخدم إجراءاً مساعداً يفحص information_schema قبل الإنشاء.
--
-- التشغيل:
--   mysql -h 127.0.0.1 -P 3309 -u root -p isp_system < database/migrations_and_indexes.sql
-- يجب أن يمتلك المستخدم صلاحية على قاعدتَي isp_system و radius.
-- ============================================================================

DELIMITER $$

DROP PROCEDURE IF EXISTS shamstc_add_index $$
CREATE PROCEDURE shamstc_add_index(
    IN p_schema VARCHAR(64),
    IN p_table  VARCHAR(64),
    IN p_index  VARCHAR(64),
    IN p_cols   TEXT
)
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM information_schema.statistics
        WHERE table_schema = p_schema
          AND table_name   = p_table
          AND index_name   = p_index
    ) THEN
        SET @sql = CONCAT('CREATE INDEX `', p_index, '` ON `', p_schema, '`.`', p_table, '` (', p_cols, ')');
        PREPARE s FROM @sql;
        EXECUTE s;
        DEALLOCATE PREPARE s;
    END IF;
END $$

DELIMITER ;

-- ============================================================================
-- قاعدة بيانات التطبيق (isp_system)
-- ============================================================================
-- الانتباه: الإجراء يغلّف الأعمدة بقوسين بنفسه، فلا تُضف قوسين في الوسيلة
-- الأخيرة — `'(Status)'` تولّد `((Status))` وتقرؤها MySQL 8 فهرساً تعبيرياً.
-- أعمدة Status/Region نص بلا HasMaxLength أي LONGTEXT، وفهرسة TEXT بلا طول
-- ترفضها MySQL بالخطأ 1170، لذلك تُذكر بادئة كما في Data/DatabaseUpgrader.cs.

CALL shamstc_add_index(DATABASE(), 'Clients', 'IX_Clients_Status', 'Status(32)');
CALL shamstc_add_index(DATABASE(), 'Clients', 'IX_Clients_MikroTikServerId', 'MikroTikServerId');
CALL shamstc_add_index(DATABASE(), 'Subscriptions', 'IX_Subscriptions_ClientId_EndDate', 'ClientId, EndDate');
CALL shamstc_add_index(DATABASE(), 'Subscriptions', 'IX_Subscriptions_IsActive_EndDate', 'IsActive, EndDate');
CALL shamstc_add_index(DATABASE(), 'Invoices', 'IX_Invoices_ClientId_Status', 'ClientId, Status(32)');
CALL shamstc_add_index(DATABASE(), 'Invoices', 'IX_Invoices_Status_DueDate', 'Status(32), DueDate');
CALL shamstc_add_index(DATABASE(), 'Invoices', 'IX_Invoices_SubscriptionId', 'SubscriptionId');
CALL shamstc_add_index(DATABASE(), 'CashBoxTransactions', 'IX_CashBoxTransactions_CashBoxId_CreatedAt', 'CashBoxId, CreatedAt');
CALL shamstc_add_index(DATABASE(), 'MikroTikDevices', 'IX_MikroTikDevices_Region', 'Region(64)');

-- ============================================================================
-- قاعدة بيانات FreeRADIUS (radius)
-- فهارس compound تسرّع: الجلسات النشطة، سجل محاولات الدخول، والفوترة حسب المستخدم
-- ============================================================================

CALL shamstc_add_index('radius', 'radcheck',   'radcheck_username_idx',    'username(32)');
CALL shamstc_add_index('radius', 'radreply',   'radreply_username_idx',    'username(32)');
CALL shamstc_add_index('radius', 'radacct',    'radacct_username_idx',     'username(32)');
CALL shamstc_add_index('radius', 'radacct',    'radacct_acctstoptime_idx', 'acctstoptime');
CALL shamstc_add_index('radius', 'radacct',    'radacct_user_stop_idx',    'username(32), acctstoptime');
CALL shamstc_add_index('radius', 'radpostauth','radpostauth_user_date_idx','username(32), authdate');

DROP PROCEDURE IF EXISTS shamstc_add_index;
