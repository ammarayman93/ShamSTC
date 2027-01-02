using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace ISPSystem.Data
{
    /// <summary>
    /// مرفّع المخطط: يضيف الجداول والأعمدة الجديدة على قاعدة بيانات قائمة.
    /// لماذا؟ لأن EnsureCreated() لا يفعل شيئاً على قاعدة موجودة — لا ينشئ الجداول الجديدة
    /// ولا يضيف الأعمدة. المشروع لا يستخدم EF Migrations، لذا كل تغيير مخطط يمرّ من هنا.
    /// كل العملية idempotent: آمنة للتكرار عند كل إقلاع.
    ///
    /// كل عبارة DDL تُنفَذ معزولة: عبارة فاشلة تُسجَّل في <see cref="Failures"/> ولا
    /// تُسقط بقية الترقية. السبب تجربة واقعة: فهرس مرفوض من MySQL كان يوقف المنهج كله
    /// صامتاً، فيبقى نصف المخطط غير مبنيّ والتطبيق يقلع كأن شيئاً لم يكن.
    /// </summary>
    public static class DatabaseUpgrader
    {
        private static readonly object Gate = new();
        private static List<string> _failures = new();

        /// <summary>إخفاقات آخر عملية ترقية في هذا العملية (فارغة إن لم تُنفَّذ ترقية بعد).</summary>
        public static IReadOnlyList<string> Failures
        {
            get { lock (Gate) return _failures.ToArray(); }
        }

        /// <summary>وقت آخر محاولة ترقية، أو null إن لم يُستدعَ Upgrade بعد.</summary>
        public static DateTime? LastRunAt { get; private set; }

        /// <summary>هل مرّت ترقية واحدة على الأقل في هذه الجلسة.</summary>
        public static bool HasRun => LastRunAt.HasValue;

        /// <summary>
        /// إخفاق يُكتشف خارج الترقية نفسها (EnsureCreated أو SeedData في Program.cs).
        /// يذهب إلى نفس قائمة <see cref="Failures"/> ليظهر على GET /api/schema/status
        /// بدل أن يُبتلَع عند الإقلاع.
        /// </summary>
        public static void RecordStartupFailure(Exception ex)
        {
            if (ex == null) return;
            var line = $"Startup: {ex.GetType().Name}: {ex.Message}";
            lock (Gate) _failures.Add(line);
            Console.Error.WriteLine("⛔ DatabaseUpgrader: تهيئة القاعدة أكملت نصفاً — " + line);
        }

        internal static string MakeResumable(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return sql;
            var trimmed = sql.TrimStart();
            return trimmed.StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Insert(12, " IF NOT EXISTS")
                : sql;
        }

        /// <summary>
        /// إضافةُ طولٍ إلى أعمدة النص الطويل داخل قائمة أعمدة فهرس.
        /// لماذا؟ لأن MySQL يرفض المفتوحَ بلا طول على TEXT/LONGTEXT بالخطإ 1170، والعبارة
        /// المرفوضة هنا تُسجَّل وتُتجاوَز — فتغيب الفهارس عن قاعدةٍ قديمةٍ بصمتٍ.
        /// لا تُمَسُّ الرموزُ التي تحملُ طولاً أصلاً (`Key`(64)) ولا التي بينَها تعبيرٌ دالّيٌّ،
        /// ويُبقي الرمزُ ترتيبَهُ ASC/DESC بعدَ القوسينِ.
        /// </summary>
        internal static string PrefixTextColumns(string cols, Func<string, bool> isLongText, int prefix = 64)
        {
            if (string.IsNullOrWhiteSpace(cols) || isLongText == null) return cols;

            var text = cols.Trim();
            bool wrapped = text.StartsWith("(") && text.EndsWith(")");
            var parts = (wrapped ? text.Substring(1, text.Length - 2) : text).Split(',');

            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                parts[i] = part;
                if (part.Length == 0) continue;

                int space = part.IndexOf(' ');
                var head = space < 0 ? part : part.Substring(0, space);
                // رمزٌ مركّب (طولٌ موجود أو تعبيرٌ دالّي) — لا يُلمَس.
                if (head.Contains("(")) continue;

                var name = head.Trim('`');
                if (name.Length == 0 || !isLongText(name)) continue;

                var tail = space < 0 ? string.Empty : part.Substring(space);
                // الاسمُ يعودُ كما كُتِبَ: مَن أحاطَهُ بالعلاماتِ أبقاها، ومَن لم يُحطْهُ
                // لا تتغيّرُ عبارتُهُ عمّا كانَ المرقّعُ يكتبُها قبلَ القياسِ.
                parts[i] = $"{head}({prefix}){tail}";
            }

            var joined = string.Join(", ", parts);
            return wrapped ? $"({joined})" : joined;
        }

        internal static bool IsCreateIndex(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return false;
            var trimmed = sql.TrimStart();
            return trimmed.StartsWith("CREATE INDEX ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("CREATE UNIQUE INDEX ", StringComparison.OrdinalIgnoreCase);
        }

        private static void Fail(string sql, Exception ex)
        {
            var statement = sql.Length > 160 ? sql.Substring(0, 160) + "…" : sql;
            var line = $"{ex.GetType().Name}: {statement}  ⟵  {ex.Message}";
            lock (Gate) _failures.Add(line);
            // الطباعة هنا لا في المستدعي: استدعاء البرنامج يبتلع الاستثناءات
            Console.Error.WriteLine("⚠️ DatabaseUpgrader: عبارة مرفوضة — " + line);
        }

        public static void Upgrade(AppDbContext context, IConfiguration config = null)
        {
            DbConnection conn = context.Database.GetDbConnection();
            bool wasOpen = conn.State == ConnectionState.Open;
            if (!wasOpen) conn.Open();

            lock (Gate) _failures = new();
            LastRunAt = DateTime.Now;

            try
            {
                using var cmd = conn.CreateCommand();

                // EnsureCreated يتخطّى القاعدة إن وجد جدول RADIUS؛ لا جدول تطبيق يعني أن النموذج يُبنى كاملاً.
                var modelTables = context.Model.GetEntityTypes()
                    .Select(entity => entity.GetTableName())
                    .Where(table => !string.IsNullOrEmpty(table))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE()";
                cmd.Parameters.Clear();
                var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var tableReader = cmd.ExecuteReader())
                    while (tableReader.Read()) existingTables.Add(tableReader.GetString(0));
                if (modelTables.Any(table => !existingTables.Contains(table)))
                {
                    try
                    {
                        var model = context.GetService<IDesignTimeModel>().Model;
                        var operations = context.GetService<IMigrationsModelDiffer>()
                            .GetDifferences(null, model.GetRelationalModel());
                        var commands = context.GetService<IMigrationsSqlGenerator>()
                            .Generate(operations, model);
                        foreach (var command in commands)
                        {
                            try
                            {
                                cmd.CommandText = MakeResumable(command.CommandText);
                                cmd.Transaction = null;
                                cmd.Parameters.Clear();
                                cmd.ExecuteNonQuery();
                            }
                            catch (MySqlException ex) when (ex.Number == 1061 && IsCreateIndex(command.CommandText))
                            {
                                // EF emits indexes separately; a preserved table already has them.
                            }
                            catch (MySqlException ex) when (ex.Number == 1072 && IsCreateIndex(command.CommandText))
                            {
                                // قاعدةٌ أقدمُ من المرحلةِ الأولى: الفرقُ يسبقُ الكتلةَ اليدوية، فعمودٌ
                                // لم يُبذَر بعدُ يُسقطُ فهرسَهُ برقمِ 1072 — والفهرسُ هنا سابقٌ لا مفقود:
                                // الكتلةُ أدناه تُضيفُ العمودَ ثم تُعيدُ بناءَ فهرسِها، وهو ما يثبتُهُ
                                // اختبارُ الترقيةِ من نسخةٍ قديمةٍ جداً بأنَّ الفهرسَ موجودٌ في النهاية.
                            }
                            catch (Exception ex)
                            {
                                Fail(command.CommandText, ex);
                            }
                        }
                    }
                    catch (Exception ex) { Fail("CREATE TABLES for application model", ex); }
                }

                bool TableExists(string name)
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = @n";
                    var p = cmd.CreateParameter(); p.ParameterName = "n"; p.Value = name; cmd.Parameters.Clear(); cmd.Parameters.Add(p);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }

                bool ColumnExists(string table, string column)
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = @n AND column_name = @c";
                    cmd.Parameters.Clear();
                    var p1 = cmd.CreateParameter(); p1.ParameterName = "n"; p1.Value = table; cmd.Parameters.Add(p1);
                    var p2 = cmd.CreateParameter(); p2.ParameterName = "c"; p2.Value = column; cmd.Parameters.Add(p2);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }

                void Exec(string sql)
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.Clear();
                    try { cmd.ExecuteNonQuery(); }
                    catch (Exception ex) { Fail(sql, ex); }
                }

                // حارس تغيير قابلية التكرار: ALTER MODIFY يعيد بناء الجدول في InnoDB،
                // فلا يُنفَّذ إلا حين يكون العمود NOT NULL فعلاً.
                bool IsNullable(string table, string column)
                {
                    cmd.CommandText = @"SELECT IS_NULLABLE FROM information_schema.columns
                        WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c";
                    cmd.Parameters.Clear();
                    var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = table; cmd.Parameters.Add(pt);
                    var pc = cmd.CreateParameter(); pc.ParameterName = "c"; pc.Value = column; cmd.Parameters.Add(pc);
                    var v = cmd.ExecuteScalar();
                    return v != null && string.Equals(v.ToString(), "YES", StringComparison.OrdinalIgnoreCase);
                }

                bool IndexExists(string table, string index)
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = @t AND index_name = @i";
                    cmd.Parameters.Clear();
                    var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = table; cmd.Parameters.Add(pt);
                    var pi = cmd.CreateParameter(); pi.ParameterName = "i"; pi.Value = index; cmd.Parameters.Add(pi);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }

                bool IndexIsUnique(string table, string index)
                {
                    cmd.CommandText = @"SELECT MIN(NON_UNIQUE) FROM information_schema.statistics
                        WHERE table_schema = DATABASE() AND table_name = @t AND index_name = @i";
                    cmd.Parameters.Clear();
                    var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = table; cmd.Parameters.Add(pt);
                    var pi = cmd.CreateParameter(); pi.ParameterName = "i"; pi.Value = index; cmd.Parameters.Add(pi);
                    var v = cmd.ExecuteScalar();
                    return v != null && v != DBNull.Value && Convert.ToInt32(v) == 0;
                }

                void Note(string message)
                {
                    lock (Gate) _failures.Add(message);
                    Console.Error.WriteLine("ℹ️ DatabaseUpgrader: " + message);
                }

                // قائمة الأعمدة تُمرَّر بين قوسين، مثل "(ClientId, EndDate)".
                // لا نضيف القوسين هنا: `((Status))` يقرأها MySQL 8 كفهرس تعبييري
                // ويرفضها بـ "Functional index on a column is not supported"،
                // فتسقط الترقية كلها على قاعدة قائمة.
                void CreateIndex(string table, string index, string cols)
                {
                    if (!TableExists(table)) return;
                    if (IndexExists(table, index)) return;
                    // القائمةُ تُقاسُ لا تُفترَضُ: القاعدةُ القديمةُ قد يكونُ العمودُ فيها
                    // نصًّا طويلاً، فيرفضُ MySQL المفتوحَ بلا طولٍ (1170) وتُسجَّلُ العبارةُ
                    // في قائمةِ الإخفاقِ، ويغيبُ الفهرسُ بلا جرسٍ في الشاشةِ.
                    Exec($"CREATE INDEX `{index}` ON `{table}` " +
                         $"{PrefixTextColumns(cols, column => IsLongText(table, column))}");
                }

                bool IsTrueConfig(string key)
                {
                    var v = config?[key];
                    return string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) || v == "1";
                }

                bool IsLongText(string table, string column)
                {
                    cmd.CommandText = @"SELECT DATA_TYPE FROM information_schema.columns
                        WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c";
                    cmd.Parameters.Clear();
                    var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = table; cmd.Parameters.Add(pt);
                    var pc = cmd.CreateParameter(); pc.ParameterName = "c"; pc.Value = column; cmd.Parameters.Add(pc);
                    var v = cmd.ExecuteScalar()?.ToString();
                    return v == "longtext" || v == "mediumtext" || v == "text";
                }

                // العمود الطويل لا يقبل مفتوحاً بلا طول، والـ VARCHAR أطول من عمودهِ
                // يرفضه MySQL بـ "Incorrect sub part info" — فالقوسان للنص الطويل وحده.
                string Indexed(string table, string column, int prefix = 0) =>
                    prefix > 0 && IsLongText(table, column) ? $"`{column}`({prefix})" : $"`{column}`";

                if (TableExists("MikroTikDevices") && !ColumnExists("MikroTikDevices", "ConnectionType"))
                    Exec("ALTER TABLE MikroTikDevices ADD COLUMN ConnectionType LONGTEXT NULL DEFAULT ('L2TP')");

                // هوية الراوتر وإصداره كما يقرؤهما الفحص: بلاهما تبقى «متصل» كلمة
                // بلا دليل، ولا يعرف المشغّل بعد سنة أي جهاز يقف خلف هذا الـ IP.
                if (TableExists("MikroTikDevices") && !ColumnExists("MikroTikDevices", "RouterIdentity"))
                    Exec("ALTER TABLE MikroTikDevices ADD COLUMN RouterIdentity VARCHAR(64) NULL");
                if (TableExists("MikroTikDevices") && !ColumnExists("MikroTikDevices", "RouterOsVersion"))
                    Exec("ALTER TABLE MikroTikDevices ADD COLUMN RouterOsVersion VARCHAR(32) NULL");

                // نمطُ الخدمة: البطاقاتُ القائمةُ كلُّها PPPoE، فمن تُركَ بلا قيمةٍ صار
                // راوتره يسأل قوائمَ PPP ولا يقرأ منه HotSpot شيئاً.
                if (TableExists("MikroTikDevices") && !ColumnExists("MikroTikDevices", "ServerMode"))
                    Exec("ALTER TABLE MikroTikDevices ADD COLUMN ServerMode VARCHAR(16) NULL DEFAULT 'PPPoE'");

                if (!TableExists("JournalEntries"))
                {
                    Exec(@"CREATE TABLE JournalEntries (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ReferenceNumber VARCHAR(40) NULL,
                        Date datetime(6) NOT NULL,
                        Description VARCHAR(300) NULL,
                        CreatedBy VARCHAR(80) NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("JournalEntryLines"))
                {
                    Exec(@"CREATE TABLE JournalEntryLines (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        JournalEntryId INT NOT NULL,
                        AccountId INT NOT NULL,
                        Debit DECIMAL(18,2) NOT NULL,
                        Credit DECIMAL(18,2) NOT NULL,
                        KEY IX_JournalEntryLines_JournalEntryId (JournalEntryId),
                        KEY IX_JournalEntryLines_AccountId (AccountId),
                        CONSTRAINT FK_JournalEntryLines_JournalEntries FOREIGN KEY (JournalEntryId)
                            REFERENCES JournalEntries (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_JournalEntryLines_Accounts FOREIGN KEY (AccountId)
                            REFERENCES Accounts (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("FixedAssets"))
                {
                    Exec(@"CREATE TABLE FixedAssets (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        PurchaseCost DECIMAL(18,2) NOT NULL,
                        PurchaseDate datetime(6) NOT NULL,
                        CurrentBookValue DECIMAL(18,2) NOT NULL,
                        DepreciationRate DECIMAL(9,4) NOT NULL,
                        LastDepreciationDate datetime(6) NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("Suppliers"))
                {
                    Exec(@"CREATE TABLE Suppliers (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        Phone VARCHAR(30) NULL,
                        Balance DECIMAL(18,2) NOT NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("CashBoxEntries"))
                {
                    Exec(@"CREATE TABLE CashBoxEntries (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        AccountCode VARCHAR(10) NOT NULL,
                        Currency VARCHAR(5) NOT NULL,
                        ForeignAmount DECIMAL(18,2) NOT NULL,
                        ExchangeRate DECIMAL(18,4) NOT NULL,
                        SypAmount DECIMAL(18,2) NOT NULL,
                        Direction VARCHAR(5) NOT NULL,
                        Source VARCHAR(30) NOT NULL,
                        Reference VARCHAR(80) NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_CashBoxEntries_CreatedAt (CreatedAt)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!ColumnExists("Accounts", "CurrentBalance"))
                    Exec("ALTER TABLE Accounts ADD COLUMN CurrentBalance DECIMAL(18,2) NOT NULL DEFAULT 0");

                // ---- سجل أسعار الصرف ----
                // صندوق الدولار كان يقيّم كل حركة بالسعر الذي يرسله الطلب وحده، فلا
                // سجل يقول ما كان عليه السوق يومها ولا سعر يُقترح تلقائياً.
                if (!TableExists("ExchangeRates"))
                {
                    Exec(@"CREATE TABLE ExchangeRates (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Currency VARCHAR(5) NOT NULL,
                        Rate DECIMAL(18,4) NOT NULL,
                        EffectiveDate datetime(6) NOT NULL,
                        Source VARCHAR(30) NOT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedBy VARCHAR(60) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_ExchangeRates_Currency_Date (Currency, EffectiveDate),
                        KEY IX_ExchangeRates_EffectiveDate (EffectiveDate)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ---- فهارس الدفاتر ----
                // كل حماية من تكرار القيد اليوم هي AnyAsync(ReferenceNumber == …) على عمود
                // غير مفهرس: كل ترحيل يمسح الجدول كاملاً، والاستيراد الجديد يعتمد نفس الفحص
                // ليتخطى ما استُورد سابقاً. الجدول منشؤه EnsureCreated أو هذا الملف، والفهرس
                // غائب في الحالتين على قاعدة قديمة.
                CreateIndex("JournalEntries", "IX_JournalEntries_Date", "(Date)");

                // ---- تفرد مرجع القيد ----
                // كل حواجز اليوم AnyAsync(ReferenceNumber == …) ثم Insert: رحلتان متزامنتان
                // (مرآة صندوق + تسوية، أو ضغطتان على زر) تمرّان بين الفحص والإدراج فيُرحَّل
                // القيد مرتين. الفهرس الفريد ينقل الحاجز إلى القاعدة نفسها.
                // NULL مسموح تكراره في MySQL، فالقيود اليدوية بلا مرجع لا تتعطّل.
                // التحويل لا يُجبَر على قاعدة تحمل تكراراً قديماً: ALTER يُرفض فتُبتلع العبارة
                // في Fail() ويبقى صاحب العمل بلا شرح؛ بل تُحصَى التكرارات وتُسجَّل سبباً ظاهراً.
                if (TableExists("JournalEntries"))
                {
                    cmd.CommandText = @"SELECT COUNT(*) FROM (SELECT ReferenceNumber FROM JournalEntries
                        WHERE ReferenceNumber IS NOT NULL GROUP BY ReferenceNumber HAVING COUNT(*) > 1) d";
                    cmd.Parameters.Clear();
                    int duplicateRefs = Convert.ToInt32(cmd.ExecuteScalar());

                    const string refIndex = "IX_JournalEntries_ReferenceNumber";
                    if (duplicateRefs > 0)
                    {
                        Note($"{duplicateRefs} مرجع مكرر في JournalEntries — الفهرس الفريد مؤجَّل "
                             + "حتى تُسوّى التكرارات (GET /api/accounting/duplicate-references)");
                    }
                    else if (!IndexIsUnique("JournalEntries", refIndex))
                    {
                        if (IndexExists("JournalEntries", refIndex))
                            Exec($"DROP INDEX `{refIndex}` ON JournalEntries");
                        // الطولُ للنص الطويل وحده؛ المرجعُ في النموذج محدود بـ 40 حرفاً،
                        // فإن كان العمودُ في القاعدة القديمة longtext فالفهرس بلا طولٍ يُرفض 1170.
                        Exec($"CREATE UNIQUE INDEX `{refIndex}` ON JournalEntries " +
                             $"({Indexed("JournalEntries", "ReferenceNumber", 64)})");
                    }
                }

                // ---- فهارس مركبة (المرحلة 4) — idempotent، تُنشأ فقط إن غابت ----
                // أعمدة Status/Region نصوص LONGTEXT (النموذج بلا HasMaxLength)، وMySQL
                // يرفض فهرساً على عمود TEXT بلا بادئة: "BLOB/TEXT column ... used in key
                // specification without a key length". البادئة تكفي لأن القيم قصيرة.
                CreateIndex("Clients", "IX_Clients_Status", "(Status(32))");
                CreateIndex("Clients", "IX_Clients_MikroTikServerId", "(MikroTikServerId)");
                CreateIndex("Subscriptions", "IX_Subscriptions_ClientId_EndDate", "(ClientId, EndDate)");
                CreateIndex("Subscriptions", "IX_Subscriptions_IsActive_EndDate", "(IsActive, EndDate)");
                CreateIndex("Invoices", "IX_Invoices_ClientId_Status", "(ClientId, Status(32))");
                CreateIndex("Invoices", "IX_Invoices_Status_DueDate", "(Status(32), DueDate)");
                CreateIndex("Invoices", "IX_Invoices_SubscriptionId", "(SubscriptionId)");
                CreateIndex("CashBoxTransactions", "IX_CashBoxTransactions_CashBoxId_CreatedAt", "(CashBoxId, CreatedAt)");
                CreateIndex("MikroTikDevices", "IX_MikroTikDevices_Region", "(Region(64))");

                // ---- شبكة وأبراج + IPAM + موزعون ----
                if (!TableExists("TowerSites"))
                {
                    Exec(@"CREATE TABLE TowerSites (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        Code VARCHAR(30) NULL,
                        Region VARCHAR(80) NULL,
                        Location VARCHAR(200) NULL,
                        Latitude DECIMAL(9,6) NULL,
                        Longitude DECIMAL(9,6) NULL,
                        Notes VARCHAR(300) NULL,
                        IsActive TINYINT(1) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_TowerSites_Code (Code)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("NasRouters"))
                {
                    Exec(@"CREATE TABLE NasRouters (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        TowerSiteId INT NULL,
                        MikroTikDeviceId INT NULL,
                        NasIdentifier VARCHAR(80) NULL,
                        ManagementIp VARCHAR(45) NULL,
                        VpnIp VARCHAR(45) NULL,
                        RouterOsVersion VARCHAR(30) NULL,
                        Status VARCHAR(20) NOT NULL,
                        LastSeenAt datetime(6) NULL,
                        CpuLoadPercent DOUBLE NULL,
                        MemoryUsedPercent DOUBLE NULL,
                        UptimeSeconds BIGINT NULL,
                        ActiveSessions INT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_NasRouters_NasIdentifier (NasIdentifier),
                        UNIQUE KEY IX_NasRouters_VpnIp (VpnIp),
                        UNIQUE KEY IX_NasRouters_MikroTikDeviceId (MikroTikDeviceId),
                        KEY IX_NasRouters_TowerSiteId (TowerSiteId),
                        CONSTRAINT FK_NasRouters_TowerSites FOREIGN KEY (TowerSiteId)
                            REFERENCES TowerSites (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_NasRouters_MikroTikDevices FOREIGN KEY (MikroTikDeviceId)
                            REFERENCES MikroTikDevices (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("AccessPoints"))
                {
                    Exec(@"CREATE TABLE AccessPoints (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        TowerSiteId INT NOT NULL,
                        Model VARCHAR(100) NULL,
                        Ssid VARCHAR(80) NULL,
                        ManagementIp VARCHAR(45) NULL,
                        MacAddress VARCHAR(30) NULL,
                        Status VARCHAR(20) NOT NULL,
                        LastSeenAt datetime(6) NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_AccessPoints_TowerSiteId (TowerSiteId),
                        CONSTRAINT FK_AccessPoints_TowerSites FOREIGN KEY (TowerSiteId)
                            REFERENCES TowerSites (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // بصمةُ العلبةِ لا عنوانُها: من قرأِ البرجَ مرَّتينِ بعدَ أن تبدّلَ IPُ
                // القطاعِ كتبَ بطاقةً ثانيةً له، والجردُ يمتلئ أشباحاً.
                if (!ColumnExists("AccessPoints", "MacAddress"))
                    Exec("ALTER TABLE AccessPoints ADD COLUMN MacAddress VARCHAR(30) NULL");

                if (!TableExists("SubscriberCpes"))
                {
                    Exec(@"CREATE TABLE SubscriberCpes (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ClientId INT NOT NULL,
                        AccessPointId INT NULL,
                        Model VARCHAR(100) NULL,
                        SerialNumber VARCHAR(80) NULL,
                        MacAddress VARCHAR(30) NULL,
                        ManagementIp VARCHAR(45) NULL,
                        Status VARCHAR(20) NOT NULL,
                        LastSeenAt datetime(6) NULL,
                        SignalLevel DOUBLE NULL,
                        InstalledAt datetime(6) NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_SubscriberCpes_ClientId (ClientId),
                        KEY IX_SubscriberCpes_AccessPointId (AccessPointId),
                        CONSTRAINT FK_SubscriberCpes_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE RESTRICT,
                        CONSTRAINT FK_SubscriberCpes_AccessPoints FOREIGN KEY (AccessPointId)
                            REFERENCES AccessPoints (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // وصلات PTP: العمود الفقري اللاسلكي بين الأبراج — أسرار الراديو مشفّرة VARCHAR(500)
                if (!TableExists("PtpLinks"))
                {
                    Exec(@"CREATE TABLE PtpLinks (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        FromTowerSiteId INT NULL,
                        ToTowerSiteId INT NULL,
                        FromDeviceId INT NULL,
                        ToDeviceId INT NULL,
                        FromEndpoint VARCHAR(120) NULL,
                        ToEndpoint VARCHAR(120) NULL,
                        IsExternalTower TINYINT(1) NOT NULL,
                        FromModel VARCHAR(100) NULL,
                        FromIp VARCHAR(45) NULL,
                        FromMac VARCHAR(30) NULL,
                        FromSerial VARCHAR(80) NULL,
                        FromPort VARCHAR(40) NULL,
                        FromUsername VARCHAR(80) NULL,
                        FromPassword VARCHAR(500) NULL,
                        FromUnlockKey VARCHAR(500) NULL,
                        ToModel VARCHAR(100) NULL,
                        ToIp VARCHAR(45) NULL,
                        ToMac VARCHAR(30) NULL,
                        ToSerial VARCHAR(80) NULL,
                        ToPort VARCHAR(40) NULL,
                        ToUsername VARCHAR(80) NULL,
                        ToPassword VARCHAR(500) NULL,
                        ToUnlockKey VARCHAR(500) NULL,
                        Band VARCHAR(20) NULL,
                        Frequency VARCHAR(30) NULL,
                        ChannelWidth VARCHAR(20) NULL,
                        Modulation VARCHAR(30) NULL,
                        DistanceKm DOUBLE NULL,
                        CapacityMbps INT NULL,
                        LinkRole VARCHAR(20) NOT NULL,
                        IsBackup TINYINT(1) NOT NULL,
                        Status VARCHAR(20) NOT NULL,
                        LastSeenAt datetime(6) NULL,
                        TxMbps DOUBLE NULL,
                        RxMbps DOUBLE NULL,
                        UtilizationPercent DOUBLE NULL,
                        SignalDbm DOUBLE NULL,
                        ErrorSeconds BIGINT NULL,
                        LastUpAt datetime(6) NULL,
                        LastDownAt datetime(6) NULL,
                        Notes VARCHAR(600) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        KEY IX_PtpLinks_FromTowerSiteId (FromTowerSiteId),
                        KEY IX_PtpLinks_ToTowerSiteId (ToTowerSiteId),
                        KEY IX_PtpLinks_Status_LinkRole (Status, LinkRole),
                        CONSTRAINT FK_PtpLinks_TowersFrom FOREIGN KEY (FromTowerSiteId)
                            REFERENCES TowerSites (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_PtpLinks_TowersTo FOREIGN KEY (ToTowerSiteId)
                            REFERENCES TowerSites (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("Resellers"))
                {
                    Exec(@"CREATE TABLE Resellers (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        CompanyName VARCHAR(150) NULL,
                        Phone VARCHAR(30) NULL,
                        Email VARCHAR(120) NULL,
                        UserId INT NULL,
                        CommissionPercent DECIMAL(5,2) NOT NULL,
                        Balance DECIMAL(18,2) NOT NULL,
                        IsActive TINYINT(1) NOT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_Resellers_UserId (UserId),
                        CONSTRAINT FK_Resellers_Users FOREIGN KEY (UserId)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("WalletTransactions"))
                {
                    Exec(@"CREATE TABLE WalletTransactions (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ResellerId INT NOT NULL,
                        Type VARCHAR(20) NOT NULL,
                        Direction VARCHAR(5) NOT NULL,
                        Amount DECIMAL(18,2) NOT NULL,
                        BalanceAfter DECIMAL(18,2) NOT NULL,
                        ReferenceType VARCHAR(30) NULL,
                        ReferenceId INT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_WalletTransactions_ResellerId_CreatedAt (ResellerId, CreatedAt),
                        CONSTRAINT FK_WalletTransactions_Resellers FOREIGN KEY (ResellerId)
                            REFERENCES Resellers (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("IpPools"))
                {
                    Exec(@"CREATE TABLE IpPools (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(100) NOT NULL,
                        Subnet VARCHAR(45) NOT NULL,
                        Gateway VARCHAR(45) NULL,
                        Dns1 VARCHAR(45) NULL,
                        Dns2 VARCHAR(45) NULL,
                        VlanId INT NULL,
                        PoolType VARCHAR(20) NOT NULL,
                        TowerSiteId INT NULL,
                        RangeStart VARCHAR(45) NULL,
                        RangeEnd VARCHAR(45) NULL,
                        SourceRouterId INT NULL,
                        SyncedAt datetime(6) NULL,
                        Notes VARCHAR(300) NULL,
                        IsActive TINYINT(1) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_IpPools_Name (Name),
                        CONSTRAINT FK_IpPools_TowerSites FOREIGN KEY (TowerSiteId)
                            REFERENCES TowerSites (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // نافذةُ التخصيصِ كما هي في الراوترِ: المجمّعُ المستوردُ من «/ip/pool» يحملُ
                // مدىً (10.200.1.2-10.200.1.100) لا شبكةً، ومن يتركُ المدى خارجَ السطرِ يُعطي
                // عنواناً داخلَ الـ CIDR لا يقبلُهُ الراوترُ. NULL = مجموعةٌ كُتبتْ يدويّاً،
                // فسلوكُها القديمُ محفوظٌ ولا تُختَرعُ لها حدودٌ.
                if (TableExists("IpPools") && !ColumnExists("IpPools", "RangeStart"))
                    Exec("ALTER TABLE IpPools ADD COLUMN RangeStart VARCHAR(45) NULL");
                if (TableExists("IpPools") && !ColumnExists("IpPools", "RangeEnd"))
                    Exec("ALTER TABLE IpPools ADD COLUMN RangeEnd VARCHAR(45) NULL");
                if (TableExists("IpPools") && !ColumnExists("IpPools", "SourceRouterId"))
                    Exec("ALTER TABLE IpPools ADD COLUMN SourceRouterId INT NULL");
                if (TableExists("IpPools") && !ColumnExists("IpPools", "SyncedAt"))
                    Exec("ALTER TABLE IpPools ADD COLUMN SyncedAt datetime(6) NULL");

                if (!TableExists("StaticIpAssignments"))
                {
                    Exec(@"CREATE TABLE StaticIpAssignments (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        IpPoolId INT NOT NULL,
                        Address VARCHAR(45) NOT NULL,
                        ClientId INT NULL,
                        MacAddress VARCHAR(30) NULL,
                        Purpose VARCHAR(150) NULL,
                        AssignedAt datetime(6) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_StaticIpAssignments_Address (Address),
                        KEY IX_StaticIpAssignments_IpPoolId (IpPoolId),
                        KEY IX_StaticIpAssignments_ClientId (ClientId),
                        CONSTRAINT FK_StaticIpAssignments_IpPools FOREIGN KEY (IpPoolId)
                            REFERENCES IpPools (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_StaticIpAssignments_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== شؤون الموظفين: دوام + بصمة + رواتب =====
                // الترتيب هنا مهم: الجدول لا يشير إلى جدول لم يُنشأ بعد.
                if (!TableExists("Shifts"))
                {
                    Exec(@"CREATE TABLE Shifts (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(80) NOT NULL,
                        StartTime time NOT NULL,
                        EndTime time NOT NULL,
                        GraceMinutes INT NOT NULL,
                        WorkDays VARCHAR(7) NULL,
                        IsActive TINYINT(1) NOT NULL,
                        CreatedAt datetime(6) NOT NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("Employees"))
                {
                    Exec(@"CREATE TABLE Employees (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        UserId INT NULL,
                        FullName VARCHAR(150) NOT NULL,
                        NationalId VARCHAR(20) NULL,
                        Phone VARCHAR(30) NULL,
                        JobTitle VARCHAR(100) NULL,
                        Department VARCHAR(80) NULL,
                        HireDate datetime(6) NOT NULL,
                        BaseSalary DECIMAL(18,2) NOT NULL,
                        ShiftId INT NULL,
                        FingerprintPin VARCHAR(50) NULL,
                        Status VARCHAR(20) NOT NULL,
                        Notes VARCHAR(500) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        UNIQUE KEY IX_Employees_UserId (UserId),
                        KEY IX_Employees_ShiftId (ShiftId),
                        CONSTRAINT FK_Employees_Users FOREIGN KEY (UserId)
                            REFERENCES Users (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_Employees_Shifts FOREIGN KEY (ShiftId)
                            REFERENCES Shifts (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("FingerprintDevices"))
                {
                    Exec(@"CREATE TABLE FingerprintDevices (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(100) NOT NULL,
                        Location VARCHAR(150) NULL,
                        Model VARCHAR(80) NULL,
                        Protocol VARCHAR(20) NOT NULL,
                        IpAddress VARCHAR(64) NULL,
                        Port INT NOT NULL,
                        ApiUsername VARCHAR(100) NULL,
                        ApiPassword VARCHAR(500) NULL,
                        SerialNumber VARCHAR(100) NULL,
                        IsActive TINYINT(1) NOT NULL,
                        IsOnline TINYINT(1) NOT NULL,
                        LastSeenAt datetime(6) NULL,
                        LastError VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("AttendanceLogs"))
                {
                    Exec(@"CREATE TABLE AttendanceLogs (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        DeviceId INT NULL,
                        EmployeeId INT NULL,
                        Pin VARCHAR(50) NULL,
                        PunchTime datetime(6) NOT NULL,
                        PunchType VARCHAR(10) NOT NULL,
                        SourceLogId VARCHAR(100) NULL,
                        IsProcessed TINYINT(1) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_AttendanceLogs_DeviceId_SourceLogId (DeviceId, SourceLogId),
                        KEY IX_AttendanceLogs_PunchTime (PunchTime),
                        KEY IX_AttendanceLogs_EmployeeId (EmployeeId),
                        CONSTRAINT FK_AttendanceLogs_FingerprintDevices FOREIGN KEY (DeviceId)
                            REFERENCES FingerprintDevices (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_AttendanceLogs_Employees FOREIGN KEY (EmployeeId)
                            REFERENCES Employees (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("AttendanceRecords"))
                {
                    Exec(@"CREATE TABLE AttendanceRecords (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        EmployeeId INT NOT NULL,
                        CheckDate datetime(6) NOT NULL,
                        FirstCheckIn datetime(6) NULL,
                        LastCheckOut datetime(6) NULL,
                        WorkedMinutes INT NOT NULL,
                        LateMinutes INT NOT NULL,
                        EarlyLeaveMinutes INT NOT NULL,
                        Status VARCHAR(20) NOT NULL,
                        Source VARCHAR(20) NOT NULL,
                        DeviceId INT NULL,
                        OvertimeMinutes INT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        UNIQUE KEY IX_AttendanceRecords_EmployeeId_CheckDate (EmployeeId, CheckDate),
                        KEY IX_AttendanceRecords_CheckDate (CheckDate),
                        KEY IX_AttendanceRecords_DeviceId (DeviceId),
                        CONSTRAINT FK_AttendanceRecords_Employees FOREIGN KEY (EmployeeId)
                            REFERENCES Employees (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_AttendanceRecords_FingerprintDevices FOREIGN KEY (DeviceId)
                            REFERENCES FingerprintDevices (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("PayrollRuns"))
                {
                    Exec(@"CREATE TABLE PayrollRuns (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Year INT NOT NULL,
                        Month INT NOT NULL,
                        Status VARCHAR(20) NOT NULL,
                        EmployeeCount INT NOT NULL,
                        BaseTotal DECIMAL(18,2) NOT NULL,
                        AdditionsTotal DECIMAL(18,2) NOT NULL,
                        DeductionsTotal DECIMAL(18,2) NOT NULL,
                        NetTotal DECIMAL(18,2) NOT NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedBy INT NULL,
                        PaidBy INT NULL,
                        CashBoxId INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        ApprovedAt datetime(6) NULL,
                        PaidAt datetime(6) NULL,
                        UNIQUE KEY IX_PayrollRuns_Year_Month (Year, Month),
                        KEY IX_PayrollRuns_CashBoxId (CashBoxId),
                        CONSTRAINT FK_PayrollRuns_CashBoxes FOREIGN KEY (CashBoxId)
                            REFERENCES CashBoxes (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("PayrollItems"))
                {
                    Exec(@"CREATE TABLE PayrollItems (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        PayrollRunId INT NOT NULL,
                        EmployeeId INT NOT NULL,
                        BaseSalary DECIMAL(18,2) NOT NULL,
                        Additions DECIMAL(18,2) NOT NULL,
                        Deductions DECIMAL(18,2) NOT NULL,
                        Net DECIMAL(18,2) NOT NULL,
                        PresentDays INT NOT NULL,
                        AbsentDays INT NOT NULL,
                        LateMinutes INT NOT NULL,
                        OvertimeMinutes INT NOT NULL,
                        Notes VARCHAR(300) NULL,
                        UNIQUE KEY IX_PayrollItems_PayrollRunId_EmployeeId (PayrollRunId, EmployeeId),
                        KEY IX_PayrollItems_EmployeeId (EmployeeId),
                        CONSTRAINT FK_PayrollItems_PayrollRuns FOREIGN KEY (PayrollRunId)
                            REFERENCES PayrollRuns (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_PayrollItems_Employees FOREIGN KEY (EmployeeId)
                            REFERENCES Employees (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("SalaryAdjustments"))
                {
                    Exec(@"CREATE TABLE SalaryAdjustments (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        EmployeeId INT NOT NULL,
                        PayrollRunId INT NULL,
                        Type VARCHAR(10) NOT NULL,
                        Category VARCHAR(40) NOT NULL,
                        Amount DECIMAL(18,2) NOT NULL,
                        Reason VARCHAR(250) NULL,
                        Date datetime(6) NOT NULL,
                        IsAuto TINYINT(1) NOT NULL DEFAULT 0,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_SalaryAdjustments_EmployeeId_Date (EmployeeId, Date),
                        KEY IX_SalaryAdjustments_PayrollRunId (PayrollRunId),
                        CONSTRAINT FK_SalaryAdjustments_Employees FOREIGN KEY (EmployeeId)
                            REFERENCES Employees (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_SalaryAdjustments_PayrollRuns FOREIGN KEY (PayrollRunId)
                            REFERENCES PayrollRuns (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // قاعدة بنَت الجدول قبل وجود العمود: ADD مستقلّ، لأن حارس الجدول كان
                // سيفتح الباب أمام حذف حركات التوليد عند إلغاء المسير.
                if (TableExists("SalaryAdjustments") && !ColumnExists("SalaryAdjustments", "IsAuto"))
                {
                    Exec(@"ALTER TABLE SalaryAdjustments
                        ADD COLUMN IsAuto TINYINT(1) NOT NULL DEFAULT 0 AFTER Date");
                }

                // ربط الموزّع بالعميل والفاتورة — أعمدة اختيارية على جداول قائمة.
                // كل قطعة تُفحَص وحدها (عمود/فهرس/مفتاح أجنبي): عبارة واحدة تجمع الثلاثة
                // كانت تترك العمود مضافاً والفهرس والمفتاح مفقودين نهائياً، لأن الحارس
                // يرى العمود موجوداً فيقفز فوق السطر كله. الفهرس والمفتاح لا يُعاد
                // إنشاؤهما إذا كان EnsureCreated قد بناهما باسم آخر.
                bool HasForeignKeyTo(string table, string column, string referencedTable)
                {
                    cmd.CommandText = @"SELECT COUNT(*) FROM information_schema.key_column_usage
                        WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c
                          AND referenced_table_name = @r";
                    cmd.Parameters.Clear();
                    var pt = cmd.CreateParameter(); pt.ParameterName = "t"; pt.Value = table; cmd.Parameters.Add(pt);
                    var pc = cmd.CreateParameter(); pc.ParameterName = "c"; pc.Value = column; cmd.Parameters.Add(pc);
                    var pr = cmd.CreateParameter(); pr.ParameterName = "r"; pr.Value = referencedTable; cmd.Parameters.Add(pr);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }

                void LinkReseller(string table)
                {
                    if (!TableExists(table)) return;
                    if (!ColumnExists(table, "ResellerId"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN ResellerId INT NULL");
                    CreateIndex(table, $"IX_{table}_ResellerId", "(ResellerId)");
                    if (!HasForeignKeyTo(table, "ResellerId", "Resellers"))
                        Exec($"ALTER TABLE `{table}` ADD CONSTRAINT `FK_{table}_Resellers` FOREIGN KEY (ResellerId) REFERENCES Resellers (Id) ON DELETE SET NULL");
                }

                LinkReseller("Clients");
                LinkReseller("Invoices");

                // ===== تعميق سجل التدقيق: أعمدة النتيجة والنقطة والتفاصيل =====
                if (TableExists("AuditLogs"))
                {
                    if (!ColumnExists("AuditLogs", "UserId"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN UserId INT NULL");
                    if (!ColumnExists("AuditLogs", "Role"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN Role VARCHAR(40) NULL");
                    if (!ColumnExists("AuditLogs", "Endpoint"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN Endpoint VARCHAR(200) NULL");
                    if (!ColumnExists("AuditLogs", "Method"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN Method VARCHAR(8) NULL");
                    if (!ColumnExists("AuditLogs", "Outcome"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN Outcome VARCHAR(16) NULL");
                    if (!ColumnExists("AuditLogs", "Details"))
                        Exec("ALTER TABLE AuditLogs ADD COLUMN Details TEXT NULL");

                    // الجدول يكبر مع كل حدث أمني، فالفلترة بالتاريخ والاسم يجب أن تكون مفهرسة
                    CreateIndex("AuditLogs", "IX_AuditLogs_Date", "(`Date`)");
                    // Prefix(64) إلزامي: Username وEntity عمودان longtext، وMySQL يرفض مفتاحاً
                    // عليهما بلا طول، فكان الفهرسان يسقطان كـ"عبارة مرفوضة" عند كل إقلاع.
                    CreateIndex("AuditLogs", "IX_AuditLogs_Username_Date", "(`Username`(64), `Date`)");
                    CreateIndex("AuditLogs", "IX_AuditLogs_Outcome_Date", "(`Outcome`, `Date`)");
                    CreateIndex("AuditLogs", "IX_AuditLogs_Entity_EntityId", "(`Entity`(64), `EntityId`)");
                }

                // ===== صورة المادة: تأتي مع استيراد ShamTechPOS وتُعرض في كتالوج العميل =====
                if (TableExists("Products"))
                {
                    if (!ColumnExists("Products", "Image"))
                        Exec("ALTER TABLE Products ADD COLUMN Image LONGTEXT NULL");
                    // الاستيراد يطابق بالباركود والعميل يبحث به، فكلاهما equality على عمود غير مفهرس
                    CreateIndex("Products", "IX_Products_Barcode", "(`Barcode`(64))");
                }

                // ===== بوابة العميل: طلبات شراء مستقلة + طلبات تركيب =====
                if (!TableExists("ClientOrders"))
                {
                    Exec(@"CREATE TABLE ClientOrders (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        OrderNumber VARCHAR(24) NOT NULL,
                        ClientId INT NOT NULL,
                        Status VARCHAR(16) NOT NULL,
                        SubTotal DECIMAL(18,2) NOT NULL,
                        Total DECIMAL(18,2) NOT NULL,
                        Notes VARCHAR(1000) NULL,
                        StaffNotes VARCHAR(1000) NULL,
                        SalesInvoiceId INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        HandledAt datetime(6) NULL,
                        HandledBy INT NULL,
                        UNIQUE KEY IX_ClientOrders_OrderNumber (OrderNumber),
                        KEY IX_ClientOrders_Status_CreatedAt (Status, CreatedAt),
                        KEY IX_ClientOrders_ClientId (ClientId),
                        KEY IX_ClientOrders_SalesInvoiceId (SalesInvoiceId),
                        KEY IX_ClientOrders_HandledBy (HandledBy),
                        CONSTRAINT FK_ClientOrders_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_ClientOrders_SalesInvoices FOREIGN KEY (SalesInvoiceId)
                            REFERENCES SalesInvoices (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ClientOrders_Users FOREIGN KEY (HandledBy)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("ClientOrderItems"))
                {
                    Exec(@"CREATE TABLE ClientOrderItems (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ClientOrderId INT NOT NULL,
                        ProductId INT NULL,
                        ProductName VARCHAR(200) NOT NULL,
                        Quantity DECIMAL(18,3) NOT NULL,
                        UnitPrice DECIMAL(18,2) NOT NULL,
                        LineTotal DECIMAL(18,2) NOT NULL,
                        KEY IX_ClientOrderItems_ClientOrderId (ClientOrderId),
                        KEY IX_ClientOrderItems_ProductId (ProductId),
                        CONSTRAINT FK_ClientOrderItems_ClientOrders FOREIGN KEY (ClientOrderId)
                            REFERENCES ClientOrders (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_ClientOrderItems_Products FOREIGN KEY (ProductId)
                            REFERENCES Products (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("InstallationRequests"))
                {
                    Exec(@"CREATE TABLE InstallationRequests (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        RequestNumber VARCHAR(24) NOT NULL,
                        ClientId INT NOT NULL,
                        Status VARCHAR(16) NOT NULL,
                        ContactName VARCHAR(120) NULL,
                        Phone VARCHAR(40) NULL,
                        Address VARCHAR(300) NULL,
                        PreferredDate datetime(6) NULL,
                        ScheduledDate datetime(6) NULL,
                        Description VARCHAR(1500) NULL,
                        StaffNotes VARCHAR(1000) NULL,
                        AssignedTo INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        ClosedAt datetime(6) NULL,
                        UNIQUE KEY IX_InstallationRequests_RequestNumber (RequestNumber),
                        KEY IX_InstallationRequests_Status_CreatedAt (Status, CreatedAt),
                        KEY IX_InstallationRequests_ClientId (ClientId),
                        KEY IX_InstallationRequests_AssignedTo (AssignedTo),
                        CONSTRAINT FK_InstallationRequests_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_InstallationRequests_Users FOREIGN KEY (AssignedTo)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== سداد شام كاش من بوابة العميل =====
                // السطر وعدٌ لا قبض: رقم العملية نصٌّ يكتبه صاحبه، فلا تُمنح باقة ولا
                // تُصرف مادة قبل أن يرى الموظّف الإيصال. العمودان Currency/ExchangeRate
                // يسجّلان عملة الوعد وسعر يومه، لأن السوق يتغيّر والوعد لا. PaymentId و
                // SalesInvoiceId نتيجتا التأكيد، وبقيتا NULL تعني أن أحداً لم يؤكّد بعد.
                if (!TableExists("ShamCashPayments"))
                {
                    Exec(@"CREATE TABLE ShamCashPayments (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Number VARCHAR(24) NOT NULL,
                        ClientId INT NOT NULL,
                        TargetType VARCHAR(16) NOT NULL,
                        TargetId INT NULL,
                        SubscriptionId INT NULL,
                        PlanId INT NULL,
                        Amount DECIMAL(18,2) NOT NULL,
                        Currency VARCHAR(8) NOT NULL DEFAULT 'SYP',
                        ExchangeRate DECIMAL(18,4) NOT NULL DEFAULT 1,
                        AmountBase DECIMAL(18,2) NOT NULL DEFAULT 0,
                        DueAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        TransactionRef VARCHAR(80) NULL,
                        Status VARCHAR(16) NOT NULL DEFAULT 'Pending',
                        ClientNotes VARCHAR(500) NULL,
                        StaffNotes VARCHAR(500) NULL,
                        SalesInvoiceId INT NULL,
                        PaymentId INT NULL,
                        CreatedByUserId INT NULL,
                        HandledBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        HandledAt datetime(6) NULL,
                        UNIQUE KEY IX_ShamCashPayments_Number (Number),
                        KEY IX_ShamCashPayments_Status_CreatedAt (Status, CreatedAt),
                        KEY IX_ShamCashPayments_ClientId (ClientId),
                        KEY IX_ShamCashPayments_SalesInvoiceId (SalesInvoiceId),
                        KEY IX_ShamCashPayments_PaymentId (PaymentId),
                        KEY IX_ShamCashPayments_HandledBy (HandledBy),
                        CONSTRAINT FK_ShamCashPayments_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_ShamCashPayments_Subscriptions FOREIGN KEY (SubscriptionId)
                            REFERENCES Subscriptions (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ShamCashPayments_Plans FOREIGN KEY (PlanId)
                            REFERENCES Plans (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ShamCashPayments_SalesInvoices FOREIGN KEY (SalesInvoiceId)
                            REFERENCES SalesInvoices (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ShamCashPayments_Payments FOREIGN KEY (PaymentId)
                            REFERENCES Payments (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ShamCashPayments_HandledUsers FOREIGN KEY (HandledBy)
                            REFERENCES Users (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_ShamCashPayments_CreatedUsers FOREIGN KEY (CreatedByUserId)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== صندوق الرسائل الخارجة (واتساب: ترحيب / انتهاء / تفعيل) =====
                // السطر وعدٌ بالنصّ نفسه: لقطةُ الاسم والهاتف تبقى بعد أن يبدّل صاحبهما
                // بياناته، و DedupeKey الفريدة هي التي تمنع الحلقةُ الخلفية — التي تدقّ كل
                // خمس دقائق — من إعادة تنبيه المشترك الواحد ثلثَ مرة في اليوم. كلمة المرور
                // لا تُخزَّن هنا: ما يُقرأ في هذه الشاشة يجب ألّا يكون مفتاحَ دخولٍ لأحد.
                if (!TableExists("OutboxMessages"))
                {
                    Exec(@"CREATE TABLE OutboxMessages (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Kind VARCHAR(16) NOT NULL,
                        ClientId INT NULL,
                        SubscriptionId INT NULL,
                        ClientName VARCHAR(200) NULL,
                        Phone VARCHAR(32) NULL,
                        PhoneE164 VARCHAR(20) NULL,
                        Body VARCHAR(1200) NULL,
                        Provider VARCHAR(8) NOT NULL DEFAULT 'Link',
                        Status VARCHAR(12) NOT NULL DEFAULT 'Pending',
                        DedupeKey VARCHAR(96) NOT NULL,
                        Attempts INT NOT NULL DEFAULT 0,
                        Error VARCHAR(400) NULL,
                        CreatedByUserId INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        SentAt datetime(6) NULL,
                        NextAttemptAt datetime(6) NULL,
                        UNIQUE KEY IX_OutboxMessages_DedupeKey (DedupeKey),
                        KEY IX_OutboxMessages_Status_CreatedAt (Status, CreatedAt),
                        KEY IX_OutboxMessages_Status_NextAttemptAt (Status, NextAttemptAt),
                        KEY IX_OutboxMessages_Kind_CreatedAt (Kind, CreatedAt),
                        KEY IX_OutboxMessages_ClientId (ClientId),
                        KEY IX_OutboxMessages_SubscriptionId (SubscriptionId),
                        CONSTRAINT FK_OutboxMessages_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_OutboxMessages_Subscriptions FOREIGN KEY (SubscriptionId)
                            REFERENCES Subscriptions (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_OutboxMessages_CreatedUsers FOREIGN KEY (CreatedByUserId)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== إعادةُ محاولةِ الرسائلِ الخارجة (#254 — البند 2.5) =====
                // موعدُ المحاولةِ القادمة لا يُستنتَجُ من Attempts: الصفُّ المستنفَدُ والصفُّ
                // الذي لم يُجرَّبْ بعدُ سيّانِ لولا هذا العمود، فتعودُ الحلقةُ تقرعُ مزوِّداً
                // ميتاً كلَّ خمسِ دقائقَ إلى الأبد. الفهرسُ على (Status, NextAttemptAt) هو ما
                // يجعلُ المسحَ يقرأُ المستحقَّ وحدَهُ. الإضافَةُ NULL بلا قيمةٍ افتراضيةٍ:
                // السطورُ القائمةُ لا تُعادُ جميعَها في أولِ دورةٍ بعدَ الترقيةِ — تُراجَعُ
                // بالتقادمِ لا بالانفعالِ (القياسُ على الإنتاجِ: 99 سطراً معلّقاً من عصرِ الرابطِ).
                if (TableExists("OutboxMessages") && !ColumnExists("OutboxMessages", "NextAttemptAt"))
                    Exec("ALTER TABLE OutboxMessages ADD COLUMN NextAttemptAt datetime(6) NULL");
                if (ColumnExists("OutboxMessages", "NextAttemptAt"))
                    CreateIndex("OutboxMessages", "IX_OutboxMessages_Status_NextAttemptAt", "(Status, NextAttemptAt)");

                // ===== عروض السعر: أسطر بأسعار منسوخة تتحوّل فاتورة بيع عند الموافقة =====
                if (!TableExists("Quotations"))
                {
                    Exec(@"CREATE TABLE Quotations (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Number VARCHAR(24) NOT NULL,
                        ClientId INT NULL,
                        ClientName VARCHAR(200) NOT NULL,
                        Date datetime(6) NOT NULL,
                        ValidUntil datetime(6) NULL,
                        SubTotal DECIMAL(18,2) NOT NULL,
                        Tax DECIMAL(18,2) NOT NULL,
                        Discount DECIMAL(18,2) NOT NULL,
                        Total DECIMAL(18,2) NOT NULL,
                        Status VARCHAR(16) NOT NULL,
                        SalesInvoiceId INT NULL,
                        SourceOrderId INT NULL,
                        Notes VARCHAR(1000) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        HandledAt datetime(6) NULL,
                        UNIQUE KEY IX_Quotations_Number (Number),
                        KEY IX_Quotations_Status_Date (Status, Date),
                        KEY IX_Quotations_ClientId (ClientId),
                        KEY IX_Quotations_SalesInvoiceId (SalesInvoiceId),
                        KEY IX_Quotations_CreatedBy (CreatedBy),
                        CONSTRAINT FK_Quotations_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_Quotations_SalesInvoices FOREIGN KEY (SalesInvoiceId)
                            REFERENCES SalesInvoices (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_Quotations_Users FOREIGN KEY (CreatedBy)
                            REFERENCES Users (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("QuotationItems"))
                {
                    Exec(@"CREATE TABLE QuotationItems (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        QuotationId INT NOT NULL,
                        ProductId INT NULL,
                        ProductName VARCHAR(200) NOT NULL,
                        ProductCode VARCHAR(60) NULL,
                        Quantity DECIMAL(18,3) NOT NULL,
                        UnitPrice DECIMAL(18,2) NOT NULL,
                        LineTotal DECIMAL(18,2) NOT NULL,
                        KEY IX_QuotationItems_QuotationId (QuotationId),
                        KEY IX_QuotationItems_ProductId (ProductId),
                        CONSTRAINT FK_QuotationItems_Quotations FOREIGN KEY (QuotationId)
                            REFERENCES Quotations (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_QuotationItems_Products FOREIGN KEY (ProductId)
                            REFERENCES Products (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("SubscriberImportBatches"))
                {
                    Exec(@"CREATE TABLE SubscriberImportBatches (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Batch VARCHAR(16) NOT NULL,
                        Status VARCHAR(16) NOT NULL,
                        SourceSystem VARCHAR(40) NOT NULL,
                        SourceHash VARCHAR(64) NOT NULL,
                        RecordCount INT NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        CreatedBy VARCHAR(80) NULL,
                        AppliedAt datetime(6) NULL,
                        UndoneAt datetime(6) NULL,
                        UndoneBy VARCHAR(80) NULL,
                        UNIQUE KEY IX_SubscriberImportBatches_Batch (Batch),
                        KEY IX_SubscriberImportBatches_Status_CreatedAt (Status, CreatedAt)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("SubscriberImportRecords"))
                {
                    Exec(@"CREATE TABLE SubscriberImportRecords (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        BatchId INT NOT NULL,
                        SourceId VARCHAR(64) NOT NULL,
                        SourceUsername VARCHAR(128) NOT NULL,
                        AppliedUsername VARCHAR(128) NOT NULL,
                        ClientId INT NULL,
                        PlanId INT NULL,
                        SubscriptionId INT NULL,
                        SourceActive TINYINT(1) NOT NULL DEFAULT 0,
                        SourceStopped TINYINT(1) NOT NULL DEFAULT 0,
                        SourceExpired TINYINT(1) NOT NULL DEFAULT 0,
                        AccessAllowed TINYINT(1) NOT NULL DEFAULT 0,
                        Status VARCHAR(16) NOT NULL,
                        ExpireDate datetime(6) NULL,
                        RawSpeed VARCHAR(64) NULL,
                        NormalizedSpeed VARCHAR(64) NOT NULL,
                        Profile VARCHAR(128) NULL,
                        Category VARCHAR(64) NULL,
                        MaxSimUse VARCHAR(16) NULL,
                        NoStopAccount TINYINT(1) NOT NULL DEFAULT 0,
                        LegacyBalance DECIMAL(18,2) NOT NULL DEFAULT 0,
                        DueAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        BalanceRaw VARCHAR(64) NULL,
                        DueRaw VARCHAR(64) NULL,
                        Currency VARCHAR(8) NULL,
                        NationalIdRaw VARCHAR(300) NULL,
                        AddressRaw VARCHAR(300) NULL,
                        ArchivedAt datetime(6) NULL,
                        SourceRow INT NOT NULL DEFAULT 0,
                        MatchMethod VARCHAR(32) NULL,
                        SourceMetadataJson TEXT NULL,
                        SourceFingerprint VARCHAR(64) NOT NULL,
                        RadiusCreated TINYINT(1) NOT NULL DEFAULT 0,
                        RadiusSnapshotHash VARCHAR(64) NULL,
                        ClientSnapshotHash VARCHAR(64) NULL,
                        SubscriptionSnapshotHash VARCHAR(64) NULL,
                        PlanSnapshotHash VARCHAR(64) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_SubscriberImportRecords_BatchId_SourceId (BatchId, SourceId),
                        KEY IX_SubscriberImportRecords_SourceId_ClientId (SourceId, ClientId),
                        KEY IX_SubscriberImportRecords_ClientId (ClientId),
                        KEY IX_SubscriberImportRecords_PlanId (PlanId),
                        KEY IX_SubscriberImportRecords_SubscriptionId (SubscriptionId),
                        CONSTRAINT FK_SubscriberImportRecords_Batches FOREIGN KEY (BatchId)
                            REFERENCES SubscriberImportBatches (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_SubscriberImportRecords_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_SubscriberImportRecords_Plans FOREIGN KEY (PlanId)
                            REFERENCES Plans (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_SubscriberImportRecords_Subscriptions FOREIGN KEY (SubscriptionId)
                            REFERENCES Subscriptions (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== الفروع =====
                // لا جدول للفروع إطلاقاً: «الفرع» كان يُقصد به صفّ MikroTikDevice،
                // فكانت تقارير الفروع تُفرَز بعناوين IP، ولا مكان لفرع إداري بلا راوتر
                // ولا لفرع يخدمه أكثر من جهاز. الجدول جديد، لكن الوصل عليه هو الشقّ
                // الذي يحتاج حارساً: قاعدة قائمة لا تعرف العمود أصلاً.
                if (!TableExists("Branches"))
                {
                    Exec(@"CREATE TABLE Branches (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Code VARCHAR(30) NULL,
                        Name VARCHAR(120) NOT NULL,
                        City VARCHAR(80) NULL,
                        Area VARCHAR(80) NULL,
                        Address VARCHAR(200) NULL,
                        Phone VARCHAR(30) NULL,
                        Manager VARCHAR(120) NULL,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        UNIQUE KEY IX_Branches_Code (Code),
                        KEY IX_Branches_City (City)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // عمود/فهرس/مفتاح — ثلاث حركات مستقلّة، لنفس السبب الذي أفرد LinkReseller:
                // عبارة واحدة تجمعها تترك العمود موجوداً والفهرس مفقوداً نهائياً.
                void LinkBranch(string table)
                {
                    if (!TableExists(table) || !TableExists("Branches")) return;
                    if (!ColumnExists(table, "BranchId"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN BranchId INT NULL");
                    CreateIndex(table, $"IX_{table}_BranchId", "(BranchId)");
                    if (!HasForeignKeyTo(table, "BranchId", "Branches"))
                        Exec($"ALTER TABLE `{table}` ADD CONSTRAINT `FK_{table}_Branches` FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE SET NULL");
                }

                LinkBranch("Clients");
                LinkBranch("TowerSites");

                // ===== الهيكل التنظيمي والإجازات =====
                // بعد الفروع عمداً: جدول الأقسام يستند إلى Branches، فبنائه قبله يفشل
                // على قاعدة لم تعرف الفرع بعد. الأقسام الجديدة تُرك فارغة لا افتراضية:
                // توزيع قسم وهمي على موظفين حقيقيين أسوأ من قسم غير موجود.
                if (!TableExists("Departments"))
                {
                    Exec(@"CREATE TABLE Departments (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Code VARCHAR(30) NULL,
                        Name VARCHAR(120) NOT NULL,
                        ParentId INT NULL,
                        BranchId INT NULL,
                        ManagerName VARCHAR(120) NULL,
                        Description VARCHAR(300) NULL,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        UNIQUE KEY IX_Departments_Code (Code),
                        KEY IX_Departments_ParentId (ParentId),
                        KEY IX_Departments_BranchId (BranchId),
                        CONSTRAINT FK_Departments_Departments FOREIGN KEY (ParentId)
                            REFERENCES Departments (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_Departments_Branches FOREIGN KEY (BranchId)
                            REFERENCES Branches (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("LeaveRequests"))
                {
                    Exec(@"CREATE TABLE LeaveRequests (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        EmployeeId INT NOT NULL,
                        Type VARCHAR(20) NOT NULL,
                        StartDate datetime(6) NOT NULL,
                        EndDate datetime(6) NOT NULL,
                        Days DECIMAL(5,2) NOT NULL,
                        Status VARCHAR(20) NOT NULL,
                        Reason VARCHAR(300) NULL,
                        DecisionNote VARCHAR(300) NULL,
                        DecidedBy INT NULL,
                        DecidedAt datetime(6) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        KEY IX_LeaveRequests_EmployeeId_Status (EmployeeId, Status),
                        KEY IX_LeaveRequests_EmployeeId_StartDate (EmployeeId, StartDate),
                        CONSTRAINT FK_LeaveRequests_Employees FOREIGN KEY (EmployeeId)
                            REFERENCES Employees (Id) ON DELETE CASCADE
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ثلاث حركات لكل عمود ربْط (عمود، فهرس، مفتاح) — نفس ما أفرد LinkBranch:
                // عبارة واحدة تجمعها تُبقي العمود موجوداً والمفتاح مفقوداً نهائياً.
                void LinkDeptColumn(string table, string column, string refTable, string onDelete)
                {
                    if (!TableExists(table) || !TableExists(refTable)) return;
                    if (!ColumnExists(table, column))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN {column} INT NULL");
                    CreateIndex(table, $"IX_{table}_{column}", $"({column})");
                    if (!HasForeignKeyTo(table, column, refTable))
                        Exec($"ALTER TABLE `{table}` ADD CONSTRAINT `FK_{table}_{refTable}` FOREIGN KEY ({column}) REFERENCES {refTable} (Id) ON DELETE {onDelete}");
                }

                LinkDeptColumn("Employees", "DepartmentId", "Departments", "SET NULL");
                LinkDeptColumn("Employees", "ManagerId", "Employees", "SET NULL");
                LinkDeptColumn("AttendanceRecords", "LeaveRequestId", "LeaveRequests", "CASCADE");

                // الرصيد عددٌ لا ربْط: 21 يوماً حقٌّ لكل موظف قائم، لا صفرٌ يُلغي إجازاته
                if (!ColumnExists("Employees", "AnnualLeaveDays"))
                    Exec("ALTER TABLE Employees ADD COLUMN AnnualLeaveDays INT NOT NULL DEFAULT 21");

                // ===== توثيق هوية المشترك + سجل دمج المكرّرين =====
                // حقول جديدة تماماً: قاعدة قائمة لا تعرفها، وEnsureCreated يغضّ الطرف عن
                // قاعدة موجودة. بلا هذه الكتلة تُقرأ اللوحة عملاً لا يُحفظ.
                if (TableExists("Clients"))
                {
                    if (!ColumnExists("Clients", "VerificationStatus"))
                        Exec("ALTER TABLE Clients ADD COLUMN VerificationStatus VARCHAR(20) NOT NULL DEFAULT 'Unverified'");
                    if (!ColumnExists("Clients", "VerifiedAt"))
                        Exec("ALTER TABLE Clients ADD COLUMN VerifiedAt datetime(6) NULL");
                    if (!ColumnExists("Clients", "VerifiedById"))
                        Exec("ALTER TABLE Clients ADD COLUMN VerifiedById INT NULL");
                    if (!ColumnExists("Clients", "VerificationNote"))
                        Exec("ALTER TABLE Clients ADD COLUMN VerificationNote VARCHAR(300) NULL");
                    if (!ColumnExists("Clients", "MergedIntoId"))
                        Exec("ALTER TABLE Clients ADD COLUMN MergedIntoId INT NULL");

                    CreateIndex("Clients", "IX_Clients_VerificationStatus", "(VerificationStatus)");
                    CreateIndex("Clients", "IX_Clients_MergedIntoId", "(MergedIntoId)");
                    // كشف التكرار يسأل الرقم الوطني والهاتف: العمودان TEXT بلا طول في
                    // السجل القديم، والبادئة (32) تكفي لأن القيم أرقام لا فقرات.
                    CreateIndex("Clients", "IX_Clients_NationalId", "(NationalId(32))");
                    CreateIndex("Clients", "IX_Clients_Phone", "(Phone(32))");

                    if (ColumnExists("Clients", "VerifiedById") && TableExists("Users")
                        && !HasForeignKeyTo("Clients", "VerifiedById", "Users"))
                    {
                        Exec("ALTER TABLE Clients ADD CONSTRAINT `FK_Clients_Users_VerifiedBy` FOREIGN KEY (VerifiedById) REFERENCES Users (Id) ON DELETE SET NULL");
                    }
                    // MergedIntoId بلا مفتاح أجنبي عمداً: حذف المغادر أو الفائز لاحقاً يجب
                    // ألا يُمنع بسبب شاهدٍ قديم، ولا أن يُبطَل الشاهد بصمت.
                }

                if (!TableExists("ClientMerges"))
                {
                    Exec(@"CREATE TABLE ClientMerges (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        WinnerClientId INT NOT NULL,
                        LoserClientId INT NOT NULL,
                        WinnerUsername VARCHAR(120) NULL,
                        LoserUsername VARCHAR(120) NULL,
                        LoserStatus VARCHAR(32) NULL,
                        RowsMoved INT NOT NULL,
                        Forced TINYINT(1) NOT NULL DEFAULT 0,
                        ForceReason VARCHAR(300) NULL,
                        PerformedBy VARCHAR(80) NULL,
                        Status VARCHAR(16) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UndoneAt datetime(6) NULL,
                        UndoneBy VARCHAR(80) NULL,
                        KEY IX_ClientMerges_CreatedAt (CreatedAt),
                        KEY IX_ClientMerges_LoserClientId (LoserClientId),
                        KEY IX_ClientMerges_WinnerClientId (WinnerClientId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }
                else if (!ColumnExists("ClientMerges", "UndoneBy"))
                {
                    // الجدول قد يكون أُنشئ في تشغيلٍ سابق قبل إضافة العمود: بلا هذا الشرط
                    // يسقط undo بصمت لأن الحارس يرى الجدول موجوداً فيقفز فوق الكتلة كلها.
                    Exec("ALTER TABLE ClientMerges ADD COLUMN UndoneBy VARCHAR(80) NULL");
                }

                if (!TableExists("ClientMergeItems"))
                {
                    Exec(@"CREATE TABLE ClientMergeItems (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        MergeId INT NOT NULL,
                        TableName VARCHAR(64) NOT NULL,
                        RowId INT NOT NULL,
                        KEY IX_ClientMergeItems_MergeId (MergeId),
                        CONSTRAINT FK_ClientMergeItems_ClientMerges FOREIGN KEY (MergeId)
                            REFERENCES ClientMerges (Id) ON DELETE CASCADE
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== لقطةُ التجديدِ =====
                // الجدولُ جديدٌ بالكامل فلا بياناتٍ تُعادُ بناؤها، والأعمدةُ كلُّها مكتوبةٌ
                // بطولٍ لأن الفهرسَ على LONGTEXT بلا طولٍ يُفشلُ الترقيةَ (#291). بلا مفاتيحَ
                // أجنبية عمداً: الأرقامُ خريطةُ التراجعِ، وحذفُ فاتورةٍ أو اشتراكٍ لاحقاً يجبُ
                // ألا يُمنعَ بشاهدٍ قديمٍ ولا أن يُمحِيَ الشاهدَ بصمتٍ — الحراسةُ في الخدمةِ.
                if (!TableExists("SubscriptionRenewals"))
                {
                    Exec(@"CREATE TABLE SubscriptionRenewals (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        SubscriptionId INT NOT NULL,
                        ClientId INT NOT NULL,
                        Username VARCHAR(120) NULL,
                        OldEndDate datetime(6) NULL,
                        OldPlanId INT NULL,
                        OldPaidAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        OldIsActive TINYINT(1) NULL,
                        OldStatus VARCHAR(32) NULL,
                        OldRenewedAt datetime(6) NULL,
                        OldQuotaUsedBytes BIGINT NULL,
                        OldQuotaCutAt datetime(6) NULL,
                        OldQuotaCheckedAt datetime(6) NULL,
                        OldClientStatus VARCHAR(32) NULL,
                        OldClientPaymentStatus VARCHAR(32) NULL,
                        NewEndDate datetime(6) NOT NULL,
                        NewPlanId INT NULL,
                        NewPaidAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        NewIsActive TINYINT(1) NOT NULL DEFAULT 1,
                        NewStatus VARCHAR(32) NULL,
                        NewPlanName VARCHAR(120) NULL,
                        InvoiceId INT NULL,
                        PaymentId INT NULL,
                        CashTransactionId INT NULL,
                        CashBoxId INT NULL,
                        Amount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        Currency VARCHAR(8) NULL,
                        PerformedBy VARCHAR(80) NULL,
                        Status VARCHAR(16) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UndoneAt datetime(6) NULL,
                        UndoneBy VARCHAR(80) NULL,
                        UndoNotes VARCHAR(600) NULL,
                        KEY IX_SubscriptionRenewals_CreatedAt (CreatedAt),
                        KEY IX_SubscriptionRenewals_SubscriptionId (SubscriptionId),
                        KEY IX_SubscriptionRenewals_ClientId (ClientId),
                        KEY IX_SubscriptionRenewals_Status (Status),
                        KEY IX_SubscriptionRenewals_InvoiceId (InvoiceId),
                        KEY IX_SubscriptionRenewals_CashTransactionId (CashTransactionId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== ردود بوابة العميل داخل التذكرة =====
                // العمود كان NOT NULL بمفتاح أجنبي على Users، فأي ردّ من صاحب الحساب كان
                // يُرفض قبل أن يصل الخدمة. التغيير تخفيف قابلية التكرار فقط: لا حذف مفتاح
                // أجنبي ولا إعادة بناء لبيانات، وردود الموظفين الحالية تبقى كما هي.
                if (TableExists("TicketReplies") && ColumnExists("TicketReplies", "UserId")
                    && !IsNullable("TicketReplies", "UserId"))
                {
                    Exec("ALTER TABLE TicketReplies MODIFY COLUMN UserId INT NULL");
                }

                if (TableExists("TicketReplies"))
                {
                    CreateIndex("TicketReplies", "IX_TicketReplies_TicketId", "(`TicketId`)");
                }

                // ===== المستودعات وسجل حركة المادة =====
                // الجداول جديدة بالكامل فلا بيانات تُعاد بناؤها؛ المفاتيح الأجنبية تُكتب
                // هنا كما يولّدها النموذج، لتتطابق قاعدة قائمة مع قاعدة EnsureCreated.
                if (!TableExists("Warehouses"))
                {
                    Exec(@"CREATE TABLE Warehouses (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Code VARCHAR(40) NOT NULL,
                        Name VARCHAR(120) NOT NULL,
                        BranchId INT NULL,
                        IsMain TINYINT(1) NOT NULL DEFAULT 0,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        Notes VARCHAR(400) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_Warehouses_Code (Code),
                        KEY IX_Warehouses_BranchId (BranchId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("ProductStocks"))
                {
                    Exec(@"CREATE TABLE ProductStocks (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ProductId INT NOT NULL,
                        WarehouseId INT NOT NULL,
                        Quantity DECIMAL(18,3) NOT NULL DEFAULT 0,
                        UpdatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_ProductStocks_ProductId_WarehouseId (ProductId, WarehouseId),
                        KEY IX_ProductStocks_WarehouseId (WarehouseId),
                        CONSTRAINT FK_ProductStocks_Products FOREIGN KEY (ProductId)
                            REFERENCES Products (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_ProductStocks_Warehouses FOREIGN KEY (WarehouseId)
                            REFERENCES Warehouses (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("MaterialMovements"))
                {
                    Exec(@"CREATE TABLE MaterialMovements (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ProductId INT NOT NULL,
                        WarehouseId INT NOT NULL,
                        Direction VARCHAR(8) NOT NULL,
                        Quantity DECIMAL(18,3) NOT NULL,
                        BalanceAfter DECIMAL(18,3) NOT NULL,
                        ReferenceType VARCHAR(40) NULL,
                        ReferenceId INT NULL,
                        SourceLineId INT NULL,
                        UnitCost DECIMAL(18,2) NULL,
                        Date datetime(6) NOT NULL,
                        Notes VARCHAR(400) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        KEY IX_MaterialMovements_ProductId_Date (ProductId, Date),
                        KEY IX_MaterialMovements_WarehouseId_Date (WarehouseId, Date),
                        KEY IX_MaterialMovements_ReferenceType_ReferenceId (ReferenceType, ReferenceId),
                        CONSTRAINT FK_MaterialMovements_Products FOREIGN KEY (ProductId)
                            REFERENCES Products (Id) ON DELETE RESTRICT,
                        CONSTRAINT FK_MaterialMovements_Warehouses FOREIGN KEY (WarehouseId)
                            REFERENCES Warehouses (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (!TableExists("MaterialTransfers"))
                {
                    Exec(@"CREATE TABLE MaterialTransfers (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        FromWarehouseId INT NOT NULL,
                        ToWarehouseId INT NOT NULL,
                        Notes VARCHAR(400) NULL,
                        Status VARCHAR(16) NOT NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UndoneAt datetime(6) NULL,
                        UndoneBy VARCHAR(80) NULL,
                        KEY IX_MaterialTransfers_FromWarehouseId_CreatedAt (FromWarehouseId, CreatedAt),
                        KEY IX_MaterialTransfers_ToWarehouseId_CreatedAt (ToWarehouseId, CreatedAt),
                        KEY IX_MaterialTransfers_Status (Status),
                        CONSTRAINT FK_MaterialTransfers_Warehouses_From FOREIGN KEY (FromWarehouseId)
                            REFERENCES Warehouses (Id) ON DELETE RESTRICT,
                        CONSTRAINT FK_MaterialTransfers_Warehouses_To FOREIGN KEY (ToWarehouseId)
                            REFERENCES Warehouses (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // مستودع الوثيقة: NULL يعني المستودع الرئيسي، فالمخزون القديم يبقى
                // صحيحاً بلا صفّين، والحركات الجديدة تُنسب لمكانها بلا تخمين لاحق.
                foreach (var docTable in new[] { "Purchases", "Sales", "PurchaseInvoices", "SalesInvoices" })
                {
                    if (TableExists(docTable) && !ColumnExists(docTable, "WarehouseId"))
                        Exec($"ALTER TABLE `{docTable}` ADD COLUMN WarehouseId INT NULL");
                }

                // ===== رفع السرعة المدفوع =====
                // الجدول جديد بالكامل، والمفاتيح الأجنبية كما يولّدها النموذج:
                // حذف العميل يمحو تاريخ رفع سرعته (كالفواتير)، وحذف سند المال لا
                // يمحوا السطر لأن العبرة بما كُتب في radreply ومتى يرجع.
                if (!TableExists("SpeedBoosts"))
                {
                    Exec(@"CREATE TABLE SpeedBoosts (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        ClientId INT NOT NULL,
                        Username VARCHAR(100) NOT NULL,
                        FromRate VARCHAR(24) NULL,
                        ToRate VARCHAR(24) NULL,
                        Amount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        StartsAt datetime(6) NOT NULL,
                        ExpiresAt datetime(6) NOT NULL,
                        Status VARCHAR(16) NOT NULL,
                        InvoiceId INT NULL,
                        PaymentId INT NULL,
                        Notes VARCHAR(400) NULL,
                        CreatedBy INT NULL,
                        CreatedByName VARCHAR(80) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        EndedAt datetime(6) NULL,
                        EndedBy VARCHAR(80) NULL,
                        KEY IX_SpeedBoosts_ClientId_Status (ClientId, Status),
                        KEY IX_SpeedBoosts_Status_ExpiresAt (Status, ExpiresAt),
                        KEY IX_SpeedBoosts_Username (Username),
                        KEY IX_SpeedBoosts_InvoiceId (InvoiceId),
                        KEY IX_SpeedBoosts_PaymentId (PaymentId),
                        CONSTRAINT FK_SpeedBoosts_Clients FOREIGN KEY (ClientId)
                            REFERENCES Clients (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_SpeedBoosts_Invoices FOREIGN KEY (InvoiceId)
                            REFERENCES Invoices (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_SpeedBoosts_Payments FOREIGN KEY (PaymentId)
                            REFERENCES Payments (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== سجلات الدخول والتفعيل (بند 14 من مخطط Sam) =====
                // جدولان جديدان بالكامل: لا ALTER على Users/Clients، فحالة القفل منفصلة
                // عن جداول الحسابات ولا ترقّباً على صفّ حيّ يلزم.
                // المفاتيح الأجنبية غائبة عن قصد: الرابط وصفّ القفل شاهدان على حدث،
                // وحذف الحساب لاحقاً لا يجوز أن يمحو أثر قفلٍ أو رابطاً استُهلك.
                if (!TableExists("ActivationLinks"))
                {
                    Exec(@"CREATE TABLE ActivationLinks (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        TokenHash VARCHAR(64) NOT NULL,
                        AccountType VARCHAR(16) NOT NULL,
                        AccountId INT NOT NULL,
                        Username VARCHAR(100) NOT NULL,
                        Purpose VARCHAR(16) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        ExpiresAt datetime(6) NOT NULL,
                        UsedAt datetime(6) NULL,
                        UsedIp VARCHAR(45) NULL,
                        RevokedAt datetime(6) NULL,
                        CreatedById INT NULL,
                        CreatedByName VARCHAR(100) NULL,
                        Notes VARCHAR(300) NULL,
                        UNIQUE KEY IX_ActivationLinks_TokenHash (TokenHash),
                        KEY IX_ActivationLinks_AccountType_AccountId (AccountType, AccountId),
                        KEY IX_ActivationLinks_CreatedAt (CreatedAt)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // صفّ القفلِ من الطبقةِ نفسها (#50)، ولا يظهرُ إلا في قاعدةٍ بُنيت بعدَها.
                // الأثرُ صامتٌ: حارسُ الدخولِ يلفُّ استثناءَ «الجدولُ غيرُ موجود» في سجلٍّ
                // ويكملُ كأنَّ العدَّادَ يعمل — فتنكشفُ كلُّ أسماءِ المستخدمين للتخمين.
                if (!TableExists("AuthLockouts"))
                {
                    Exec(@"CREATE TABLE AuthLockouts (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        AccountType VARCHAR(16) NOT NULL,
                        Username VARCHAR(100) NOT NULL,
                        FailedAttempts INT NOT NULL,
                        LastFailureAt datetime(6) NULL,
                        LockedUntil datetime(6) NULL,
                        LastIp VARCHAR(45) NULL,
                        UpdatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_AuthLockouts_AccountType_Username (AccountType, Username),
                        KEY IX_AuthLockouts_LockedUntil (LockedUntil)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== التوثيق الخطويّ للموظفين (البند 4.5) =====
                // ثلاثُ جداولَ لا عموداً على Users: التفعيلُ قرارُ صاحبِ الحسابِ لا قرارُ
                // الإدارة، ولا حقَّ لسطرٍ في جدولِ الموظفينِ أن يحملَ مفتاحَ بابٍ مشفّراً
                // يقرؤُهُ كلُّ من له SELECT على الجدول. البطاقةُ والرموزُ مفاتيحُ فتموتُ
                // بالنزْعِ المتسلسلِ مع صاحبِها؛ وورقةُ طلبِ الرمزِ شاهدٌ بلا مفتاحٍ
                // أجنبيٍّ كما روابطُ التفعيلِ قبلَها.
                if (TableExists("Users"))
                {
                    if (!TableExists("UserTwoFactors"))
                    {
                        Exec(@"CREATE TABLE UserTwoFactors (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            UserId INT NOT NULL,
                            SecretCipher VARCHAR(500) NOT NULL,
                            IsEnabled TINYINT(1) NOT NULL DEFAULT 0,
                            EnabledAt datetime(6) NULL,
                            CreatedAt datetime(6) NOT NULL,
                            UpdatedAt datetime(6) NOT NULL,
                            LastUsedStep BIGINT NULL,
                            UNIQUE KEY IX_UserTwoFactors_UserId (UserId),
                            CONSTRAINT FK_UserTwoFactors_Users FOREIGN KEY (UserId)
                                REFERENCES Users (Id) ON DELETE CASCADE
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                    }

                    if (!TableExists("TwoFactorRecoveryCodes"))
                    {
                        Exec(@"CREATE TABLE TwoFactorRecoveryCodes (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            UserId INT NOT NULL,
                            CodeHash VARCHAR(64) NOT NULL,
                            CreatedAt datetime(6) NOT NULL,
                            UsedAt datetime(6) NULL,
                            UsedIp VARCHAR(45) NULL,
                            UNIQUE KEY IX_TwoFactorRecovery_UserId_CodeHash (UserId, CodeHash),
                            KEY IX_TwoFactorRecovery_UserId_UsedAt (UserId, UsedAt),
                            CONSTRAINT FK_TwoFactorRecoveryCodes_Users FOREIGN KEY (UserId)
                                REFERENCES Users (Id) ON DELETE CASCADE
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                    }

                    if (!TableExists("TwoFactorChallenges"))
                    {
                        Exec(@"CREATE TABLE TwoFactorChallenges (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            TokenHash VARCHAR(64) NOT NULL,
                            UserId INT NOT NULL,
                            Username VARCHAR(100) NOT NULL,
                            CreatedAt datetime(6) NOT NULL,
                            ExpiresAt datetime(6) NOT NULL,
                            UsedAt datetime(6) NULL,
                            UsedIp VARCHAR(45) NULL,
                            Attempts INT NOT NULL DEFAULT 0,
                            UNIQUE KEY IX_TwoFactorChallenges_TokenHash (TokenHash),
                            KEY IX_TwoFactorChallenges_UserId_ExpiresAt (UserId, ExpiresAt),
                            KEY IX_TwoFactorChallenges_ExpiresAt (ExpiresAt)
                        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                    }
                }

                // ===== الحدُّ التصاعديُّ على الدخول بالاسم (البند 4.6) =====
                // جدولٌ واحدٌ بلا مفتاحٍ أجنبيٍّ: السطرُ شاهدٌ على أنَّ باباً سُئِلَ عن
                // سؤالٍ حسابيٍّ لاسمٍ معيّنٍ من عنوانٍ معيّن، وحذفُ الموظفِ لا يُمحى به
                // الأثرُ ولا تُعلَّقُ الترقيةُ على أسماءَ معلّقة. الجوابُ لا يُخزَّنُ أبداً
                // — operands الثلاثةُ تكفي، فيُحسَبُ عندَ الفحصِ.
                if (!TableExists("LoginCaptchas"))
                {
                    Exec(@"CREATE TABLE LoginCaptchas (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        TokenHash VARCHAR(64) NOT NULL,
                        AccountType VARCHAR(16) NOT NULL,
                        Username VARCHAR(100) NOT NULL,
                        OperandLeft INT NOT NULL,
                        OperandRight INT NOT NULL,
                        Op VARCHAR(4) NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        ExpiresAt datetime(6) NOT NULL,
                        UsedAt datetime(6) NULL,
                        UsedIp VARCHAR(45) NULL,
                        Attempts INT NOT NULL DEFAULT 0,
                        UNIQUE KEY IX_LoginCaptchas_TokenHash (TokenHash),
                        KEY IX_LoginCaptchas_Account_User_Used (AccountType, Username, UsedAt),
                        KEY IX_LoginCaptchas_ExpiresAt (ExpiresAt)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== المراكز كنطاق بيانات (كل شيء لمركز، والمالك يرى الكل) =====
                // حتى هنا كان الفرع وصفاً جغرافياً: عميلٌ له branchId وشاشةُ فروع، لكن
                // لا نقطة API تسأل عنه. الترقية كلها إضافيّة (أعمدة NULL + جداول جديدة)
                // فلا تُعيد بناء صفٍّ حيّ ولا تُبطئ إقلاعاً.
                if (TableExists("Users"))
                {
                    if (!ColumnExists("Users", "BranchId"))
                        Exec("ALTER TABLE Users ADD COLUMN BranchId INT NULL");
                    if (!ColumnExists("Users", "BranchScope"))
                        Exec("ALTER TABLE Users ADD COLUMN BranchScope VARCHAR(16) NOT NULL DEFAULT 'All'");
                    CreateIndex("Users", "IX_Users_BranchId", "(BranchId)");
                    if (!HasForeignKeyTo("Users", "BranchId", "Branches"))
                        Exec("ALTER TABLE `Users` ADD CONSTRAINT `FK_Users_Branches` FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE SET NULL");
                }

                if (!TableExists("UserBranchAccesses"))
                {
                    Exec(@"CREATE TABLE UserBranchAccesses (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        UserId INT NOT NULL,
                        BranchId INT NOT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        GrantedBy INT NULL,
                        UNIQUE KEY IX_UserBranchAccesses_UserId_BranchId (UserId, BranchId),
                        KEY IX_UserBranchAccesses_BranchId (BranchId),
                        CONSTRAINT FK_UserBranchAccesses_Users FOREIGN KEY (UserId)
                            REFERENCES Users (Id) ON DELETE CASCADE,
                        CONSTRAINT FK_UserBranchAccesses_Branches FOREIGN KEY (BranchId)
                            REFERENCES Branches (Id) ON DELETE CASCADE
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                if (TableExists("CashBoxes"))
                {
                    if (!ColumnExists("CashBoxes", "Currency"))
                        Exec("ALTER TABLE CashBoxes ADD COLUMN Currency VARCHAR(8) NOT NULL DEFAULT 'SYP'");
                    if (TableExists("Accounts"))
                    {
                        Exec(@"UPDATE CashBoxes SET Currency = 'USD'
                            WHERE Code IN ('USD', 'SHAMCASH-USD')
                               OR AccountId IN (SELECT Id FROM Accounts WHERE Code IN ('1103', '1105'))");
                    }
                    if (!ColumnExists("CashBoxes", "IsMain"))
                        Exec("ALTER TABLE CashBoxes ADD COLUMN IsMain TINYINT(1) NOT NULL DEFAULT 0");
                    if (!ColumnExists("CashBoxes", "BranchId"))
                        Exec("ALTER TABLE CashBoxes ADD COLUMN BranchId INT NULL");
                    if (!ColumnExists("CashBoxes", "CustodianUserId"))
                        Exec("ALTER TABLE CashBoxes ADD COLUMN CustodianUserId INT NULL");
                    CreateIndex("CashBoxes", "IX_CashBoxes_BranchId", "(BranchId)");
                    CreateIndex("CashBoxes", "IX_CashBoxes_CustodianUserId", "(CustodianUserId)");
                    if (!HasForeignKeyTo("CashBoxes", "BranchId", "Branches"))
                        Exec("ALTER TABLE `CashBoxes` ADD CONSTRAINT `FK_CashBoxes_Branches` FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE SET NULL");
                    if (!HasForeignKeyTo("CashBoxes", "CustodianUserId", "Users"))
                        Exec("ALTER TABLE `CashBoxes` ADD CONSTRAINT `FK_CashBoxes_Users` FOREIGN KEY (CustodianUserId) REFERENCES Users (Id) ON DELETE SET NULL");

                    // صندوقٌ واحد فقط على القاعدة = هو الصندوق الرئيسي حتماً. مع أكثر من
                    // صندوق لا تخمين: «أول صندوق مدرَج» ليس «صندوق المالك»، وخطأ هنا
                    // يوجّه كل تصفية إلى مكانٍ خطأ. البديل رسالةٌ في شاشة التصفية.
                    Exec(@"UPDATE CashBoxes SET IsMain = 1
                        WHERE (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes) AS allb) = 1
                          AND (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes WHERE IsMain = 1) AS mains) = 0");
                }

                // ===== عهدة الصناديق لكل موظفٍ نشط (بند ب6) =====
                // ثلاثُ حقائقَ تُكتَبُ مرةً في القاعدةِ لا في الشاشة: رئيسيٌّ واحدٌ
                // نشطٌ لا أكثر، وعهدةٌ واحدةٌ لكل حاملٍ في العملةِ الواحدة، ولكل
                // مستخدمٍ نشطٍ جيبانِ (ليرة ودولار) يبدأانِ فارغين. القاعدةُ تحرس
                // الأولى والثانية بفهرسٍ فريد، والثالثةُ تُنشأ هنا لتعملَ من أول
                // إقلاعٍ بعد النشر. أيُّ فشلٍ يُسجَّلُ ولا يُسقط الإقلاع.
                if (TableExists("CashBoxes") && ColumnExists("CashBoxes", "IsActive")
                    && ColumnExists("CashBoxes", "CustodianUserId"))
                {
                    // عمودٌ مولَّدٌ لا يُكتَبُ من التطبيق: 1 للنشطِ الرئيسيِّ وحده
                    // وNULL لغيره؛ وفهرسٌ فريدٌ عليه يمنعُ «رئيسيين» ولو نسي
                    // الخادمُ فحصَه، وNULLاتٌ متعددةٌ مسموحةٌ كما يقتضي MySQL.
                    if (!ColumnExists("CashBoxes", "MainFlag"))
                        Exec("ALTER TABLE CashBoxes ADD COLUMN MainFlag TINYINT " +
                             "GENERATED ALWAYS AS (IF(IsMain = 1 AND IsActive = 1, 1, NULL)) STORED");
                    if (!IndexExists("CashBoxes", "UQ_CashBoxes_OneMain"))
                        Exec($"CREATE UNIQUE INDEX UQ_CashBoxes_OneMain ON CashBoxes ({Indexed("CashBoxes", "MainFlag")})");

                    // عهدةٌ واحدةٌ لكل حاملٍ وعملة: صندوقانِ ليريّانِ لحاملٍ واحدٍ
                    // يجعلان «ردّ العهدة» سؤالاً عن أيّهما، ويقسمان الجردَ نصفين.
                    if (!IndexExists("CashBoxes", "UQ_CashBoxes_CustodianCurrency"))
                        Exec("CREATE UNIQUE INDEX UQ_CashBoxes_CustodianCurrency " +
                             $"ON CashBoxes ({Indexed("CashBoxes", "CustodianUserId")}, {Indexed("CashBoxes", "Currency")})");

                    // قرارُ المالك: ACT وحدَه الرئيسيُّ النشط. يُرفَعُ العلمُ عنه
                    // إن كان رئيساً آخرُ، ثم يُثبَّتُ عليه — لا يُلمَس ACT المعطَّل.
                    Exec(@"UPDATE CashBoxes SET IsMain = 0
                        WHERE IsMain = 1 AND Code <> 'ACT'
                          AND (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes
                               WHERE Code = 'ACT' AND IsActive = 1) AS act) = 1");
                    Exec(@"UPDATE CashBoxes SET IsMain = 1
                        WHERE Code = 'ACT' AND IsActive = 1
                          AND (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes
                               WHERE Code = 'ACT' AND IsMain = 1 AND IsActive = 1) AS done) = 0");

                    // الجيبانِ يُنشآنِ لكل نشطٍ بلا استثناء — حتى المدير: تحصيلُه
                    // المباشرُ يُقيَّدُ في عهدته ثم يُصفّى، فلا يختلطُ بالصندوق
                    // الرئيسي في تقريرِ الحركات. حدُّ التفعيل لحظةُ هذا الإقلاع:
                    // العمودُ CreatedAt يقطع ما قبلها (بلا عهدة) عمّا بعدها.
                    if (TableExists("Users") && ColumnExists("Users", "Status"))
                    {
                        Exec(@"INSERT INTO CashBoxes
                                (Code, Name, Currency, AccountId, Balance, IsActive, IsMain,
                                 BranchId, CustodianUserId, Notes, CreatedAt)
                            SELECT CONCAT('CUST-', u.Id, '-SYP'),
                                   LEFT(CONCAT('عهدة ', COALESCE(NULLIF(u.FullName, ''), u.Username)), 100),
                                   'SYP',
                                   (SELECT Id FROM Accounts WHERE Code = '1101' LIMIT 1),
                                   0, 1, 0, u.BranchId, u.Id,
                                   'عهدة آلية — تُصفّى إلى الصندوق الرئيسي ACT', NOW()
                            FROM Users u
                            LEFT JOIN CashBoxes b
                                   ON b.CustodianUserId = u.Id AND b.Currency = 'SYP'
                            WHERE u.Status = 'Active' AND b.Id IS NULL");
                        Exec(@"INSERT INTO CashBoxes
                                (Code, Name, Currency, AccountId, Balance, IsActive, IsMain,
                                 BranchId, CustodianUserId, Notes, CreatedAt)
                            SELECT CONCAT('CUST-', u.Id, '-USD'),
                                   LEFT(CONCAT('عهدة ', COALESCE(NULLIF(u.FullName, ''), u.Username)), 100),
                                   'USD',
                                   (SELECT Id FROM Accounts WHERE Code = '1103' LIMIT 1),
                                   0, 1, 0, u.BranchId, u.Id,
                                   'عهدة آلية — تُصفّى إلى الصندوق الرئيسي ACT', NOW()
                            FROM Users u
                            LEFT JOIN CashBoxes b
                                   ON b.CustodianUserId = u.Id AND b.Currency = 'USD'
                            WHERE u.Status = 'Active' AND b.Id IS NULL");
                    }
                }

                if (TableExists("CashBoxTransactions"))
                {
                    // الحشو التاريخي يجري مرةً واحدةً فقط: حين أُضيف عمودُ العملة في
                    // هذا الإقلاع تحديداً. كان يجري في كل إقلاع، فمن غيّر عملةَ صندوقٍ
                    // وجد كل حركاته القديمة أُعيد وسمُها بعملة الصندوق الجديدة، وكل
                    // سندٍ أساسُه صفرٌ حقيقيٌّ أُعيد كتابتُه بمبلغه.
                    var currencyAddedNow = !ColumnExists("CashBoxTransactions", "Currency");
                    if (currencyAddedNow)
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN Currency VARCHAR(8) NOT NULL DEFAULT 'SYP'");
                    if (!ColumnExists("CashBoxTransactions", "SourceCurrency"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN SourceCurrency VARCHAR(8) NULL");
                    if (!ColumnExists("CashBoxTransactions", "SourceAmount"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN SourceAmount DECIMAL(18,2) NULL");
                    if (!ColumnExists("CashBoxTransactions", "ExchangeRate"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN ExchangeRate DECIMAL(18,4) NOT NULL DEFAULT 1");
                    if (!ColumnExists("CashBoxTransactions", "SettlementRate"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN SettlementRate DECIMAL(18,4) NOT NULL DEFAULT 1");
                    if (!ColumnExists("CashBoxTransactions", "BaseAmount"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN BaseAmount DECIMAL(18,2) NOT NULL DEFAULT 0");
                    if (!ColumnExists("CashBoxTransactions", "ReversesTransactionId"))
                        Exec("ALTER TABLE CashBoxTransactions ADD COLUMN ReversesTransactionId INT NULL");
                    if (currencyAddedNow)
                    {
                        Exec(@"UPDATE CashBoxTransactions t
                            JOIN CashBoxes b ON b.Id = t.CashBoxId
                            SET t.Currency = b.Currency");
                        Exec("UPDATE CashBoxTransactions SET BaseAmount = Amount WHERE BaseAmount = 0");
                    }
                    if (!IndexExists("CashBoxTransactions", "UX_CashBoxTransactions_Reversal"))
                        Exec("CREATE UNIQUE INDEX UX_CashBoxTransactions_Reversal ON CashBoxTransactions " +
                             $"({Indexed("CashBoxTransactions", "ReversesTransactionId")})");
                }

                void LinkBranchDoc(string table)
                {
                    if (!TableExists(table) || !TableExists("Branches")) return;
                    if (!ColumnExists(table, "BranchId"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN BranchId INT NULL");
                    CreateIndex(table, $"IX_{table}_BranchId", "(BranchId)");
                    if (!HasForeignKeyTo(table, "BranchId", "Branches"))
                        Exec($"ALTER TABLE `{table}` ADD CONSTRAINT `FK_{table}_Branches` FOREIGN KEY (BranchId) REFERENCES Branches (Id) ON DELETE SET NULL");
                }

                LinkBranchDoc("SalesInvoices");
                LinkBranchDoc("PurchaseInvoices");
                LinkBranchDoc("Expenses");
                LinkBranchDoc("Quotations");

                // خلفية المستندات القديمة: تُنسَب إلى فرع صندوقها لأن الصندوق هو من
                // دفع وقبض. المستند بلا صندوق أو بصندوقٍ بلا فرع يبقى «غير مُنسَب» —
                // لا يُخترع له فرع، والمالك يرى عدّاده في شاشة الفروع.
                foreach (var doc in new[] { "SalesInvoices", "PurchaseInvoices", "Expenses" })
                {
                    if (!TableExists(doc) || !ColumnExists(doc, "BranchId") || !ColumnExists(doc, "CashBoxId")) continue;
                    Exec($@"UPDATE `{doc}` d
                        JOIN CashBoxes b ON d.CashBoxId = b.Id
                        SET d.BranchId = b.BranchId
                        WHERE d.BranchId IS NULL AND b.BranchId IS NOT NULL");
                }

                // عميلُ فاتورة البيع أسبق من صندوقها: صندوقُ الموظّف قد يكون مركزياً
                // بينما البضاعة بيعت في فرعٍ بعيد، فالوسم بالصندوق وحده ينسب مبيعات
                // حمص إلى خزنة دمشق. الحصر بـ IS NULL يحفظ ما سبق أن قرّرته المرآة.
                if (TableExists("SalesInvoices") && ColumnExists("SalesInvoices", "BranchId")
                    && TableExists("Clients") && ColumnExists("Clients", "BranchId"))
                {
                    Exec(@"UPDATE SalesInvoices d
                        JOIN Clients c ON d.ClientId = c.Id
                        SET d.BranchId = c.BranchId
                        WHERE d.BranchId IS NULL AND c.BranchId IS NOT NULL");
                }

                // عرض السعر لا صندوق له ولا مستودع: عميلُه هو أثره الوحيد، فله وحدة
                // يُنسَب إليها. العرض النقدي بلا عميل يبقى «غير مُنسَب» عمداً — المالك
                // يراه، وموظّف المركز لا يخترع مركزاً لعرضٍ لم يُحدَّد صاحبه بعد.
                if (TableExists("Quotations") && ColumnExists("Quotations", "BranchId")
                    && TableExists("Clients") && ColumnExists("Clients", "BranchId"))
                {
                    Exec(@"UPDATE Quotations d
                        JOIN Clients c ON d.ClientId = c.Id
                        SET d.BranchId = c.BranchId
                        WHERE d.BranchId IS NULL AND c.BranchId IS NOT NULL");
                }

                if (!TableExists("BranchSettlements"))
                {
                    Exec(@"CREATE TABLE BranchSettlements (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Number VARCHAR(40) NOT NULL,
                        Kind VARCHAR(16) NOT NULL,
                        BranchId INT NULL,
                        CustodianUserId INT NULL,
                        FromCashBoxId INT NOT NULL,
                        ToCashBoxId INT NOT NULL,
                        Amount DECIMAL(18,2) NOT NULL,
                        BalanceBefore DECIMAL(18,2) NOT NULL DEFAULT 0,
                        BalanceAfter DECIMAL(18,2) NOT NULL DEFAULT 0,
                        CountedAmount DECIMAL(18,2) NULL,
                        ShortageAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        SurplusAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
                        ApprovedByUserId INT NULL,
                        ApprovedAt datetime(6) NULL,
                        Status VARCHAR(16) NOT NULL DEFAULT 'Settled',
                        Date datetime(6) NOT NULL,
                        Method VARCHAR(20) NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedBy INT NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UndoneAt datetime(6) NULL,
                        UndoneBy VARCHAR(120) NULL,
                        UNIQUE KEY IX_BranchSettlements_Number (Number),
                        KEY IX_BranchSettlements_BranchId_Status (BranchId, Status),
                        KEY IX_BranchSettlements_CustodianUserId_Status (CustodianUserId, Status),
                        KEY IX_BranchSettlements_Date (Date),
                        CONSTRAINT FK_BranchSettlements_Branches FOREIGN KEY (BranchId)
                            REFERENCES Branches (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_BranchSettlements_CustodianUsers FOREIGN KEY (CustodianUserId)
                            REFERENCES Users (Id) ON DELETE SET NULL,
                        CONSTRAINT FK_BranchSettlements_FromCashBox FOREIGN KEY (FromCashBoxId)
                            REFERENCES CashBoxes (Id) ON DELETE RESTRICT,
                        CONSTRAINT FK_BranchSettlements_ToCashBox FOREIGN KEY (ToCashBoxId)
                            REFERENCES CashBoxes (Id) ON DELETE RESTRICT
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== سندُ التفريغ بمرحلتين: أعمدةٌ إضافيةٌ لا تلمس الصفوفَ القديمة =====
                // السنداتُ التاريخية أُنشئت بتصفيةٍ مباشرة: CountedAmount يبقى NULL فيها،
                // والعجزُ والزيادةُ صفراً، والاعتمادُ فارغاً، وحالتُها Settled كما سُجِّلت.
                if (TableExists("BranchSettlements"))
                {
                    if (!ColumnExists("BranchSettlements", "CountedAmount"))
                        Exec("ALTER TABLE BranchSettlements ADD COLUMN CountedAmount DECIMAL(18,2) NULL");
                    if (!ColumnExists("BranchSettlements", "ShortageAmount"))
                        Exec("ALTER TABLE BranchSettlements ADD COLUMN ShortageAmount DECIMAL(18,2) NOT NULL DEFAULT 0");
                    if (!ColumnExists("BranchSettlements", "SurplusAmount"))
                        Exec("ALTER TABLE BranchSettlements ADD COLUMN SurplusAmount DECIMAL(18,2) NOT NULL DEFAULT 0");
                    if (!ColumnExists("BranchSettlements", "ApprovedByUserId"))
                        Exec("ALTER TABLE BranchSettlements ADD COLUMN ApprovedByUserId INT NULL");
                    if (!ColumnExists("BranchSettlements", "ApprovedAt"))
                        Exec("ALTER TABLE BranchSettlements ADD COLUMN ApprovedAt datetime(6) NULL");
                }

                // ===== طبقة التلخيص التحليلي (radacct → ساعي/يومي) =====
                // الجولتان تكتبان وتحذفان بلا مفاتيح أجنبية: السطر رقمٌ مشتقٌّ يُعاد
                // بناؤه من radacct، وربطُه بالبطاقة يعني أن حذف مشتركٍ يمحو تاريخَ
                // مركزه أو يمنعه. العمودان ClientId وNasIp NOT NULL لأن المفتاح الفريد
                // على NULL يسمح بالسطر مرتين، فتتضاعف الساعةُ في اللوحة بصمت.
                if (!TableExists("UsageHourly"))
                {
                    Exec(@"CREATE TABLE UsageHourly (
                        Id BIGINT AUTO_INCREMENT PRIMARY KEY,
                        BucketAt datetime NOT NULL,
                        ClientId INT NOT NULL DEFAULT 0,
                        NasIp VARCHAR(64) NOT NULL DEFAULT '',
                        OnlineSeconds BIGINT NOT NULL DEFAULT 0,
                        BytesIn BIGINT NOT NULL DEFAULT 0,
                        BytesOut BIGINT NOT NULL DEFAULT 0,
                        Sessions INT NOT NULL DEFAULT 0,
                        UpdatedAt datetime(6) NOT NULL,
                        UNIQUE KEY UX_UsageHourly (BucketAt, ClientId, NasIp),
                        KEY IX_UsageHourly_ClientId_BucketAt (ClientId, BucketAt),
                        KEY IX_UsageHourly_BucketAt (BucketAt)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }
                if (!TableExists("UsageDaily"))
                {
                    Exec(@"CREATE TABLE UsageDaily (
                        Id BIGINT AUTO_INCREMENT PRIMARY KEY,
                        Day date NOT NULL,
                        ClientId INT NOT NULL DEFAULT 0,
                        NasIp VARCHAR(64) NOT NULL DEFAULT '',
                        OnlineSeconds BIGINT NOT NULL DEFAULT 0,
                        BytesIn BIGINT NOT NULL DEFAULT 0,
                        BytesOut BIGINT NOT NULL DEFAULT 0,
                        Sessions INT NOT NULL DEFAULT 0,
                        UpdatedAt datetime(6) NOT NULL,
                        UNIQUE KEY UX_UsageDaily (Day, ClientId, NasIp),
                        KEY IX_UsageDaily_ClientId_Day (ClientId, Day),
                        KEY IX_UsageDaily_Day (Day)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }
                CreateIndex("UsageHourly", "IX_UsageHourly_ClientId_BucketAt", "(ClientId, BucketAt)");
                CreateIndex("UsageHourly", "IX_UsageHourly_BucketAt", "(BucketAt)");
                CreateIndex("UsageDaily", "IX_UsageDaily_ClientId_Day", "(ClientId, Day)");
                CreateIndex("UsageDaily", "IX_UsageDaily_Day", "(Day)");

                // مفتاح الإعداد اسمٌ لا صفّ: كانت نقطة الحفظ تبحث ثم تضيف إن لم تجد،
                // فطلبان متزامنان على المفتاح نفسه يتركان سطرين، وتصبح القيمة التي
                // يقرأها النظام «أول ما تُصادفه الرحلة». العمود longtext فلا يُقبل عليه
                // مفتاحٌ فريد بلا طول، لذا يُفرَد بأول 64 حرفاً — وكل مفاتيح الكتالوج
                // أقصر من ذلك وأسمؤها متمايزة قبل هذه العلامة.
                if (TableExists("SystemSettings") && ColumnExists("SystemSettings", "Key"))
                {
                    Exec("DELETE FROM SystemSettings WHERE `Key` IS NULL OR `Key` = ''");
                    Exec(@"DELETE drop_row FROM SystemSettings drop_row
                            JOIN SystemSettings keep_row ON keep_row.`Key` = drop_row.`Key` AND keep_row.Id < drop_row.Id");
                    if (!IndexExists("SystemSettings", "UX_SystemSettings_Key"))
                        Exec("CREATE UNIQUE INDEX `UX_SystemSettings_Key` ON `SystemSettings` (`Key`(64))");
                }

                // ===== عملات الفواتير وقنوات الدفع =====
                // البيعُ قد يقع بالدولار أو عبر محفظةٍ إلكترونية، والعمود الذي يحمي
                // الدفاتر هو TotalBase: لا يجمع التقريرُ ليراتٍ مع دولارات في خانةٍ
                // واحدة. بلا backfill تصير كل فاتورةٍ سابقة صِفراً في الميزان لمجرد
                // أن عمودها الجديد وُلد صفرياً.
                void AddCurrencyColumns(string table)
                {
                    if (!TableExists(table)) return;
                    if (!ColumnExists(table, "Currency"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN Currency VARCHAR(8) NOT NULL DEFAULT 'SYP'");
                    if (!ColumnExists(table, "ExchangeRate"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN ExchangeRate DECIMAL(18,4) NOT NULL DEFAULT 1");
                    if (!ColumnExists(table, "TotalBase"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN TotalBase DECIMAL(18,2) NOT NULL DEFAULT 0");
                    if (!ColumnExists(table, "PaymentChannel"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN PaymentChannel VARCHAR(20) NOT NULL DEFAULT 'Cash'");
                    if (!ColumnExists(table, "PaymentReference"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN PaymentReference VARCHAR(80) NULL");
                    Exec($"UPDATE `{table}` SET TotalBase = Total WHERE TotalBase = 0 AND Currency = 'SYP'");
                }

                AddCurrencyColumns("SalesInvoices");
                AddCurrencyColumns("PurchaseInvoices");

                // ===== عملةُ أسعار البضاعة =====
                // بطاقةُ المادة هي صاحبة القرار: تُشترى البضاعة وتُبيع بالدولار، والليرةُ
                // استثناءٌ يُقوَّم بسعر يومه. الأعمدة nullable عمداً — الفراغُ يعني
                // «سعرٌ قديمٌ بالليرة»، أمّا وسمُ الصفوف القديمة دولاراً فيُضاعف أسعارها
                // بصمتٍ في كل تقريرٍ وميزان.
                void AddGoodsCurrencyColumn(string table, string column)
                {
                    if (TableExists(table) && !ColumnExists(table, column))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN `{column}` VARCHAR(8) NULL");
                }

                AddGoodsCurrencyColumn("Products", "PriceCurrency");
                AddGoodsCurrencyColumn("MaterialMovements", "CostCurrency");
                AddGoodsCurrencyColumn("Sales", "Currency");
                AddGoodsCurrencyColumn("Purchases", "Currency");
                AddGoodsCurrencyColumn("ClientOrders", "Currency");
                AddGoodsCurrencyColumn("Quotations", "Currency");

                // ===== الكميةُ عشريةٌ: الرفُّ يُباع بالكسرِ =====
                // سطرُ الفاتورةِ decimal(18,3) منذُ وُلِدَ، والرفُّ خلفَهُ INT: ٢٫٤ مِترٍ
                // تُحاسَبُ في الإيرادِ ٢٫٤ وتُخرَجُ من السجلِ ٢، فينشأُ فارقٌ بينَ ما بِيعَ
                // وما نقصَ لا يشرحُهُ سطرٌ ولا حركةٌ — وهو أوّلُ ما ينكسرُ في سؤالِ
                // «رصيدُ كلِّ يومٍ». التوسيعُ إلى DECIMAL(18,3) لا يُبدّلُ رقماً قائماً
                // (٣٨٠٤ تبقى ٣٨٠٤٫٠٠٠) بل يفتحُ القوسَ للكسرِ، ولا يسري إلا على عمودٍ
                // نوعُهُ صحيحٌ الآنَ، فمن وسَّعَتِهِ يدٌ قبلُ يُترَكُ وما هو عليه.
                void WidenQuantityColumn(string table, string column)
                {
                    if (!TableExists(table) || !ColumnExists(table, column)) return;

                    cmd.CommandText = @"SELECT DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT
                        FROM information_schema.columns
                        WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c";
                    cmd.Parameters.Clear();
                    var tP = cmd.CreateParameter(); tP.ParameterName = "t"; tP.Value = table; cmd.Parameters.Add(tP);
                    var cP = cmd.CreateParameter(); cP.ParameterName = "c"; cP.Value = column; cmd.Parameters.Add(cP);

                    string dataType, nullable;
                    object defaultValue;
                    using (var rdr = cmd.ExecuteReader())
                    {
                        if (!rdr.Read()) return;
                        dataType = rdr.GetValue(0)?.ToString();
                        nullable = rdr.GetValue(1)?.ToString();
                        defaultValue = rdr.IsDBNull(2) ? null : rdr.GetValue(2);
                    }

                    if (dataType != "tinyint" && dataType != "smallint" && dataType != "mediumint"
                        && dataType != "int" && dataType != "bigint")
                        return;

                    // الفراغُ يُبقي العمودَ NOT NULL كما كانَ، فالكميةُ لا تُترَكُ بلا رقمٍ
                    // لأنَّ «لا شيءَ» في السجلِ تُقرَأُ صِفراً في كلِّ معادلةِ تسويةٍ بعدها.
                    var def = nullable == "YES" ? "NULL" : "NOT NULL";
                    if (defaultValue != null)
                        def += $" DEFAULT {(int.TryParse(defaultValue.ToString(), out _) ? defaultValue.ToString() : "'" + defaultValue + "'")}";

                    Exec($"ALTER TABLE `{table}` MODIFY COLUMN `{column}` DECIMAL(18,3) {def}");
                }

                WidenQuantityColumn("Products", "Quantity");
                WidenQuantityColumn("ProductStocks", "Quantity");
                WidenQuantityColumn("MaterialMovements", "Quantity");
                WidenQuantityColumn("MaterialMovements", "BalanceAfter");
                WidenQuantityColumn("Sales", "Quantity");
                WidenQuantityColumn("Purchases", "Quantity");

                if (TableExists("MaterialMovements") && !ColumnExists("MaterialMovements", "SourceLineId"))
                    Exec("ALTER TABLE `MaterialMovements` ADD COLUMN `SourceLineId` INT NULL");

                // حركةٌ واحدةٌ لكلِّ سطرِ مستندٍ على كلِّ رفٍّ: تكرارُ الترحيلِ هو الخطرُ
                // الأكبرُ في التسويةِ التاريخية، فإعادةُ استيرادِ ملفٍّ أو ضغطٌ مزدوجٌ كانَ
                // يكتبُ حركةً ثانيةً باسمِ المرجعِ نفسِهِ فينقصُ المخزونُ مرتينَ بينما
                // الفاتورةُ نفسُها محميّةٌ برقْمِها الفريد. السطرُ لا الرأسُ هو الحدُّ:
                // فاتورةٌ فيها المادةُ مرّتينِ سطرانِ مشروعانِ، فمرجعُ الرأسِ وحدَهُ كانَ
                // يرفضُ فاتورةً صحيحة. NULL يبقى متكرراً بلا حدٍّ في فهرسِ MySQL الفريد،
                // فتحركاتُ «Manual» والجردُ بلا سطرٍ لا تُقصى. قبلَ الإنشاءِ تُعَدُّ
                // التكراراتُ: إن وُجِدَت يُسعَّلُ العطلُ ويؤجَّلُ الفهرسُ، فإقلاعُ النظامِ
                // لا يقفُ على دفترٍ فيه صدعٌ من قبلُ.
                if (TableExists("MaterialMovements") && !IndexExists("MaterialMovements", "UX_MaterialMovements_Posting"))
                {
                    cmd.CommandText = @"SELECT COUNT(*) FROM (
                        SELECT ReferenceType, ReferenceId, SourceLineId, WarehouseId, Direction
                        FROM MaterialMovements
                        WHERE ReferenceId IS NOT NULL AND SourceLineId IS NOT NULL
                        GROUP BY ReferenceType, ReferenceId, SourceLineId, WarehouseId, Direction
                        HAVING COUNT(*) > 1) AS dups";
                    cmd.Parameters.Clear();
                    var movementDups = Convert.ToInt32(cmd.ExecuteScalar());
                    if (movementDups == 0)
                    {
                        Exec("CREATE UNIQUE INDEX UX_MaterialMovements_Posting ON MaterialMovements " +
                             "(ReferenceType, ReferenceId, SourceLineId, " +
                             Indexed("MaterialMovements", "WarehouseId") + ", " +
                             Indexed("MaterialMovements", "Direction") + ")");
                    }
                    else
                    {
                        Fail("CREATE UNIQUE INDEX UX_MaterialMovements_Posting skipped",
                            new InvalidOperationException(
                                $"{movementDups} سطرُ مستندٍ له أكثرُ من حركةٍ على الرفِّ نفسِهِ في MaterialMovements — الفهرسُ الفريدُ مؤجَّلٌ حتى تُصحَّحَ السجلات"));
                    }
                }

                // ===== لقطةُ السطرِ: ما وُقّعَ عليهِ لا ما يوازيهِ اليومُ =====
                // الرأسُ يحفظُ سعرَ صرفِهِ منذُ فصلِ العملتين، أمّا السطرُ ففارغٌ: بطاقةٌ
                // ليرِيّةُ التكلفةِ وسطَ فاتورةٍ دولارِيّةٍ تُقسَمُ على سعرِ رأسِها، فيُقرأُ
                // رقمٌ ليرِيٌّ دولاراً. لقطةٌ لكلِّ سطرٍ تجعلُ المتوسطَ المرجَّحَ يدخلُهُ
                // رقمٌ بعملةٍ واحدةٍ، وتجعلُ الفاتورةَ القديمةَ تُقرأُ كما وُقّعَت لو تغيّرَ
                // السوقُ. nullable عمداً: السطرُ القديمُ وُقّعَ بلا لقطةٍ، واختراعُ سعرٍ لهُ
                // اليومَ كذبٌ على الميزانِ — والتاريخُ لا يُعادُ تقييمُهُ أبداً.
                void AddLineSnapshotColumns(string table)
                {
                    if (!TableExists(table)) return;
                    if (!ColumnExists(table, "ExchangeRate"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN ExchangeRate DECIMAL(18,4) NULL");
                    if (!ColumnExists(table, "PriceSyp"))
                        Exec($"ALTER TABLE `{table}` ADD COLUMN PriceSyp DECIMAL(18,2) NULL");
                }

                AddLineSnapshotColumns("SalesInvoiceItems");
                AddLineSnapshotColumns("PurchaseInvoiceItems");

                // ===== تكلفةٌ مُجمَّدةٌ على السطرِ لا قراءةٌ من البطاقةِ =====
                // قيدُ 5101 كان يقرَأُ CostPrice لحظةَ الحفظِ، فبطاقةٌ تُعادُ تسعيرُها
                // بعدَ يومٍ تُلغي ما كُتِبَ في الدفترِ: نفسُ الفاتورةِ تُقلِّبُ ربحَ الفترةِ
                // بينَ قراءةٍ وقراءةٍ. لقطةُ السطرِ تجعلُ الصادرَ رقمٌ واحدٌ كُتِبَ مرَّةً،
                // ووسمُ المصدرِ يفرِّقُ «بطاقةٌ بلا ثمنٍ» عن «ثمنُها صفرٌ» — والثانيةُ
                // تُبرِّئُ ربحاً لا شاهدَ لهُ، وهو ما يمنعُهُ إغلاقُ الفترةِ.
                if (TableExists("SalesInvoiceItems") && !ColumnExists("SalesInvoiceItems", "UnitCostSyp"))
                    Exec("ALTER TABLE `SalesInvoiceItems` ADD COLUMN UnitCostSyp DECIMAL(18,2) NULL");
                if (TableExists("SalesInvoiceItems") && !ColumnExists("SalesInvoiceItems", "CostSource"))
                    Exec("ALTER TABLE `SalesInvoiceItems` ADD COLUMN CostSource VARCHAR(16) NULL");
                if (TableExists("SalesInvoices") && !ColumnExists("SalesInvoices", "CostingStatus"))
                    Exec("ALTER TABLE `SalesInvoices` ADD COLUMN CostingStatus VARCHAR(16) NULL");

                // ===== ورقةُ جردٍ تاريخيةٌ: للرصيدِ مصدرٌ وساعةُ عدٍّ لا ساعةُ إدخالٍ =====
                // استيرادُ ShamTechPOS كتبَ أرصدةً باسمِهِ في 30/11 بلا وثيقةٍ تُسألُ، فبقيَ
                // سؤالُ «من أينَ هذا الرفُّ؟» بلا جوابٍ — ومن لا جوابَ لهُ لا يُعتمَدُ رصيدُهُ.
                // الورقةُ تُثبِتُ تاريخَ العدِّ (18/11) وتربطُ الحركاتِ القائمةَ بها، ولا تُمحِي
                // حركةً ولا تُبدِّلُ كمّيَةً ولا تاريخاً: النسبةُ كتابةٌ في عمودٍ فارغٍ فقط.
                //
                // لا CREATE TABLE هنا، وهذا قرارٌ مقيسٌ لا سهوٌ: الكتلةُ العامَةُ في أعلى
                // Upgrade تبني كلَّ جدولٍ ناقصٍ من نموذجِ EF نفسِهِ (مع «IF NOT EXISTS» الذي
                // يضمنُهُ MakeResumable)، فعبارةٌ مكتوبةُ اليدِ لهذينِ الجدولَينِ لا تُنفَّذُ
                // أبداً — تبقى نصّاً يقرَأُهُ الإنسانُ ويصدِّقُ أنَّهُ المخطَّطُ. المقيسُ هنا
                // كانَ أضحوكةً مرّةً: كتبتُ «TINYINT(1) NOT NULL DEFAULT 0» بينما يبنيهِ
                // النموذجُ بلا افتراضيٍّ، ومرَّ الحاجزُ أخضرَ لأنَّهُ كانَ يقارنُ النموذجَ
                // بنفسِهِ. الحارسُ الآنَ يُسمّي العقدَ حرفيّاً في
                // HistoricalStockCountTests.ThePatcherBuildsWhatTheModelDescribes، ومن عدَّلَ
                // الاتّساعَ في النموذجِ حمَرَ المقياسُ لا صَمَتَ. العمودُ على جدولٍ قائمٍ
                // يحتاجُ ALTER مكتوباً لأنَّ الكتلةَ العامَةَ لا تُضيفُ أعمدةً؛ الجدولُ
                // الجديدُ لا يحتاجُ شيئاً هنا، وقد بقيَ الشرحُ ليُعلِنَ أنَّ الغيابَ مقصودٌ.

                // وسمُ اليدِ على البطاقةِ: سعرٌ كتبَهُ الموظّفُ بيدِهِ لا يُولَدُ من ضربٍ
                // جارٍ، فلا يعيدُهُ تسجيلُ سعرِ يومٍ جديدٍ إلى حسابٍ. null = لم تَمسّهُ يدٌ
                // (حالةُ كلِّ بطاقةٍ قبلَ هذا العمودِ)، ولا تُوسَمُ القديمةُ تلقائياً لأنَّ
                // الوسمَ زعمٌ أنَّ يداً كانت هُنا.
                if (TableExists("Products") && !ColumnExists("Products", "PriceManualOverride"))
                    Exec("ALTER TABLE `Products` ADD COLUMN PriceManualOverride TINYINT(1) NULL");

                // يقينُ التكلفةِ ومستندُها: ثمنٌ مكتوبٌ على بطاقةٍ لا يخبرُ أحداً هل خلفَهُ
                // فاتورةٌ أم يدٌ أم صفرُ استيرادٍ — وبلا هذا الفرقِ تُعرَضُ أرباحٌ «نهائيةً»
                // وهي مبنيةٌ على أرقامٍ لم يسألْها أحدٌ. العمودانِ nullable عمداً: البطاقةُ
                // التي لم تُسألْ قطُّ تُقرَأُ «مجهولةً»، ولا تُرقى «مؤكدةً» لأنَّ الترقيةَ
                // مرَّتْ من هنا — الوسمُ زعمٌ يحتاجُ كاتباً لا عموداً. جدولُ الشاهدِ
                // (CostChangeEntries) جديدٌ كلّيّةً، تبنيهِ الكتلةُ العامَةُ من النموذجِ.
                if (TableExists("Products") && !ColumnExists("Products", "CostConfidence"))
                    Exec("ALTER TABLE `Products` ADD COLUMN CostConfidence VARCHAR(16) NULL");
                if (TableExists("Products") && !ColumnExists("Products", "CostBasis"))
                    Exec("ALTER TABLE `Products` ADD COLUMN CostBasis VARCHAR(96) NULL");

                // يقينُ الثمنِ كما كانَ يومَ خرجَ السطرُ: «UnitCostSyp» رقمٌ بلا شاهدٍ،
                // وقد كُتِبَ من بطاقةٍ مؤكَّدةٍ أو من تقديرٍ أو من رقمٍ لم يسألْهُ أحدٌ.
                // من قرَأَ الربحَ من الرقمِ وحدَهُ حسَبَ ربحاً «نهائياً» على ثمنٍ لم يوقّعْ
                // عليهِ أحدٌ. null = سطرٌ وُقّعَ قبلَ هذا العمودِ، أيْ «لم تُسألِ البطاقةُ»،
                // فلا يُمَّلُ «مؤكَّداً» ولا «تقديريةً» — والعلامةُ القديمةُ تُعلَنُ معلَّقةً.
                if (TableExists("SalesInvoiceItems") && !ColumnExists("SalesInvoiceItems", "UnitCostConfidence"))
                    Exec("ALTER TABLE `SalesInvoiceItems` ADD COLUMN UnitCostConfidence VARCHAR(16) NULL");

                // لقطةُ التسوية: ما خرج أو دخل في يد الموظف فعلياً، لا ما يوازيه سعرُ
                // اليوم التالي. بلا هذه الأعمدةِ الثلاثةِ يُعكَس السندُ عند الحذف بسعرٍ
                // متحرّك فيترك في الصندوق فجوةً لا يشرحها سطرٌ في الدفتر.
                // والدفعةُ تُضاف إليهما لأن الباقةَ ليرِيّةُ الثمن ويدُ الدافع قد تحمل
                // دولاراً: Amount يبقى ليرتَه بها تُقرأ الديونُ، وأمّا SettlementAmount
                // فما وقعَ في الصندوقِ بعملةِ الصندوقِ نفسِه، دولارٌ في صندوقٍ دولاريٍّ
                // وليرةٌ بسعرِ واحدٍ في غيرِه، فلا يُجمَعُ رقمٌ من جيبَينِ مالاً واحداً.
                foreach (var settleTable in new[] { "SalesInvoices", "PurchaseInvoices", "Payments" })
                {
                    if (!TableExists(settleTable)) continue;
                    if (!ColumnExists(settleTable, "SettlementCurrency"))
                        Exec($"ALTER TABLE `{settleTable}` ADD COLUMN SettlementCurrency VARCHAR(8) NULL");
                    if (!ColumnExists(settleTable, "SettlementRate"))
                        Exec($"ALTER TABLE `{settleTable}` ADD COLUMN SettlementRate DECIMAL(18,4) NULL");
                    if (!ColumnExists(settleTable, "SettlementAmount"))
                        Exec($"ALTER TABLE `{settleTable}` ADD COLUMN SettlementAmount DECIMAL(18,2) NULL");
                }

                // سندُ الصرفِ كان يُخزّن المبلغَ وحدَه، فيُصرف من صندوقٍ دولاريٍّ ثم
                // يُجمَع في تقريرٍ مع مصروفاتٍ ليريّة: «50» من هنا و«50» من هناك تصير
                // مئةً لا تساوي شيئاً. Currency وExchangeRate وBaseAmount تُلتقط كلها
                // من حركة الصندوق نفسها وقتَ الصرف، فالتجميعُ على الليرة لا على الرقم.
                if (TableExists("Expenses"))
                {
                    if (!ColumnExists("Expenses", "Currency"))
                        Exec("ALTER TABLE `Expenses` ADD COLUMN Currency VARCHAR(8) NULL");
                    if (!ColumnExists("Expenses", "ExchangeRate"))
                        Exec("ALTER TABLE `Expenses` ADD COLUMN ExchangeRate DECIMAL(18,4) NULL");
                    if (!ColumnExists("Expenses", "BaseAmount"))
                        Exec("ALTER TABLE `Expenses` ADD COLUMN BaseAmount DECIMAL(18,2) NULL");
                }

                // تحويلُ الدفتر القديم إلى الدولار بابٌ مُطفأ: الأسعار لا تُعاد قيمتُها إلا
                // بسعرٍ صريحٍ يكتبه المالك، وشرطُ `IS NULL` يمنع مزدوجَ التحويل لو أعيد
                // تشغيل الترقية. الحركاتُ والفواتيرُ السابقة لا يلمسها أحدٌ أبداً — تاريخٌ
                // قُوِّم بسعر يومه، وتغييره كذبٌ على الميزان.
                decimal cutoverRate;
                decimal.TryParse(config?["Accounting:GoodsUsdCutoverRate"],
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out cutoverRate);
                if (IsTrueConfig("Accounting:GoodsUsdCutoverEnabled") && cutoverRate > 0m
                    && TableExists("Products"))
                {
                    var rateText = cutoverRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Exec($@"UPDATE Products SET
                            CostPrice = ROUND(CostPrice / {rateText}, 2),
                            SellPrice = ROUND(SellPrice / {rateText}, 2),
                            PriceCurrency = 'USD'
                        WHERE PriceCurrency IS NULL");
                    Console.WriteLine($"🔄 DatabaseUpgrader: حُوِّلت أسعارُ البطاقاتِ القديمةِ إلى الدولار " +
                        $"بسعر {rateText} ليرةٍ للدولار — الموادُ المُحوَّلةُ هي ما لم تكن موسومةً من قبل.");
                }
                else if (IsTrueConfig("Accounting:GoodsUsdCutoverEnabled"))
                {
                    Console.Error.WriteLine(
                        "⚠️ DatabaseUpgrader: بابُ تحويلِ الأسعارِ مفتوحٌ بلا Accounting:GoodsUsdCutoverRate " +
                        "— لم تَتَحَوَّل مادةٌ خوفاً من تقييمٍ عشوائي.");
                }

                // ===== عملةُ الرواتب =====
                // الراتبُ يُقام بالدولار كما تُقام البضاعة، وصندوقُ الدفع قد يكون ليرياً.
                // الأعمدة nullable عمداً: الفراغُ «راتبٌ قديمٌ بالليرة»، ووسمُ الرواتبِ
                // القديمة دولاراً يرفع تكلفةَ العملِ عشراتِ الآلافِ من المرّات بصمت.
                // مسيراتُ المدفوعِ لا تُمسّ — كلٌّ دُفع من صندوقه بسعرِ يومه.
                if (TableExists("Employees") && !ColumnExists("Employees", "SalaryCurrency"))
                    Exec("ALTER TABLE Employees ADD COLUMN SalaryCurrency VARCHAR(8) NULL");

                if (TableExists("PayrollRuns"))
                {
                    if (!ColumnExists("PayrollRuns", "Currency"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN Currency VARCHAR(8) NULL");
                    if (!ColumnExists("PayrollRuns", "ExchangeRate"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN ExchangeRate DECIMAL(18,4) NULL");
                    if (!ColumnExists("PayrollRuns", "NetBase"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN NetBase DECIMAL(18,2) NOT NULL DEFAULT 0");
                    if (!ColumnExists("PayrollRuns", "SettlementCurrency"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN SettlementCurrency VARCHAR(8) NULL");
                    if (!ColumnExists("PayrollRuns", "SettlementRate"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN SettlementRate DECIMAL(18,4) NULL");
                    if (!ColumnExists("PayrollRuns", "SettlementAmount"))
                        Exec("ALTER TABLE PayrollRuns ADD COLUMN SettlementAmount DECIMAL(18,2) NULL");

                    // المسيرُ المدفوعُ قبل هذا العمود ليرِيٌّ حتماً: لم يكن للدولارِ في
                    // الرواتبِ ذكرٌ، فقيمَتُه بالليرة هي عددُ ما خرج من الصندوق يومَها.
                    Exec("UPDATE PayrollRuns SET NetBase = NetTotal " +
                         "WHERE NetBase = 0 AND Currency IS NULL AND Status = 'Paid'");
                }

                // تحويلُ الرواتبِ القديمة إلى الدولار بابٌ مُطفأ هو الآخر: لا رقمٌ يُعاد
                // قيمتُه إلا بسعرٍ صريحٍ يكتبه المالك، وشرطُ IS NULL يمنع مزدوجَ التحويل
                // لو أعيد تشغيلُ الترقية على القاعدة نفسها.
                decimal payrollCutoverRate;
                decimal.TryParse(config?["Accounting:PayrollUsdCutoverRate"],
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out payrollCutoverRate);
                if (IsTrueConfig("Accounting:PayrollUsdCutoverEnabled") && payrollCutoverRate > 0m
                    && TableExists("Employees"))
                {
                    var rateText = payrollCutoverRate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Exec($@"UPDATE Employees SET
                            BaseSalary = ROUND(BaseSalary / {rateText}, 2),
                            SalaryCurrency = 'USD'
                        WHERE SalaryCurrency IS NULL");
                    Console.WriteLine($"🔄 DatabaseUpgrader: حُوِّلت رواتبُ الموظفينَ القديمةِ إلى الدولار " +
                        $"بسعر {rateText} ليرةٍ للدولار — من لم يكن راتبُه موسوماً من قبل.");
                }
                else if (IsTrueConfig("Accounting:PayrollUsdCutoverEnabled"))
                {
                    Console.Error.WriteLine(
                        "⚠️ DatabaseUpgrader: بابُ تحويلِ الرواتبِ مفتوحٌ بلا Accounting:PayrollUsdCutoverRate " +
                        "— لم يَتَحَوَّل راتبٌ خوفاً من تقييمٍ عشوائي.");
                }

                // حساب 1104 «محفظة شام كاش» موجودٌ في الدليل منذ البداية بلا صندوقٍ
                // يُمسكه: القبض بالمحفظة كان يسري في صندوق النقد فيختلط ما في الجيب
                // بما في التطبيق. الصندوق يُنشَأ مرةً واحدة ويُربَط بالحساب نفسه.
                // ومعه 1105: شام كاش محفظتان في التطبيق لا واحدة — ما بالدولار ليس
                // ما بالليرة، وجمعهما في سطرٍ واحد يُقرِّئ الدفترَ دولاراً بليرة.
                if (TableExists("CashBoxes") && TableExists("Accounts"))
                {
                    Exec(@"INSERT INTO CashBoxes (Code, Name, Currency, AccountId, Balance, IsActive, Notes, CreatedAt, IsMain)
                            SELECT 'SHAMCASH', 'محفظة الشام كاش بالليرة', 'SYP',
                                   (SELECT Id FROM Accounts WHERE Code = '1104' LIMIT 1),
                                   0, 1, 'نقدٌ إلكتروني: ما في التطبيق لا ما في الجيب', NOW(), 0
                            WHERE (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes WHERE Code = 'SHAMCASH') AS existing) = 0
                              AND (SELECT COUNT(*) FROM (SELECT Id FROM Accounts WHERE Code = '1104') AS acc) = 1");
                    Exec(@"INSERT INTO CashBoxes (Code, Name, Currency, AccountId, Balance, IsActive, Notes, CreatedAt, IsMain)
                            SELECT 'SHAMCASH-USD', 'محفظة الشام كاش بالدولار', 'USD',
                                   (SELECT Id FROM Accounts WHERE Code = '1105' LIMIT 1),
                                   0, 1, 'محفظة الدولار في تطبيق الشام كاش — لا تُجمع مع الليرة', NOW(), 0
                            WHERE (SELECT COUNT(*) FROM (SELECT Id FROM CashBoxes WHERE Code = 'SHAMCASH-USD') AS existing) = 0
                              AND (SELECT COUNT(*) FROM (SELECT Id FROM Accounts WHERE Code = '1105') AS acc) = 1");
                    // الاسم القديم لم يعد يفرّق؛ التجديد فقط على الاسم الافتراضي حتى
                    // لا يدوس اسماً وضعه موظفٌ بيده.
                    Exec("UPDATE CashBoxes SET Name = 'محفظة الشام كاش بالليرة' " +
                         "WHERE Code = 'SHAMCASH' AND Name = 'محفظة الشام كاش'");
                }
                // ===== التنبيهات داخل التطبيق: خللُ برجٍ لمن حُدِّد له =====
                // إشعارٌ لكل مستخدمٍ لا حدثٌ واحدٌ يُقرأ بالعين نفسها: الجرسُ يجب أن
                // يقرّع بما على صاحبه أن يفعل، ومن لا شاشة أبراجَ له لا شأن له بسقوطِ
                // برج. بصمةُ المنع فريدةً هي الحاجزُ دون إعادةِ القرع — فالحلقةُ تدقّ
                // كل ثوانٍ والجهازُ الساقطُ يبقى ساقطاً في كل دقّة.
                if (!TableExists("AppNotifications"))
                {
                    Exec(@"CREATE TABLE AppNotifications (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Type VARCHAR(24) NOT NULL,
                        UserId INT NOT NULL,
                        Title VARCHAR(200) NOT NULL,
                        Body VARCHAR(600) NULL,
                        Severity VARCHAR(12) NOT NULL DEFAULT 'danger',
                        Link VARCHAR(200) NULL,
                        TowerSiteId INT NULL,
                        TowerName VARCHAR(200) NULL,
                        DeviceType VARCHAR(16) NULL,
                        DeviceId INT NULL,
                        DeviceName VARCHAR(200) NULL,
                        DedupeKey VARCHAR(96) NOT NULL,
                        IsRead TINYINT(1) NOT NULL DEFAULT 0,
                        CreatedAt datetime(6) NOT NULL,
                        ReadAt datetime(6) NULL,
                        UNIQUE KEY IX_AppNotifications_DedupeKey (DedupeKey),
                        KEY IX_AppNotifications_UserId_IsRead_CreatedAt (UserId, IsRead, CreatedAt),
                        CONSTRAINT FK_AppNotifications_Users FOREIGN KEY (UserId)
                            REFERENCES Users (Id) ON DELETE CASCADE
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // «لمن يصل التنبيه؟» — سطرٌ لكل رجلٍ وحدث. TowerSiteId صفرٌ = كل الأبراج،
                // وصفرٌ لا null لأن المفتاح الفريد على null يسمح بالسطر مرتين للرجل نفسه.
                if (!TableExists("AlertSubscriptions"))
                {
                    Exec(@"CREATE TABLE AlertSubscriptions (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        UserId INT NOT NULL,
                        EventType VARCHAR(24) NOT NULL,
                        TowerSiteId INT NOT NULL DEFAULT 0,
                        IsEnabled TINYINT(1) NOT NULL DEFAULT 1,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_AlertSubscriptions_UserId_EventType_TowerSiteId
                            (UserId, EventType, TowerSiteId),
                        CONSTRAINT FK_AlertSubscriptions_Users FOREIGN KEY (UserId)
                            REFERENCES Users (Id) ON DELETE CASCADE
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // ===== اكتشاف المايكروتيك وقوالب الضبط =====
                // سطرُ الاكتشاف سجلُ رؤيةٍ لا بطاقة: لا مستخدم ولا كلمة مرور فيه،
                // فالاكتشاف يقرأ مَن ظهر ولا يجرّب دخولاً على أحد. البصمةُ الفريدة
                // تُدمج رؤيتين للجهاز نفسه في سطرٍ واحدٍ يتقدّم عدّادُه بدل أن
                // تتضخّم القائمة بكل دورة. الفراغُ لا null في أعمدة البصمة لأن
                // المفتاح الفريد على null يسمح بتكرار السطر للرجل نفسه.
                if (!TableExists("DiscoveryOwnerships"))
                {
                    Exec(@"CREATE TABLE IF NOT EXISTS DiscoveryOwnerships (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Kind VARCHAR(16) NOT NULL,
                        Identity VARCHAR(96) NOT NULL,
                        TargetId INT NULL,
                        TargetIsTo TINYINT(1) NOT NULL DEFAULT 0,
                        TowerSiteId INT NULL,
                        MacAddress VARCHAR(17) NULL,
                        ObservedIp VARCHAR(45) NULL,
                        IsManual TINYINT(1) NOT NULL DEFAULT 0,
                        IsSuppressed TINYINT(1) NOT NULL DEFAULT 0,
                        UNIQUE KEY IX_DiscoveryOwnership_Identity (Kind, Identity),
                        KEY IX_DiscoveryOwnership_Target (Kind, TargetId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;");
                }

                if (!TableExists("MikroTikDiscoveredDevices"))
                {
                    Exec(@"CREATE TABLE MikroTikDiscoveredDevices (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Address VARCHAR(64) NOT NULL DEFAULT '',
                        ApiPort INT NOT NULL DEFAULT 8728,
                        MacAddress VARCHAR(23) NOT NULL DEFAULT '',
                        Identity VARCHAR(96) NULL,
                        Model VARCHAR(96) NULL,
                        Version VARCHAR(48) NULL,
                        Source VARCHAR(12) NOT NULL DEFAULT 'Neighbor',
                        ViaDeviceId INT NULL,
                        ViaDeviceName VARCHAR(128) NULL,
                        ViaInterface VARCHAR(64) NULL,
                        Status VARCHAR(12) NOT NULL DEFAULT 'New',
                        DeviceId INT NULL,
                        FirstSeenAt datetime(6) NOT NULL,
                        LastSeenAt datetime(6) NOT NULL,
                        SeenCount INT NOT NULL DEFAULT 1,
                        Notes VARCHAR(500) NULL,
                        UNIQUE KEY IX_MikroTikDiscovered_Address_Port_Mac (Address, ApiPort, MacAddress),
                        KEY IX_MikroTikDiscovered_Status_LastSeen (Status, LastSeenAt),
                        CONSTRAINT FK_MikroTikDiscovered_MikroTikDevices FOREIGN KEY (DeviceId)
                            REFERENCES MikroTikDevices (Id) ON DELETE SET NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // قالب الضبط نصُّ RouterOS خام: سطرٌ لكل أمرٍ كامل كما يُكتب في
                // التيرمنال. القالبُ لا يحمل اعتمادياتٍ أبداً — تُؤخذ من البطاقة
                // لحظة التنفيذ، فلا يُخزَّن سرٌّ في مكانٍ يُعرض على الشاشة.
                if (!TableExists("MikroTikProvisionProfiles"))
                {
                    Exec(@"CREATE TABLE MikroTikProvisionProfiles (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(120) NOT NULL,
                        Description VARCHAR(400) NULL,
                        Commands LONGTEXT NULL,
                        IsDefault TINYINT(1) NOT NULL DEFAULT 0,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        LastAppliedAt datetime(6) NULL,
                        LastAppliedBy VARCHAR(64) NULL
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }
                // واحدٌ فقط مُفتَرَض: لا يمنعُه مفتاحٌ فريد (الفلترة جزئية)، فيطفئه
                // الخدمةُ حين تُشعل أخرى — وإلا جهلنا أيَّ قالبٍ سيُختار ضاغطةً.
                // لا جدولَ تشغيلٍ منفصل: كل دفعةٍ تُسجَّل في سجل التدقيق بما نُفِّذ
                // وما فشل، فهي أثرُ منفعٌ واحدٌ لا قاعدةُ بياناتٍ ثانية.

                // ===== نقطة الاستقبال: صحنٌ بعنوانٍ أو علبةٌ في نقطة توزيع =====
                // الكيان جديدٌ تماماً وقاعدةٌ قائمة لا تعرفه، وEnsureCreated يغضّ الطرف
                // عن قاعدةٍ موجودة. بلا هذه الكتلة يملأ النموذجُ الحقلَ ولا يُحفظ شيء.
                if (!TableExists("DistributionPoints"))
                {
                    Exec(@"CREATE TABLE DistributionPoints (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(150) NOT NULL,
                        TowerSiteId INT NULL,
                        Region VARCHAR(80) NULL,
                        BoxCount INT NOT NULL DEFAULT 0,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UNIQUE KEY IX_DistributionPoints_Name (Name),
                        KEY IX_DistributionPoints_TowerSiteId (TowerSiteId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }
                // المفتاح يُضاف وحده: البرج قد لا يكون جدولاً بعد على قاعدةٍ قديمة،
                // وALTER فاشلٌ كان يُلغي ربطَ النقطة بالأبراج كلها بلا أثرٍ يُقرأ.
                if (TableExists("DistributionPoints") && TableExists("TowerSites")
                    && !HasForeignKeyTo("DistributionPoints", "TowerSiteId", "TowerSites"))
                {
                    Exec("ALTER TABLE DistributionPoints ADD CONSTRAINT `FK_DistributionPoints_TowerSites` FOREIGN KEY (TowerSiteId) REFERENCES TowerSites (Id) ON DELETE SET NULL");
                }

                if (TableExists("Clients"))
                {
                    if (!ColumnExists("Clients", "ReceiveType"))
                        Exec("ALTER TABLE Clients ADD COLUMN ReceiveType VARCHAR(10) NULL");
                    if (!ColumnExists("Clients", "DishIp"))
                        Exec("ALTER TABLE Clients ADD COLUMN DishIp VARCHAR(45) NULL");
                    if (!ColumnExists("Clients", "DistributionPointId"))
                        Exec("ALTER TABLE Clients ADD COLUMN DistributionPointId INT NULL");
                    if (!ColumnExists("Clients", "BoxNumber"))
                        Exec("ALTER TABLE Clients ADD COLUMN BoxNumber VARCHAR(30) NULL");

                    // تقريرُ «من يخدم هذه النقطة» يسأل بها وحدها، وبقاؤها بلا فهرس
                    // تعني مسحَ دفتر المشتركين كاملًا عند كل فتح شاشة.
                    CreateIndex("Clients", "IX_Clients_DistributionPointId", "(DistributionPointId)");
                    CreateIndex("Clients", "IX_Clients_ReceiveType", "(ReceiveType(10))");

                    if (ColumnExists("Clients", "DistributionPointId") && TableExists("DistributionPoints")
                        && !HasForeignKeyTo("Clients", "DistributionPointId", "DistributionPoints"))
                    {
                        Exec("ALTER TABLE Clients ADD CONSTRAINT `FK_Clients_DistributionPoints` FOREIGN KEY (DistributionPointId) REFERENCES DistributionPoints (Id) ON DELETE SET NULL");
                    }
                }

                // ===== أجهزة الراديو: مرسلٌ ومستقبلٌ يُتحكَّم بهما من داخل البرنامج =====
                // جدولان جديدان تماماً: الجردُ القديم يصف العتاد ولا يعرف كيف
                // يدخل إليه. كلمة المرور VARCHAR(500) لأن dp:v1: يضاعف النص، وفهرسُ
                // (Status,Vendor) لأن الشاشة تُفلتر «ما هو ميتٌ وما مشغّله قالب».
                if (!TableExists("RadioCommandTemplates"))
                {
                    Exec(@"CREATE TABLE RadioCommandTemplates (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(120) NOT NULL,
                        Description VARCHAR(400) NULL,
                        LoginPath VARCHAR(300) NULL,
                        LoginBody LONGTEXT NULL,
                        ReadPath VARCHAR(300) NULL,
                        WriteVerb VARCHAR(16) NOT NULL DEFAULT 'POST',
                        WritePath VARCHAR(300) NULL,
                        WriteBody LONGTEXT NULL,
                        EnablePath VARCHAR(300) NULL,
                        DisablePath VARCHAR(300) NULL,
                        FieldMap LONGTEXT NULL,
                        IsActive TINYINT(1) NOT NULL DEFAULT 1,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        UNIQUE KEY IX_RadioCommandTemplates_Name (Name)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // هيكلان جاهزان للتحرير بدل جدولٍ فارغٍ يُفتح أول مرة. المساراتُ
                // كلها NULL عن قصد: لم يُتحقَّق قطّ عنوانٌ على علبةٍ حقيقية، والكذبُ
                // بعنوانٍ يجعل الشاشة تقول «نجح» وهي لم تقرأ شيئاً. التقني يملؤها
                // من وثائق الجهاز، وتحذيرُ القالب على الشاشة يُريه الناقص — ولا
                // تُزرع مرةً ثانية إن حُذفت، فربما حُذفت عن معرفة.
                if (TableExists("RadioCommandTemplates"))
                {
                    // عبارةٌ واحدة لا عبارتان: الحارسُ «الجدولُ فارغ»، ولو فُصلت
                    // العباراتُ لأبتِ الأولى الجدولَ مملوءاً قبل أن يراها الثاني.
                    Exec(@"INSERT INTO RadioCommandTemplates
                        (Name, Description, LoginBody, WriteVerb, WriteBody, IsActive, CreatedAt)
                        SELECT s.Name, s.Description, s.LoginBody, 'POST', s.WriteBody, 1, NOW()
                        FROM (
                            SELECT 'قالب JSON عام' AS Name,
                                   'هيكلٌ للتحرير: عبّئ المسارات من وثائق العلبة. المتغيّرات بلفظها: ${frequency} ${width} ${power} ${ssid} ${enabled}' AS Description,
                                   '{""username"":""${user}"",""password"":""${pass}""}' AS LoginBody,
                                   '{""freq"":${frequency},""bw"":${width},""txp"":${power},""name"":""${ssid}"",""enable"":${enabled}}' AS WriteBody
                            UNION ALL
                            SELECT 'قالب نموذج HTML',
                                   'للعلبٍ التي تأخذ form-urlencoded لا JSON: المساراتُ فارغةٌ حتى تُقرأ من دليل الجهاز.',
                                   'username=${user}&password=${pass}',
                                   'freq=${frequency}&bw=${width}&txp=${power}&ssid=${ssid}&radio=${enabled}'
                        ) AS s
                        WHERE (SELECT COUNT(*) FROM (SELECT Id FROM RadioCommandTemplates) AS any_row) = 0");
                }

                if (!TableExists("RadioDevices"))
                {
                    Exec(@"CREATE TABLE RadioDevices (
                        Id INT AUTO_INCREMENT PRIMARY KEY,
                        Name VARCHAR(120) NOT NULL,
                        Vendor VARCHAR(24) NOT NULL,
                        Role VARCHAR(16) NOT NULL DEFAULT 'Transmitter',
                        Kind VARCHAR(16) NOT NULL DEFAULT 'PtP',
                        Model VARCHAR(96) NULL,
                        SerialNumber VARCHAR(64) NULL,
                        MacAddress VARCHAR(23) NULL,
                        ManagementIp VARCHAR(64) NOT NULL,
                        Port INT NOT NULL DEFAULT 443,
                        UseTls TINYINT(1) NOT NULL DEFAULT 0,
                        Username VARCHAR(64) NULL,
                        Password VARCHAR(500) NULL,
                        RadioName VARCHAR(32) NULL,
                        TemplateId INT NULL,
                        TowerSiteId INT NULL,
                        ClientId INT NULL,
                        ParentDeviceId INT NULL,
                        Lifecycle VARCHAR(16) NOT NULL DEFAULT 'Approved',
                        DiscoverySource VARCHAR(32) NULL,
                        DiscoveredAt datetime(6) NULL,
                        ApprovedAt datetime(6) NULL,
                        ApprovedByUserId INT NULL,
                        Status VARCHAR(16) NOT NULL DEFAULT 'Unknown',
                        LastSeenAt datetime(6) NULL,
                        LastError VARCHAR(300) NULL,
                        RadioEnabled TINYINT(1) NULL,
                        RadioRunning TINYINT(1) NULL,
                        FrequencyMHz INT NULL,
                        ChannelWidthMHz INT NULL,
                        TxPowerDbm INT NULL,
                        Ssid VARCHAR(96) NULL,
                        Mode VARCHAR(32) NULL,
                        Polarity VARCHAR(16) NULL,
                        GuardInterval VARCHAR(16) NULL,
                        Firmware VARCHAR(64) NULL,
                        Dialect VARCHAR(16) NULL,
                        ReportedCountry VARCHAR(16) NULL,
                        ReportedBand VARCHAR(24) NULL,
                        SignalDbm DOUBLE NULL,
                        TxMbps DOUBLE NULL,
                        RxMbps DOUBLE NULL,
                        ConnectedClients INT NULL,
                        NoiseDbm DOUBLE NULL,
                        SnrDb DOUBLE NULL,
                        UptimeSeconds BIGINT NULL,
                        CpuLoadPercent DOUBLE NULL,
                        MemoryUsedPercent DOUBLE NULL,
                        TrafficInBytes BIGINT NULL,
                        TrafficOutBytes BIGINT NULL,
                        ConfigReadAt datetime(6) NULL,
                        Notes VARCHAR(300) NULL,
                        CreatedAt datetime(6) NOT NULL,
                        UpdatedAt datetime(6) NULL,
                        KEY IX_RadioDevices_ManagementIp (ManagementIp),
                        KEY IX_RadioDevices_Status_Vendor (Status, Vendor),
                        KEY IX_RadioDevices_TowerSiteId (TowerSiteId)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4");
                }

                // المفاتيح تُضاف واحدةً واحدة: جدولُ البرج أو المشترك قد يسبق أو يتأخر
                // على قاعدةٍ حيّة، والإسقاطُ الصامت للربط أسوأ من بقائه معلّقاً.
                if (TableExists("RadioDevices") && TableExists("TowerSites")
                    && !HasForeignKeyTo("RadioDevices", "TowerSiteId", "TowerSites"))
                {
                    Exec("ALTER TABLE RadioDevices ADD CONSTRAINT `FK_RadioDevices_TowerSites` FOREIGN KEY (TowerSiteId) REFERENCES TowerSites (Id) ON DELETE SET NULL");
                }
                if (TableExists("RadioDevices") && TableExists("Clients")
                    && !HasForeignKeyTo("RadioDevices", "ClientId", "Clients"))
                {
                    Exec("ALTER TABLE RadioDevices ADD CONSTRAINT `FK_RadioDevices_Clients` FOREIGN KEY (ClientId) REFERENCES Clients (Id) ON DELETE SET NULL");
                }
                if (TableExists("RadioDevices") && TableExists("RadioCommandTemplates")
                    && !HasForeignKeyTo("RadioDevices", "TemplateId", "RadioCommandTemplates"))
                {
                    Exec("ALTER TABLE RadioDevices ADD CONSTRAINT `FK_RadioDevices_RadioCommandTemplates` FOREIGN KEY (TemplateId) REFERENCES RadioCommandTemplates (Id) ON DELETE RESTRICT");
                }

                // ===== المرحلة الأولى للبنية اللاسلكية: ربط الأجهزة ووصلات PTP =====
                // إضافاتٌ فقط: لا حذف ولا إعادة تسمية، وكلُّ عمودٍ يُضاف مرةً واحدةً بحارس
                // وجودهِ، والقيمُ التاريخيةُ لا تُمسُّ (نمطُ الحياة يرث Approved للصفوف القائمة).
                if (TableExists("RadioDevices"))
                {
                    if (!ColumnExists("RadioDevices", "ParentDeviceId"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN ParentDeviceId INT NULL");
                    if (!ColumnExists("RadioDevices", "Lifecycle"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN Lifecycle VARCHAR(16) NOT NULL DEFAULT 'Approved'");
                    if (!ColumnExists("RadioDevices", "DiscoverySource"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN DiscoverySource VARCHAR(32) NULL");
                    if (!ColumnExists("RadioDevices", "DiscoveredAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN DiscoveredAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "ApprovedAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN ApprovedAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "ApprovedByUserId"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN ApprovedByUserId INT NULL");
                    if (!ColumnExists("RadioDevices", "NoiseDbm"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN NoiseDbm DOUBLE NULL");
                    if (!ColumnExists("RadioDevices", "SnrDb"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN SnrDb DOUBLE NULL");
                    if (!ColumnExists("RadioDevices", "UptimeSeconds"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN UptimeSeconds BIGINT NULL");
                    if (!ColumnExists("RadioDevices", "CpuLoadPercent"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN CpuLoadPercent DOUBLE NULL");
                    if (!ColumnExists("RadioDevices", "MemoryUsedPercent"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN MemoryUsedPercent DOUBLE NULL");
                    if (!ColumnExists("RadioDevices", "TrafficInBytes"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN TrafficInBytes BIGINT NULL");
                    if (!ColumnExists("RadioDevices", "TrafficOutBytes"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN TrafficOutBytes BIGINT NULL");
                    CreateIndex("RadioDevices", "IX_RadioDevices_ParentDeviceId", "(ParentDeviceId)");
                    CreateIndex("RadioDevices", "IX_RadioDevices_Lifecycle_Role", "(Lifecycle, Role)");
                    if (!HasForeignKeyTo("RadioDevices", "ParentDeviceId", "RadioDevices"))
                        Exec("ALTER TABLE `RadioDevices` ADD CONSTRAINT `FK_RadioDevices_ParentDevice` FOREIGN KEY (ParentDeviceId) REFERENCES RadioDevices (Id) ON DELETE SET NULL");
                }

                if (TableExists("PtpLinks"))
                {
                    if (!ColumnExists("PtpLinks", "FromDeviceId"))
                        Exec("ALTER TABLE PtpLinks ADD COLUMN FromDeviceId INT NULL");
                    if (!ColumnExists("PtpLinks", "ToDeviceId"))
                        Exec("ALTER TABLE PtpLinks ADD COLUMN ToDeviceId INT NULL");
                    CreateIndex("PtpLinks", "IX_PtpLinks_FromDeviceId", "(FromDeviceId)");
                    CreateIndex("PtpLinks", "IX_PtpLinks_ToDeviceId", "(ToDeviceId)");
                    if (TableExists("RadioDevices") && !HasForeignKeyTo("PtpLinks", "FromDeviceId", "RadioDevices"))
                        Exec("ALTER TABLE `PtpLinks` ADD CONSTRAINT `FK_PtpLinks_FromDevice` FOREIGN KEY (FromDeviceId) REFERENCES RadioDevices (Id) ON DELETE SET NULL");
                    if (TableExists("RadioDevices") && !HasForeignKeyTo("PtpLinks", "ToDeviceId", "RadioDevices"))
                        Exec("ALTER TABLE `PtpLinks` ADD CONSTRAINT `FK_PtpLinks_ToDevice` FOREIGN KEY (ToDeviceId) REFERENCES RadioDevices (Id) ON DELETE SET NULL");
                }

                // ===== المرحلة الثانية للبنية اللاسلكية: تاريخُ القياساتِ والتنبيهاتِ والقدرات =====
                // الأعمدةُ والأطوالُ في الجداولِ الأربعةِ من النموذجِ (AppDbContext) يبنيها الفرقُ
                // حين يفتقدُ جدولاً؛ واليدُ هنا ما لا يراهُ الفرقُ على جدولٍ قائم: أعمدةُ البطاقةِ
                // الجديدة، وقيودٌ لا يضمنُ ترتيبُ بنائِها، وبذرٌ لمرةٍ واحدة. لا حذفَ ولا تعديلَ
                // نوعٍ ولا لمسَ لصفٍّ قديم — إضافةٌ صرفةٌ تُعيدُ نفّذَ نفسَها بلا أثر.
                if (TableExists("RadioDevices"))
                {
                    if (!ColumnExists("RadioDevices", "TelemetryReadAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN TelemetryReadAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "FirmwareSeenAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN FirmwareSeenAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "FirmwareBaseline"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN FirmwareBaseline VARCHAR(64) NULL");
                    if (!ColumnExists("RadioDevices", "FirmwareChangedAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN FirmwareChangedAt datetime(6) NULL");
                    // «مُفعَّلة» و«عاملة» ليسا واحداً: الأولى نيةٌ في الإعدادِ يسألُ عنها كلُّ
                    // مشغّل، والثانية جوابُ علبةِ MikroTik وحدَها كانت تضيعُ مع الجولة. الصفوفُ
                    // القائمةُ ترثُ فراغاً يعني «لم تُجِب» لا «الواجهةُ راقدة».
                    if (!ColumnExists("RadioDevices", "RadioRunning"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN RadioRunning TINYINT(1) NULL");
                    // جوابٌ كان يضيعُ مع كلِّ قراءة: اللهجةُ التي نجحت، وبلدُ التنظيمِ كما
                    // تسمّيهِ العلبة، والنطاقُ باسمِهِ عندها. كلُّها أوصافُ علبةٍ لا عدٌّ،
                    // والصفوفُ القائمةُ ترثُ فراغاً يعني «لم تُجِب بعد» لا «لا تحملُ نطاقاً».
                    if (!ColumnExists("RadioDevices", "Dialect"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN Dialect VARCHAR(16) NULL");
                    if (!ColumnExists("RadioDevices", "ReportedCountry"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN ReportedCountry VARCHAR(16) NULL");
                    if (!ColumnExists("RadioDevices", "ReportedBand"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN ReportedBand VARCHAR(24) NULL");
                    if (!ColumnExists("RadioDevices", "LastUpAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN LastUpAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "LastDownAt"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN LastDownAt datetime(6) NULL");
                    if (!ColumnExists("RadioDevices", "Availability30d"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN Availability30d DOUBLE NULL");
                    if (!ColumnExists("RadioDevices", "Outages30d"))
                        Exec("ALTER TABLE RadioDevices ADD COLUMN Outages30d INT NULL");

                    // الفهرسُ بعدَ العمودِ لا قبلَهُ: عبارةُ الفرقِ السابقةَ على قاعدةٍ قديمةٍ
                    // قد سقطت بعمودٍ مجهول، والكتلةُ اليدويةُ هي الضامنُ لا المحاولةُ الأولى.
                    CreateIndex("RadioDevices", "IX_RadioDevices_TelemetryReadAt", "(TelemetryReadAt)");
                    CreateIndex("RadioDevices", "IX_RadioDevices_Firmware", $"({Indexed("RadioDevices", "Firmware", 64)})");
                }

                // الجداولُ الأربعةُ من النموذج: تُترَكُ الأسماءُ كما كتبَها النموذجُ، ولا تُبنى
                // هنا بنصٍّ ثانٍ — مصدرُ الحقيقةِ واحدٌ للأعمدةِ والأطوال، واليدُ تُتمُّ ما نقص.
                if (TableExists("RadioMetricSamples"))
                {
                    if (!IndexExists("RadioMetricSamples", "UX_RadioMetricSamples_Device_SampledAt"))
                        Exec($"CREATE UNIQUE INDEX `UX_RadioMetricSamples_Device_SampledAt` ON RadioMetricSamples "
                            + $"({Indexed("RadioMetricSamples", "DeviceId")}, {Indexed("RadioMetricSamples", "SampledAt")})");
                    CreateIndex("RadioMetricSamples", "IX_RadioMetricSamples_SampledAt", "(SampledAt)");
                    if (!HasForeignKeyTo("RadioMetricSamples", "DeviceId", "RadioDevices"))
                        Exec("ALTER TABLE `RadioMetricSamples` ADD CONSTRAINT `FK_RadioMetricSamples_RadioDevices` FOREIGN KEY (DeviceId) REFERENCES RadioDevices (Id) ON DELETE CASCADE");
                }

                if (TableExists("RadioAlerts"))
                {
                    // الفهرسُ الفريدُ على الحيِّ وحدَه: الفارغُ يتكرّرُ في MySQL بلا حدّ،
                    // فتبقى المغلقةُ مكدَّسةً ولا يُفتح توأمٌ حيٌّ لجهازٍ بقاعدةٍ واحدة.
                    if (!IndexExists("RadioAlerts", "UX_RadioAlerts_ActiveKey"))
                        Exec($"CREATE UNIQUE INDEX `UX_RadioAlerts_ActiveKey` ON RadioAlerts ({Indexed("RadioAlerts", "ActiveKey")})");
                    CreateIndex("RadioAlerts", "IX_RadioAlerts_Device_Status", "(DeviceId, Status)");
                    CreateIndex("RadioAlerts", "IX_RadioAlerts_Status_StartedAt", "(Status, StartedAt)");
                    CreateIndex("RadioAlerts", "IX_RadioAlerts_RuleId", "(RuleId)");
                    if (!HasForeignKeyTo("RadioAlerts", "DeviceId", "RadioDevices"))
                        Exec("ALTER TABLE `RadioAlerts` ADD CONSTRAINT `FK_RadioAlerts_RadioDevices` FOREIGN KEY (DeviceId) REFERENCES RadioDevices (Id) ON DELETE CASCADE");
                    if (TableExists("RadioAlertRules") && !HasForeignKeyTo("RadioAlerts", "RuleId", "RadioAlertRules"))
                        Exec("ALTER TABLE `RadioAlerts` ADD CONSTRAINT `FK_RadioAlerts_RadioAlertRules` FOREIGN KEY (RuleId) REFERENCES RadioAlertRules (Id) ON DELETE SET NULL");
                }

                if (TableExists("RadioAlertRules"))
                {
                    CreateIndex("RadioAlertRules", "IX_RadioAlertRules_Enabled_Metric", "(Enabled, Metric)");
                    if (!IndexExists("RadioAlertRules", "IX_RadioAlertRules_Name"))
                        Exec($"CREATE UNIQUE INDEX `IX_RadioAlertRules_Name` ON RadioAlertRules ({Indexed("RadioAlertRules", "Name")})");

                    // ثلاثَ عشرةَ قاعدةً جاهزةً ببذرٍ لمرةٍ واحدة: الحارسُ اسمُ القاعدةِ لا عدُّ
                    // الصفوف، فإضافةُ المشغّلِ قاعدةً بعدَها يجبُ ألّا تُسكِتَ البذرَ بعدَ إقلاعٍ
                    // ثانٍ. العتباتُ من شبكةٍ تعمل لا من كتاب: إشارةٌ تحت الخامسةِ والسبعين تُنهي
                    // وصلةً، وضجيجٌ فوق الخامسةِ والستّين يأكُلُ الهامش، والفرقُ بين الجرسِ
                    // والصراخِ هو عددُ العيناتِ المتتالية.
                    Exec(@"INSERT INTO RadioAlertRules
                        (Name, Metric, Operator, Threshold, ConsecutiveSamples, Severity, VendorScope, KindScope, Enabled, Description, IsSystem, CreatedAt)
                        SELECT s.Name, s.Metric, s.Operator, s.Threshold, s.ConsecutiveSamples, s.Severity, NULL, s.KindScope, 1, s.Description, 1, NOW()
                        FROM (
                            SELECT 'إشارةٌ ضعيفة' AS Name, 'signal' AS Metric, '<' AS Operator, -75.0 AS Threshold, 3 AS ConsecutiveSamples,
                                   'warning' AS Severity, CAST(NULL AS CHAR(32)) AS KindScope, 'إشارةٌ تحت خمسٍ وسبعين ديسيبل في ثلاثِ عيناتٍ متتالية: هامشُ الوصلة آكلٌ قبل أن تسقط.' AS Description
                            UNION ALL SELECT 'ضجيجٌ مرتفع', 'noise', '>', -65.0, 3, 'warning', NULL,
                                   'أرضيةُ ضجيجٍ فوق خمسٍ وستّين تلتهم الهامشَ مهما حسُنت الإشارة — غالبُه جارٌ على نفس القناة.'
                            UNION ALL SELECT 'نسبةُ إشارةٍ منخفضة', 'snr', '<', 10.0, 3, 'warning', NULL,
                                   'عشرةُ ديسيبل حدُّ التعديلِ الأعلى عملاً: تحتَه تسقطُ الرقاقةُ إلى بطيءٍ أو إلى الصمت.'
                            UNION ALL SELECT 'معالجٌ مُحمَّل', 'cpu', '>', 85.0, 4, 'info', NULL,
                                   'أربعُ عيناتٍ فوق خمسٍ وثمانين بالمئة: العلبةُ تديرُ ما لا تُطيق، والأرقامُ التي تجيبُ بها متأخرة.'
                            UNION ALL SELECT 'ذاكرةٌ على وشك النفاد', 'memory', '>', 90.0, 4, 'warning', NULL,
                                   'تسعون بالمئة أربعَ مراتٍ متتالياتٍ تقدمةُ إعادةِ تشغيلٍ لا قراءةٌ ثقيلة.'
                            UNION ALL SELECT 'انقطاعُ استجابة', 'unreachable', '>', 1.0, 2, 'critical', NULL,
                                   'سؤالانِ متتاليانِ بلا جواب: القناةُ ميّتةٌ أو النفقُ مقطوع، ولا يُنتظرُ ثالثٌ ليُعلنَ ذلك.'
                            UNION ALL SELECT 'توفّرٌ تحت الحد', 'availability', '<', 95.0, 1, 'warning', NULL,
                                   'نسبةُ التوفّرِ على ثلاثين يوماً تحت خمسٍ وتسعين: رقمُ الأسطولِ الذي يُسألُ عنه قبلَ المنحنى.'
                            UNION ALL SELECT 'صمتٌ على الوصلة', 'tx', '<', 0.5, 6, 'info', NULL,
                                   'ستُّ عيناتٍ تحت نصفِ ميغابتٍ في الاتجاهِ الصاعدِ والعلبةُ تُجيب: الوصلةُ قائمةٌ لا تحملُ حملاً — قناةٌ أُغلقت أو مسارٌ تحوّل.'
                            UNION ALL SELECT 'انخفاضُ الاستقبال', 'rx', '<', 0.5, 6, 'info', NULL,
                                   'الصاعدُ يعمل والهابطُ صامتٌ ستَّ مرات: طرفٌ واحدٌ يُرسِل، وغالبُه قدرةُ إرسالِ الطرفِ الآخر لا الكابل.'
                            UNION ALL SELECT 'لا مشتركين على نقطةِ وصول', 'clients', '<', 1.0, 6, 'info', 'AP',
                                   'ستُّ عيناتٍ بلا جهازٍ موصولٍ ونقطةُ الوصولِ تُجيب: اسمُ الشبكةِ مغلقٌ أو القدرةُ لم تُقرأ — لا يعني ذلك أنَّ البرجَ فارغ.'
                            UNION ALL SELECT 'إقلاعٌ حديثٌ للعلبة', 'uptime', '<', 900.0, 1, 'warning', NULL,
                                   'عمرُ التشغيلِ تحت خمسَ عشرةَ دقيقةً عندَ قراءةٍ ناجحة: العلبةُ أعادت تشغيلَها للتوّ — انقطاعٌ قصيرٌ يُحسبُ على الوصلة لا على الإشارة.'
                            UNION ALL SELECT 'استجابةٌ بطيئةٌ للقراءة', 'latency', '>', 1500.0, 4, 'info', NULL,
                                   'أربعُ قراءاتٍ تجاوزت الثانيةَ والنصف: العلبةُ تجيبُ متأخرةً، وهو أولُ دليلٍ على معالجٍ مشغولٍ أو مسارٍ مزدحم.'
                            UNION ALL SELECT 'نسخةٌ خارجَ المرجع', 'firmware', '>', 0.0, 1, 'warning', NULL,
                                   'ما تجيبُ به العلبةُ لا يطابقُ المرجعَ الموصوفَ لها: انحرافٌ في الأسطولِ يُرى قبلَ أن يُرى على المنحنى.'
                        ) AS s
                        WHERE NOT EXISTS (SELECT 1 FROM RadioAlertRules r WHERE r.Name = s.Name)");
                }

                if (TableExists("RadioFirmwareCapabilities"))
                {
                    if (!IndexExists("RadioFirmwareCapabilities", "UX_RadioFirmwareCapabilities_Profile"))
                        Exec($"CREATE UNIQUE INDEX `UX_RadioFirmwareCapabilities_Profile` ON RadioFirmwareCapabilities "
                            + $"({Indexed("RadioFirmwareCapabilities", "Vendor", 64)}, {Indexed("RadioFirmwareCapabilities", "Model", 64)}, "
                            + $"{Indexed("RadioFirmwareCapabilities", "FirmwareVersion", 64)})");
                    // لا بذرَ هنا: قدرةٌ لم تُسألْ عنها علبةٌ ولم تُثبِتْها وثيقةٌ تدخلُ الشاشةَ
                    // مُدَّعِية. الصفوفُ تأتي من المراقبةِ أو من قرارِ المشغّل، والجدولُ الفارغُ
                    // يعني «لم نثبت شيئاً» وهو الجوابُ الصدوقُ عند الإقلاعِ الأول.
                }

                // ===== فهارس المسارات المالية =====
                // كل تقرير شهرٍ وكل كشوف صندوقٍ يفلتر بالتاريخ وحده، وبلا فهرس يقرأ
                // MySQL الجداول كاملة. البناء على قاعدةٍ حيّة يقفل الجدول لحظةً وقد
                // يطول، فالمفتاح مُطفأ افتراضاً ويُدار صراحةً بعد إثباته على قاعدة رميّة.
                if (IsTrueConfig("Perf:MoneyIndexesEnabled"))
                {
                    CreateIndex("SalesInvoices", "IX_SalesInvoices_Date", $"({Indexed("SalesInvoices", "Date")})");
                    CreateIndex("PurchaseInvoices", "IX_PurchaseInvoices_Date", $"({Indexed("PurchaseInvoices", "Date")})");
                    CreateIndex("Expenses", "IX_Expenses_Date", $"({Indexed("Expenses", "Date")})");
                    CreateIndex("Sales", "IX_Sales_Date", $"({Indexed("Sales", "Date")})");
                    CreateIndex("Payments", "IX_Payments_Date_Status", $"({Indexed("Payments", "Date")}, {Indexed("Payments", "Status", 32)})");
                    CreateIndex("CashBoxTransactions", "IX_CashBoxTransactions_ReferenceType_ReferenceId",
                        $"({Indexed("CashBoxTransactions", "ReferenceType", 64)}, {Indexed("CashBoxTransactions", "ReferenceId")})");
                }

                // دفعةٌ واحدة للفاتورةِ الواحدة: بلا الفهرسِ الفريد يمرُّ طلبان متزامنان
                // للتحصيلِ على فاتورةٍ واحدة (نقرةٌ مزدوجةٌ على جوالٍ بطيء) فيسجّلان
                // دفعتين ويُغلقانها معاً. NULL يتكرر بلا حدٍّ في فهرس MySQL الفريد،
                // فمسارُ «الدفعُ بلا فاتورة» لا يُقصى. قبل الإبدال تُفحَص التكرارات:
                // إن وُجدت يُسجَّل العطل ويبقى الفهرسُ القديم — لا يقف الإقلاع على دفتر.
                // الترتيبُ إنشاءٌ ثم حذفٌ لا العكس: مفتاحٌ أجنبيٌّ على InvoiceId
                // (FK_Payments_Invoices_InvoiceId) يتطلّبُ فهرساً، فحذفُ القديم أولاً
                // يُرفَض بـ «needed in a foreign key constraint» ويُسجَّلُ عطلٌ كلَّ
                // إقلاعٍ. بعدَ وجودِ الفريدِ صارَ القديمُ زائداً، وحذفُهُ مسموحٌ.
                if (TableExists("Payments") && !IndexExists("Payments", "UX_Payments_InvoiceId"))
                {
                    cmd.CommandText = @"SELECT COUNT(*) FROM (
                        SELECT InvoiceId FROM Payments WHERE InvoiceId IS NOT NULL
                        GROUP BY InvoiceId HAVING COUNT(*) > 1) AS dups";
                    cmd.Parameters.Clear();
                    var dupCount = Convert.ToInt32(cmd.ExecuteScalar());
                    if (dupCount == 0)
                    {
                        Exec($"CREATE UNIQUE INDEX UX_Payments_InvoiceId ON Payments ({Indexed("Payments", "InvoiceId")})");
                        if (IndexExists("Payments", "IX_Payments_InvoiceId"))
                            Exec("ALTER TABLE Payments DROP INDEX IX_Payments_InvoiceId");
                    }
                    else
                    {
                        Fail("CREATE UNIQUE INDEX UX_Payments_InvoiceId skipped",
                            new InvalidOperationException(
                                $"{dupCount} فاتورةٌ لها أكثرُ من دفعةٍ في Payments — الفهرسُ الفريدُ مؤجَّلٌ حتى تُصحَّحَ الدفاتر"));
                    }
                }

                // بقاياُ قاعدةٍ رُمِّمتْ بحذفٍ سبقَ إنشاءً: الفهرسُ الفريدُ قائمٌ والقديمُ
                // لا يزالُ على العمودِ نفسِهِ — فهرسٌ زائدٌ يُعادُ ترتيبُهُ مع كلِّ دفعةٍ
                // تُكتَبُ، وحذفُهُ الآنَ مسموحٌ لأنَّ الفريدَ يسدُّ حاجةَ المفتاحِ الأجنبيّ.
                if (TableExists("Payments") && IndexExists("Payments", "UX_Payments_InvoiceId")
                    && IndexExists("Payments", "IX_Payments_InvoiceId"))
                {
                    Exec("ALTER TABLE Payments DROP INDEX IX_Payments_InvoiceId");
                }

                // رقمُ الفاتورةِ يُقرأُ ويُطبعُ ويُتحصَّلُ به: تكرارُهُ يجعلُ دفعةً واحدةً
                // تُنسَبُ لفاتورتينِ في التقريرِ نفسِه. NextNumberُ يحرسُ نفسَهُ بالقراءةِ
                // قبلَ الكتابةِ لا بالمخزنِ، فسطرانِ متزامنانِ يحملانِ الرقمَ نفسَه. العدُّ
                // أولاً كما في UX_Payments_InvoiceId، والفراغُ («») يُعَدُّ تكراراً لأنَّ
                // MySQL يستثني NULLَ وحدَهُ من الفهرسِ الفريدِ — فلا يُبنى فهرسٌ على دفترٍ
                // فيه رقمٌ فارغٌ مرتينِ، بل يُسجَّلُ العطلُ ويُصحَّحُ يدويّاً. القاعدةُ التي
                // ورثت أرقاماً مكرَّرةً تبقى بلا فهرسٍ ولا يقفُ الإقلاعُ على دفترٍ.
                // والعمودُ في القاعدةِ القديمةِ longtext لا varchar، فيرفضُ MySQL مفتاحاً
                // عليهِ بلا طولٍ (الخطأُ 1170): العبارةُ تُسجَّلُ في قائمةِ الإخفاقِ والفهرسُ
                // لا يُبنى — وهذا عينُهُ ما احتَرَسَهُ «CreateIndex» من قبلُ. الطولُ مُشترَكٌ
                // بين العدِّ والبناءِ لا مفروضٌ فيهما، لأنَّ الفهرسَ المبدوءَ بقطعةٍ يفرِّقُ
                // على القطعةِ: لو عادَ العدُّ إلى القيمةِ كلِّها لمرَّ رقمٌ يشاركُ غيرَهُ
                // بادئتَهُ ثمَّ ردَّ CREATE بالخطأِ 1062 لا بالرسالةِ العربيةِ.
                if (TableExists("Invoices") && !IndexExists("Invoices", "UX_Invoices_InvoiceNumber"))
                {
                    const int invoiceKeyPrefix = 64;
                    var numberKey = IsLongText("Invoices", "InvoiceNumber")
                        ? $"LEFT(InvoiceNumber, {invoiceKeyPrefix})"
                        : "InvoiceNumber";
                    cmd.CommandText = $@"SELECT COUNT(*) FROM (
                        SELECT {numberKey} AS k FROM Invoices WHERE InvoiceNumber IS NOT NULL
                        GROUP BY k HAVING COUNT(*) > 1) AS dups";
                    cmd.Parameters.Clear();
                    var invoiceNumberDups = Convert.ToInt32(cmd.ExecuteScalar());
                    if (invoiceNumberDups == 0)
                    {
                        Exec($"CREATE UNIQUE INDEX UX_Invoices_InvoiceNumber ON Invoices " +
                             $"({Indexed("Invoices", "InvoiceNumber", invoiceKeyPrefix)})");
                    }
                    else
                    {
                        Fail("CREATE UNIQUE INDEX UX_Invoices_InvoiceNumber skipped",
                            new InvalidOperationException(
                                $"{invoiceNumberDups} رقمُ فاتورةٍ مكرَّرٌ في Invoices — الفهرسُ الفريدُ مؤجَّلٌ حتى تُصحَّحَ الدفاتر"));
                    }
                }

                // ===== دقة أعمدة المال =====
                // EF يبني أي decimalٍ بلا طولٍ محددٍ على DECIMAL(65,30): تسعةٌ وعشرون بايتاً
                // للقيمة الواحدة، و«1200.0000000000000000000000000000» في كل CSV، ونصفُ سطرٍ
                // في فهرسٍ مركّب. الجداولُ التي أُنشئت بـ SQL يدويٍّ في هذا الملف (القيودُ
                // والصناديقُ والأصولُ) كلها DECIMAL(18,2) أصلاً، فالتوحيدُ إليها لا منها.
                // التضييقُ يعيد بناءَ الجدولِ كلِّه فقد، فهو مُطفأٌ افتراضياً كالفهارسِ فوقَه.
                if (IsTrueConfig("Perf:MoneyColumnsNormalized"))
                {
                    string ColumnType(string table, string column)
                    {
                        cmd.CommandText = @"SELECT COLUMN_TYPE FROM information_schema.columns
                            WHERE table_schema = DATABASE() AND table_name = @t AND column_name = @c";
                        cmd.Parameters.Clear();
                        var tp = cmd.CreateParameter(); tp.ParameterName = "t"; tp.Value = table; cmd.Parameters.Add(tp);
                        var cp = cmd.CreateParameter(); cp.ParameterName = "c"; cp.Value = column; cmd.Parameters.Add(cp);
                        return cmd.ExecuteScalar()?.ToString() ?? "";
                    }

                    var money = new[]
                    {
                        ("Invoices", "SubTotal"), ("Invoices", "Tax"), ("Invoices", "Discount"), ("Invoices", "Total"),
                        ("InvoiceItems", "Price"), ("Payments", "Amount"), ("Expenses", "Amount"),
                        ("Plans", "Price"), ("Subscriptions", "PaidAmount"),
                        ("BranchSettlements", "Amount"), ("BranchSettlements", "BalanceBefore"),
                        ("BranchSettlements", "BalanceAfter"), ("BranchSettlements", "CountedAmount"),
                        ("BranchSettlements", "ShortageAmount"), ("BranchSettlements", "SurplusAmount"),
                    };
                    foreach (var (table, column) in money)
                    {
                        if (!ColumnExists(table, column)) continue;
                        if (ColumnType(table, column).StartsWith("decimal(18,2", StringComparison.OrdinalIgnoreCase))
                            continue;

                        // حارسُ الاتّساعِ والدقّة: قيمةٌ واحدةٌ خارجَ الوعاءِ الجديدِ تكفي لأن
                        // يقطعَها MySQL صامتاً أثناء البناء، فيُترَكُ العمودُ كما هو ويُسمَعُ الخبر.
                        cmd.CommandText = $"SELECT COUNT(*) FROM `{table}` WHERE `{column}` IS NOT NULL" +
                            $" AND (ABS(`{column}`) >= 100000000000000 OR ROUND(`{column}`, 2) <> `{column}`)";
                        cmd.Parameters.Clear();
                        if (Convert.ToInt64(cmd.ExecuteScalar() ?? 0L) > 0)
                        {
                            Note($"{table}.{column}: قيمٌ خارج DECIMAL(18,2) — تُرِكَ العمودُ كما هو، نظّفها ثم أعد التشغيل");
                            continue;
                        }

                        Exec($"ALTER TABLE `{table}` MODIFY COLUMN `{column}` DECIMAL(18,2)" +
                             (IsNullable(table, column) ? " NULL" : " NOT NULL"));
                    }
                }

                // ===== حصةُ البياناتِ على الباقةِ وقراءاتُ الرقابةِ =====
                // «محدودةٌ بـ N GB ثمَّ قطعٌ»: العمودُ على الباقةِ لأنَّ السقفَ يُشتَرى
                // معها، والقياسُ على الاشتراكِ لأنَّ الدورةَ هي التي تتجدَّدُ لا السقفُ.
                // أعمدةٌ قابلةٌ للتعبئةِ: كلُّ ما وُجِدَ قبلَها غيرُ محدودٍ ولم يقطَعْهُ أحد.
                if (!ColumnExists("Plans", "QuotaGB"))
                    Exec("ALTER TABLE Plans ADD COLUMN QuotaGB INT NULL");

                if (TableExists("Subscriptions"))
                {
                    if (!ColumnExists("Subscriptions", "QuotaUsedBytes"))
                        Exec("ALTER TABLE Subscriptions ADD COLUMN QuotaUsedBytes BIGINT NULL");
                    if (!ColumnExists("Subscriptions", "QuotaCutAt"))
                        Exec("ALTER TABLE Subscriptions ADD COLUMN QuotaCutAt datetime(6) NULL");
                    if (!ColumnExists("Subscriptions", "QuotaCheckedAt"))
                        Exec("ALTER TABLE Subscriptions ADD COLUMN QuotaCheckedAt datetime(6) NULL");
                }

                // ===== أيامُ «تفعيل 24 ساعة» =====
                // عدّادٌ افتراضيُّ الصفرِ: كلُّ بطاقةٍ قائمةٍ لم تُمنَحْ شيئاً بعدُ، فلا
                // تاريخَ يُعادُ حسابُهُ لأحدٍ عند الترقية. اللقطةُ تحفظُ العدّادَ القديمَ
                // ليعيدَهُ التراجعُ ديناً كما كان، لا هديةً مبتورة.
                if (TableExists("Subscriptions") && !ColumnExists("Subscriptions", "TempDaysGranted"))
                    Exec("ALTER TABLE Subscriptions ADD COLUMN TempDaysGranted INT NOT NULL DEFAULT 0");
                if (TableExists("SubscriptionRenewals") && !ColumnExists("SubscriptionRenewals", "OldTempDaysGranted"))
                    Exec("ALTER TABLE SubscriptionRenewals ADD COLUMN OldTempDaysGranted INT NOT NULL DEFAULT 0");

                // ===== يدُ الموظّفِ على الفاتورةِ =====
                // «فواتيرُ الاشتراك» كانت دفترَ المركزِ كلّه، فيرى الموظّفُ فواتيرَ لم
                // يفعّلْها. الحصرُ بفاعلٍ لا بمركزٍ فقط: فاتورةٌ في مركزِهِ صنعَتْها يدُ
                // زميلِه. لا مفتاحَ أجنبيَّ على Users كسابقِهِ في SpeedBoosts — الموظفُ
                // قد يُحذفُ والسجلُّ الماليُّ يبقى. العمودُ إضافيٌّ فقط، فالقاعدةُ القائمةُ
                // لا تُبنى من جديد، والصفوفُ القديمةُ تبقى بلا صاحبٍ حتى يثبتَ الدليلُ.
                if (TableExists("Invoices") && !ColumnExists("Invoices", "CreatedByUserId"))
                    Exec("ALTER TABLE Invoices ADD COLUMN CreatedByUserId INT NULL");

                if (ColumnExists("Invoices", "CreatedByUserId"))
                {
                    CreateIndex("Invoices", "IX_Invoices_CreatedByUserId", "(CreatedByUserId)");

                    // الترحيلُ بالدليلِ لا بالتخمين: دفترُ التجديدِ هو السطرُ الوحيدُ الذي
                    // كان يحملُ اسمَ المنفّذِ (PerformedBy)، فالفاتورةُ المرتبطةُ به تُنسَبُ
                    // إلى صاحبِ ذلك الاسمِ بحرفيّتِهِ — اسمُ الموظفِ فريدٌ في الجدولِ،
                    // والمقارنةُ حسّاسةٌ للكبيرِ والصغيرِ كي لا يخلطَ «ammar» «Ammar».
                    // ما لا دليلَ عليهِ يبقى NULL: إخفاؤهُ عن الموظّفِ يتركُ قائمتَهُ
                    // فارغةً من تاريخِ مركزِهِ، فـ«لا صاحبَ لها» تُعرَضُ ولا تُحجَب.
                    if (TableExists("SubscriptionRenewals") && TableExists("Users"))
                        Exec(@"UPDATE Invoices i
                            JOIN SubscriptionRenewals r ON r.InvoiceId = i.Id
                            JOIN Users u ON CAST(u.Username AS BINARY) = CAST(r.PerformedBy AS BINARY)
                            SET i.CreatedByUserId = u.Id
                            WHERE i.CreatedByUserId IS NULL
                              AND r.InvoiceId IS NOT NULL
                              AND r.PerformedBy IS NOT NULL
                              AND r.PerformedBy <> ''");
                }

                // ===== يدُ الموظّفِ على الاشتراكِ والدفعةِ (#15) =====
                // «فاعلٌ لكلِّ سجلٍّ ماليٍّ» كانَ عقدَ الفواتيرِ وحدَها، فالدفعاتُ
                // والاشتراكاتُ تُقرَأُ على دفترِ المركزِ كلِّهِ: موظفٌ بلا صلاحيةِ «الكلِّ»
                // يرى مالَ زميلِهِ ولا يميّزُ يدَهُ، واللوحةُ لا تجيبُ عن «مَن فعَّلَ؟».
                // العمودانِ nullable بلا تعبئةٍ: لا دليلَ على يدٍ سبقتْهما، والفراغُ
                // يُعرَضُ ولا يُحجَبُ. ولا مفتاحَ أجنبيَّ على Users كسابقِهِ أعلاه —
                // الموظفُ قد يُحذفُ والسجلُّ الماليُّ يبقى.
                if (TableExists("Subscriptions") && !ColumnExists("Subscriptions", "ActivatedByUserId"))
                    Exec("ALTER TABLE Subscriptions ADD COLUMN ActivatedByUserId INT NULL");
                if (TableExists("Payments") && !ColumnExists("Payments", "CreatedByUserId"))
                    Exec("ALTER TABLE Payments ADD COLUMN CreatedByUserId INT NULL");

                if (ColumnExists("Subscriptions", "ActivatedByUserId"))
                    CreateIndex("Subscriptions", "IX_Subscriptions_ActivatedByUserId", "(ActivatedByUserId)");
                if (ColumnExists("Payments", "CreatedByUserId"))
                    CreateIndex("Payments", "IX_Payments_CreatedByUserId", "(CreatedByUserId)");

                // ===== جداولُ النموذجِ التي لا توجدُ في القاعدةِ =====
                // EnsureCreated لا يبني شيئاً فوقَ قاعدةٍ فيها جدولٌ واحدٌ، فاستعادةُ نسخةٍ
                // من كودٍ أقدمَ تتركُ الشاشةَ تنكسرُ عند أولِ نداءٍ بلا سببٍ مكتوب. الفحصُ
                // قراءةٌ فقط، ومقارنةُ الحالةِ مشروطةٌ بالسيرفرِ الذي يفرّقُ بينها: على
                // ويندوز (lower_case_table_names=1) تُخزَّنُ الأسماءُ كلها صغيرةً، فالتحذيرُ
                // هناك يكونُ ضجيجاً كاذباً كلَّ إقلاع.
                cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE()";
                cmd.Parameters.Clear();
                var present = new HashSet<string>(StringComparer.Ordinal);
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) present.Add(reader.GetString(0));

                cmd.CommandText = "SELECT @@lower_case_table_names";
                cmd.Parameters.Clear();
                var caseSensitiveTables = Convert.ToInt32(cmd.ExecuteScalar() ?? 1) == 0;

                var expectedTables = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var entityType in context.Model.GetEntityTypes())
                {
                    var mapped = entityType.GetTableName();
                    if (!string.IsNullOrEmpty(mapped)) expectedTables.Add(mapped);
                }

                foreach (var table in expectedTables)
                {
                    if (present.Contains(table)) continue;

                    string otherCase = null;
                    foreach (var p in present)
                    {
                        if (string.Equals(p, table, StringComparison.OrdinalIgnoreCase)) { otherCase = p; break; }
                    }

                    if (otherCase == null)
                        Note($"{table}: جدولٌ في النموذجِ لا في القاعدةِ — المخططُ أقدمُ من الكودِ الجاري؛ "
                             + "أعدِ الإقلاعَ لتبنيَ الترقيةُ ما ينقص، أو استعدْ نسخةً أحدث");
                    else if (caseSensitiveTables)
                        Note($"{table}: القاعدةُ تحملُ الاسمَ بصياغةِ حروفٍ أخرى ({otherCase}) — على لينكس اسمُ "
                             + "الجدولِ حسّاسٌ للكبيرِ والصغيرِ، فالاستعادةُ من نسخةِ سيرفرٍ غيرِ هذا تحتاجُ "
                             + "lower_case_table_names=1 قبلَ أولِ تهيئةٍ لحجمِ القاعدة");
                }
            }
            finally
            {
                if (!wasOpen) conn.Close();
            }
        }
    }
}
