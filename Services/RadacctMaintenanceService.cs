using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>
    /// إعدادات صيانة radacct. PartitioningEnabled=false افتراضياً عمداً:
    /// التحويل الأول للتقسيم يعيد بناء الجدول كامل (قفل كتابة مؤقت) — فعّله
    /// عند الإقلاع في وقت هادئ، أو شغّل database/radacct-partition-manual.sql يدوياً.
    /// KeepMonths=0 يعني لا حذف أبداً (DROP PARTITION يمحو البيانات نهائياً).
    /// </summary>
    public class RadacctMaintenanceOptions
    {
        public bool IndexesEnabled { get; set; } = true;
        public bool PartitioningEnabled { get; set; } = false;
        public int KeepMonths { get; set; } = 0;
        /// <summary>
        /// عمرُ سطورِ radpostauth بالأيام: كلُّ محاولةِ دخولٍ — ناجحةً أو مرفوضةً —
        /// تكتبُ سطراً هنا، ولا شيءَ في النظامِ كان يمسحُها. القياسُ الحيُّ: 85,735
        /// سطراً في ثلاثةِ أسابيع. صفرٌ = لا حذفَ إطلاقاً (السجلُّ الجنائيُّ كاملاً).
        /// </summary>
        public int PostauthKeepDays { get; set; } = 0;
        public int RunHour { get; set; } = 2;
        public int RunMinute { get; set; } = 0;
    }

    /// <summary>
    /// صيانة جدول radacct (قاعدة RADIUS):
    /// 1) فهارس مركبة idempotent لاستعلامات الجلسات النشطة/المحظورة.
    /// 2) تقسيم شهري RANGE(TO_DAYS(acctstarttime)) — يتطلب PK جديد (radacctid, acctstarttime)
    ///    وتحويل acctuniqueid من UNIQUE لعادي (قيود MySQL على التقسيم).
    /// 3) دورة شهرية: إنشاء قسم الشهر الجاي (REORGANIZE p_future) وحذف الأقسام
    ///    الأقدم من KeepMonths إن طُلب.
    /// يعمل على وصلات RadiusConnection أو DefaultConnection — نفس منطق RadiusService.
    /// </summary>
    public class RadacctMaintenanceService : BackgroundService
    {
        private readonly string _connectionString;
        private readonly RadacctMaintenanceOptions _options;
        private readonly ILogger<RadacctMaintenanceService> _logger;

        public RadacctMaintenanceService(
            IConfiguration config,
            IOptions<RadacctMaintenanceOptions> options,
            ILogger<RadacctMaintenanceService> logger)
        {
            _connectionString = RadiusService.ResolveConnectionString(config);
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
            {
                _logger.LogError("❌ RadacctMaintenanceService: لا يوجد ConnectionString (RadiusConnection/DefaultConnection) — الخدمة متوقفة");
                return;
            }

            _logger.LogInformation(
                "🛠️ RadacctMaintenanceService بدأ (Indexes={Idx}, Partitioning={Part}, KeepMonths={Keep}, PostauthKeepDays={Post}, التشغيل اليومي {H:00}:{M:00})",
                _options.IndexesEnabled, _options.PartitioningEnabled, _options.KeepMonths, _options.PostauthKeepDays,
                _options.RunHour, _options.RunMinute);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var now = DateTime.Now;
                    var nextRun = new DateTime(now.Year, now.Month, now.Day, _options.RunHour, _options.RunMinute, 0);
                    if (nextRun <= now) nextRun = nextRun.AddDays(1);
                    await Task.Delay(nextRun - now, stoppingToken);

                    var report = await RunOnceAsync(stoppingToken);
                    if (!string.IsNullOrEmpty(report))
                        _logger.LogInformation("🧹 صيانة radacct: {Report}", report);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ فشل صيانة radacct");
                }
            }
        }

        /// <summary>تشغيل دورة صيانة كاملة الآن (مفيد أيضاً من controller مستقبلاً)</summary>
        public async Task<string> RunOnceAsync(CancellationToken ct = default)
        {
            await using var conn = new MySqlConnection(_connectionString);
            await conn.OpenAsync(ct);

            var report = new List<string>();
            await RunMaintenanceAsync(conn, _options, m => report.Add(m), ct);
            return string.Join(" | ", report);
        }

        // =========================================================
        // المنطق الأساسي (static للفحص المباشر)
        // =========================================================

        internal static async Task RunMaintenanceAsync(
            MySqlConnection conn, RadacctMaintenanceOptions options, Action<string> report, CancellationToken ct)
        {
            if (options.IndexesEnabled)
                await EnsureRadacctIndexesAsync(conn, report, ct);

            if (options.PartitioningEnabled)
            {
                await EnsurePartitionedAsync(conn, report, ct);
                await EnsureMonthlyPartitionsAsync(conn, report, ct);
                if (options.KeepMonths > 0)
                    await DropOldPartitionsAsync(conn, options.KeepMonths, report, ct);
            }

            if (options.PostauthKeepDays > 0)
                await TrimPostauthAsync(conn, options.PostauthKeepDays, report, ct);
        }

        /// <summary>الفهارس المركبة على radacct — نفس أسماء database/migrations_and_indexes.sql</summary>
        internal static async Task EnsureRadacctIndexesAsync(MySqlConnection conn, Action<string> report, CancellationToken ct)
        {
            if (!await TableExistsAsync(conn, "radacct", ct)) return;

            var indexes = new (string Name, string Cols)[]
            {
                ("radacct_username_idx",      "username(32)"),
                ("radacct_acctstoptime_idx",  "acctstoptime"),
                ("radacct_user_stop_idx",     "username(32), acctstoptime"),
            };

            foreach (var ix in indexes)
            {
                if (await IndexExistsAsync(conn, "radacct", ix.Name, ct)) continue;
                await ExecAsync(conn, $"CREATE INDEX `{ix.Name}` ON `radacct` ({ix.Cols})", ct);
                report($"أنشأت فهرس radacct: {ix.Name}");
            }
        }

        /// <summary>
        /// تحويل radacct لتقسيم شهري مرة واحدة. الصفوف التي فيها acctstarttime NULL
        /// تمنع إضافة الـ PK (خطأ 1138) — نعوّضها بـ acctupdatetime أو الآن قبل التغيير.
        /// ملاحظة سلوك: بعد التحويل، acctuniqueid يصبح عادياً (ليس UNIQUE) — قيود MySQL
        /// على التقسيم تتطلب أن يحوي كل مفتاح فريد عمود التقسيم.
        /// كل ما قبل الشهر الحالي يسكن p_history، وKeepMonths لا يمسُّه أبداً: حذفُ الأقسام
        /// يمرّ على الأقسام الشهرية المُسمّاة فقط (وهي التي تنشأ بعد التحويل).
        /// </summary>
        internal static async Task EnsurePartitionedAsync(MySqlConnection conn, Action<string> report, CancellationToken ct)
        {
            if (!await TableExistsAsync(conn, "radacct", ct))
            {
                report("radacct غير موجود — تخطي التقسيم");
                return;
            }

            if (await IsPartitionedAsync(conn, ct))
                return; // مقسم مسبقاً — لا شيء

            await ExecAsync(conn,
                "UPDATE radacct SET acctstarttime = COALESCE(acctupdatetime, NOW()) WHERE acctstarttime IS NULL", ct);

            var now = DateTime.Now;
            var current = new DateTime(now.Year, now.Month, 1);
            var next = current.AddMonths(1);
            var pCurrent = PartitionName(current);
            var pNext = PartitionName(next);

            // جملة واحدة: PK الجديد يشمل عمود التقسيم، وacctuniqueid يتحول لعادي بنفس الاسم
            await ExecAsync(conn, @"ALTER TABLE `radacct`
                DROP PRIMARY KEY,
                DROP INDEX acctuniqueid,
                ADD PRIMARY KEY (radacctid, acctstarttime),
                ADD INDEX acctuniqueid (acctuniqueid)", ct);

            await ExecAsync(conn, $@"ALTER TABLE `radacct`
                PARTITION BY RANGE (TO_DAYS(acctstarttime)) (
                    PARTITION p_history  VALUES LESS THAN (TO_DAYS('{current:yyyy-MM-dd}')),
                    PARTITION {pCurrent} VALUES LESS THAN (TO_DAYS('{next:yyyy-MM-dd}')),
                    PARTITION {pNext}    VALUES LESS THAN (TO_DAYS('{next.AddMonths(1):yyyy-MM-dd}')),
                    PARTITION p_future   VALUES LESS THAN (MAXVALUE)
                )", ct);

            report($"تم تقسيم radacct شهرياً — القسم {pCurrent} للشهر الحالي و{pNext} للجاي، وأقدمُ من الشهر الحالي يسكن p_history (الاحتفاظُ لا يحذفه)");
        }

        /// <summary>
        /// يضمن وجود قسم للشهر الحالي والجاي. الأشهر الناقصة تنشأ بفصل p_future
        /// (REORGANIZE) — آمن حتى لو القسم فيه صفوف: MySQL ينقل الصفوف لأقسامها.
        /// </summary>
        internal static async Task EnsureMonthlyPartitionsAsync(MySqlConnection conn, Action<string> report, CancellationToken ct)
        {
            if (!await TableExistsAsync(conn, "radacct", ct)) return;

            var names = await GetPartitionNamesAsync(conn, ct);
            if (names.Count == 0) return; // مش مقسم أصلاً

            var current = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            var missing = new[] { PartitionName(current), PartitionName(current.AddMonths(1)) }
                .Where(p => !names.Contains(p))
                .ToList();

            if (missing.Count == 0) return;

            if (!names.Contains("p_future"))
            {
                report("⚠️ لا يوجد قسم p_future — تعذر إنشاء أقسام " + string.Join(", ", missing));
                return;
            }

            var defs = string.Join(",\n", missing.Select(m =>
            {
                var month = DateTime.ParseExact(m.Substring(1), "yyyyMM", CultureInfo.InvariantCulture);
                return $"PARTITION {m} VALUES LESS THAN (TO_DAYS('{month.AddMonths(1):yyyy-MM-dd}'))";
            }));

            await ExecAsync(conn,
                $"ALTER TABLE `radacct` REORGANIZE PARTITION p_future INTO (\n{defs},\nPARTITION p_future VALUES LESS THAN (MAXVALUE))", ct);

            report("أنشأت أقسام الشهور: " + string.Join(", ", missing));
        }

        /// <summary>حذف الأقسام الشهرية الأقدم من keepMonths شهر (DROP PARTITION — لحظي ونهائي)</summary>
        internal static async Task DropOldPartitionsAsync(MySqlConnection conn, int keepMonths, Action<string> report, CancellationToken ct)
        {
            if (!await TableExistsAsync(conn, "radacct", ct)) return;

            var names = await GetPartitionNamesAsync(conn, ct);
            var cutoff = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-keepMonths);

            var doomed = names
                .Where(n => n != "p_future" && TryParseMonth(n, out var month) && month < cutoff)
                .ToList();

            if (doomed.Count == 0) return;

            await ExecAsync(conn, $"ALTER TABLE `radacct` DROP PARTITION {string.Join(", ", doomed)}", ct);
            report($"حذفت أقسام أقدم من {keepMonths} شهر: {string.Join(", ", doomed)}");
        }

        /// <summary>
        /// تقليم radpostauth. كل محاولة دخول —قبولاً أو رفضاً— تكتب سطراً، ولا شيء في
        /// النظام كان يمسحها (القياس الحيّ: 85,735 سطراً في ثلاثة أسابيع). الحذفُ دفعاتٌ
        /// صغيرة لأن راديوس يكتب في الجدول لحظةً بلحظة، وفهرس authdate يُبنى أولاً وإلا
        /// صار كلُّ حذفٍ مسحاً كاملاً للجدول. ceilingٌ ثابت للّقطات حتى لا تتحوّل
        /// صيانةُ الليل إلى معمرٍ يلتهمُ الوصلة.
        /// </summary>
        internal static async Task TrimPostauthAsync(MySqlConnection conn, int keepDays, Action<string> report, CancellationToken ct)
        {
            if (keepDays <= 0) return;
            if (!await TableExistsAsync(conn, "radpostauth", ct)) return;

            if (!await IndexExistsAsync(conn, "radpostauth", "radpostauth_authdate_idx", ct))
            {
                await ExecAsync(conn, "CREATE INDEX `radpostauth_authdate_idx` ON `radpostauth` (`authdate`)", ct);
                report("أنشأت فهرس radpostauth: radpostauth_authdate_idx");
            }

            const int batchSize = 5000;
            const int maxBatches = 400;
            var cutoff = DateTime.Now.AddDays(-keepDays);
            long removed = 0;

            for (var i = 0; i < maxBatches; i++)
            {
                await using var del = new MySqlCommand(
                    $"DELETE FROM `radpostauth` WHERE `authdate` < @cutoff LIMIT {batchSize}", conn);
                del.CommandTimeout = 120;
                del.Parameters.AddWithValue("@cutoff", cutoff);
                var n = await del.ExecuteNonQueryAsync(ct);
                removed += n;
                if (n < batchSize) break;
                await Task.Delay(200, ct);
            }

            if (removed > 0)
                report($"قلّمت radpostauth: حذفت {removed:N0} سطراً أقدم من {keepDays} يوم");
        }

        // =========================================================
        // مساعدات
        // =========================================================

        public static string PartitionName(DateTime month) => $"p{month:yyyyMM}";

        public static bool TryParseMonth(string name, out DateTime month)
        {
            month = default;
            if (string.IsNullOrEmpty(name) || name.Length != 7 || name[0] != 'p') return false;
            return DateTime.TryParseExact(name.Substring(1), "yyyyMM",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out month);
        }

        private static async Task<bool> TableExistsAsync(MySqlConnection conn, string table, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = @t", conn);
            cmd.Parameters.AddWithValue("@t", table);
            var n = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return n > 0;
        }

        private static async Task<bool> IndexExistsAsync(MySqlConnection conn, string table, string index, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = @t AND index_name = @i", conn);
            cmd.Parameters.AddWithValue("@t", table);
            cmd.Parameters.AddWithValue("@i", index);
            var n = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return n > 0;
        }

        private static async Task<bool> IsPartitionedAsync(MySqlConnection conn, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM information_schema.partitions WHERE table_schema = DATABASE() AND table_name = 'radacct' AND partition_name IS NOT NULL", conn);
            var n = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            return n > 0;
        }

        private static async Task<List<string>> GetPartitionNamesAsync(MySqlConnection conn, CancellationToken ct)
        {
            var names = new List<string>();
            await using var cmd = new MySqlCommand(
                "SELECT partition_name FROM information_schema.partitions WHERE table_schema = DATABASE() AND table_name = 'radacct' AND partition_name IS NOT NULL", conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                names.Add(reader.GetString(0));
            return names;
        }

        private static async Task ExecAsync(MySqlConnection conn, string sql, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.CommandTimeout = 600; // ALTER على جدول كبير ممكن ياخد وقت
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
