using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace ISPSystem.Services
{
    /// <summary>
    /// إعدادات طبقة التلخيص. RollupsEnabled=false افتراضياً عمداً: أولُ بناءٍ يقرأ
    /// radacct كاملاً ويحذف كل ساعةٍ في نافذته قبل أن يعيد كتابتها — على قاعدةٍ
    /// بملايين الجلسات يعني دقائقَ تُقرأ فيها اللوحة ناقصة. فعّله في وقتٍ هادئ.
    /// RetentionDays=0 يعني لا حذف أبداً: الحذفُ يمحو تاريخَ استهلاكٍ لا نسخةَ منه عند أحد.
    /// </summary>
    public class AnalyticsOptions
    {
        public bool RollupsEnabled { get; set; } = false;

        /// <summary>ساعاتٌ يُعاد حسابها في كل دورة: الجلسةُ المفتوحة تُحدَّث، والساعةُ الأخيرة تكتمل بعدها.</summary>
        public int LookbackHours { get; set; } = 6;

        /// <summary>أيامٌ يبنيها أولُ تشغيل بعد التعطيل — نافذةٌ محدودة لا مسحُ الجدول كله.</summary>
        public int BackfillDays { get; set; } = 7;

        /// <summary>كم ساعة يغطيها المقطع الواحد: يتحكم بذكرة القراءة لا بدقة الرقم.</summary>
        public int ChunkHours { get; set; } = 24;

        public int RetentionDays { get; set; } = 0;

        /// <summary>سقف جلسات المقطع: تجاوزه يعني تضييق النافذة، لا تجميد اللوحة.</summary>
        public int MaxSessionsPerChunk { get; set; } = 400_000;

        /// <summary>دورية العمل بالدقائق.</summary>
        public int IntervalMinutes { get; set; } = 15;
    }

    /// <summary>
    /// تلخيص radacct إلى ساعاتٍ، ثم أيامٍ من الساعات. radacct يبقى المرجع، وهذه طبقةُ
    /// قراءة: لوحةٌ ترسم ألف نقطة على جدولٍ بمئات الآلاف من الأسطر تتعطل قبل أن تُقنع أحداً.
    ///
    /// القسمةُ على الساعات بالثواني لا بالجلسات: جلسةٌ بدأت 23:10 وانتهت 00:40 تنتمي
    /// لساعتين، ونسبةُ بايتاتها لهما نسبتُ ثوانيهما — وإلا صارت ساعةُ الذروة أكذوبةً
    /// تُبنى على «متى فُتحت الجلسة» لا على «متى أُكلت الوصلة».
    ///
    /// القراءةُ من قاعدة RADIUS والكتابةُ في قاعدة التطبيق: الجولتان ملكُ التطبيق،
    /// وradacct ملكُ rlm_sql — ولا نكتب في بيتٍ غيرنا.
    /// </summary>
    public class UsageRollupService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly string _radiusConnectionString;
        private readonly string _appConnectionString;
        private readonly AnalyticsOptions _options;
        private readonly ILogger<UsageRollupService> _logger;

        public UsageRollupService(
            IServiceScopeFactory scopeFactory,
            IConfiguration config,
            IOptions<AnalyticsOptions> options,
            ILogger<UsageRollupService> logger)
        {
            _scopeFactory = scopeFactory;
            _radiusConnectionString = RadiusService.ResolveConnectionString(config);
            _appConnectionString = config.GetConnectionString("DefaultConnection") ?? string.Empty;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.RollupsEnabled)
            {
                _logger.LogWarning("⏸️ UsageRollupService معطّل (Analytics:RollupsEnabled=false) — اللوحات تقرأ radacct مباشرة");
                return;
            }
            if (string.IsNullOrWhiteSpace(_radiusConnectionString) || string.IsNullOrWhiteSpace(_appConnectionString))
            {
                _logger.LogError("❌ UsageRollupService: لا ConnectionString (RadiusConnection/DefaultConnection) — الخدمة متوقفة");
                return;
            }

            _logger.LogInformation(
                "📊 UsageRollupService بدأ (Lookback={Look}س، Backfill={Back}ي، Chunk={Chunk}س، Retention={Keep}ي، كل {Int}د)",
                _options.LookbackHours, _options.BackfillDays, _options.ChunkHours, _options.RetentionDays,
                _options.IntervalMinutes);

            // أولُ دورةٍ تبني نافذةَ الأيام: تشغيلُ الخدمة بعد تعطيلٍ طويل بلا ماضٍ
            // يعني لوحةً تبدأ من اليوم وتقنع نفسها أنها كاملة.
            var isFirstRun = true;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var report = await RunOnceAsync(isFirstRun, stoppingToken);
                    if (!string.IsNullOrEmpty(report))
                        _logger.LogInformation("📊 تلخيص الاستهلاك: {Report}", report);
                    isFirstRun = false;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "❌ فشل تلخيص الاستهلاك");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, _options.IntervalMinutes)), stoppingToken);
                }
                catch (OperationCanceledException) { }
            }
        }

        /// <summary>
        /// دورةٌ واحدة. backfill=true تبني نافذةَ الأيام (أولُ تشغيلٍ أو طلبُ مشغّل)،
        /// وإلا تُعيد حساب آخر LookbackHours فقط.
        /// </summary>
        public async Task<string> RunOnceAsync(bool backfill, CancellationToken ct = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var names = await ClientNamesAsync(db, ct);

            var now = DateTime.Now;
            var from = backfill
                ? now.Date.AddDays(-Math.Max(0, _options.BackfillDays))
                : now.AddHours(-Math.Max(1, _options.LookbackHours));

            return await RunAsync(_radiusConnectionString, _appConnectionString, names, _options, from, now,
                m => _logger.LogInformation("📊 {Message}", m), ct);
        }

        /// <summary>الاسمُ بلا realm ← رقمُ البطاقة، كما تعدّه اللوحةُ والبطاقة معاً.</summary>
        private static async Task<Dictionary<string, int>> ClientNamesAsync(AppDbContext db, CancellationToken ct)
        {
            var rows = await db.Clients.AsNoTracking()
                .Where(c => c.Username != null)
                .Select(c => new { c.Id, c.Username })
                .ToListAsync(ct);

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
            {
                var bare = RadiusSessionService.StripRealm(r.Username);
                if (string.IsNullOrEmpty(bare)) continue;
                map[bare] = r.Id;
            }
            return map;
        }

        // =========================================================
        // المنطق الأساسي (static للفحص المباشر)
        // =========================================================

        internal static async Task<string> RunAsync(
            string radiusConnectionString, string appConnectionString,
            Dictionary<string, int> clientIds, AnalyticsOptions options,
            DateTime from, DateTime to, Action<string> report, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(radiusConnectionString) || string.IsNullOrWhiteSpace(appConnectionString))
                return "بلا ConnectionString — لا تلخيص";

            // النافذةُ محاذاتٌ للساعات: نافذةٌ تبدأ في منتصف الساعة تُقصّ أولَ ساعةٍ
            // إلى نصفها، فتُكتبُ الساعةُ ناقصةً بصمت. الحذفُ وإعادةُ الحساب يعملان
            // على ساعاتٍ كاملة، لا على أطراف.
            var windowStart = AlignHour(from);
            var windowEnd = AlignHour(to).AddHours(1);

            var chunk = Math.Max(1, Math.Min(options.ChunkHours, 24 * 31));

            await using var write = new MySqlConnection(appConnectionString);
            await write.OpenAsync(ct);

            var hourRows = 0;
            var sessionsRead = 0L;
            var truncated = false;

            for (var c0 = windowStart; c0 < windowEnd; c0 = c0.AddHours(chunk))
            {
                ct.ThrowIfCancellationRequested();
                var c1 = c0.AddHours(chunk) < windowEnd ? c0.AddHours(chunk) : windowEnd;

                var buckets = await AggregateAsync(radiusConnectionString, clientIds, options, c0, c1,
                    n => sessionsRead += n, () => truncated = true, ct);

                await WriteHourlyAsync(write, c0, c1, buckets, ct);
                hourRows += buckets.Count;
            }

            var days = await DeriveDailyAsync(write, windowStart, windowEnd, ct);

            if (options.RetentionDays > 0)
            {
                var cut = DateTime.Now.Date.AddDays(-options.RetentionDays);
                await ExecAsync(write, "DELETE FROM UsageHourly WHERE BucketAt < @cut", ("@cut", cut), ct);
                await ExecAsync(write, "DELETE FROM UsageDaily WHERE Day < @cut", ("@cut", cut), ct);
                report($"حُفظ {options.RetentionDays} يوماً فقط");
            }

            var span = (windowEnd - windowStart).TotalHours;
            return truncated
                ? $"نافذة {span:0}س تجاوزت سقف الجلسات ({options.MaxSessionsPerChunk:0}) — بعض الساعات قد تكون ناقصة"
                : $"نافذة {span:0}س | {sessionsRead:0} جلسة | {hourRows} صفاً ساعياً | {days} صفاً يومياً";
        }

        /// <summary>
        /// جلساتُ النافذة ← مجاميعُ الساعات. تُقرأ كلُ جلسةٍ تلامس ساعةً من النافذة،
        /// ولو بدأت قبلَها بشهر: نصفُ القراءة عن جلسةٍ طويلة يعني نصفَ استهلاكٍ
        /// في اللوحة، والنقصُ في الفاتورة لا يُغتفر كما النقصُ في الرسم.
        /// </summary>
        private static async Task<Dictionary<HourKey, Agg>> AggregateAsync(
            string connectionString, Dictionary<string, int> clientIds, AnalyticsOptions options,
            DateTime from, DateTime to, Action<long> counted, Action overflowed, CancellationToken ct)
        {
            var result = new Dictionary<HourKey, Agg>();

            await using var conn = new MySqlConnection(connectionString);
            await conn.OpenAsync(ct);

            var cap = Math.Max(1000, options.MaxSessionsPerChunk);

            // الترقيمُ بمفتاح radacctid لا OFFSET: الجلساتُ القديمةُ الطويلة لا تُعاد
            // قراءتها في كل دفعة، وسرعةُ القراءة لا تنهار مع عمر الجدول.
            // «مِنَ» لا «بعدَ»: جلسةٌ انقطعتْ على لحظةِ الحدِّ بالضبطِ لا ثوانِيَ لها في
            // المقطعِ الذي يبدأُ هناك، لكن بايتاتِها — إن كانت بلا ثانيةٍ كما في جلسةِ
            // flap — تسكنُ تلك الساعةَ وحدَها. فشرطٌ يُقصيها يُضيعُ استهلاكَها كلَّه.
            const string sql = @"SELECT radacctid, username, nasipaddress, acctstarttime, acctstoptime,
                                        acctupdatetime, COALESCE(acctinputoctets,0), COALESCE(acctoutputoctets,0)
                                 FROM radacct
                                 WHERE acctstarttime IS NOT NULL
                                   AND radacctid > @after
                                   AND acctstarttime < @to
                                   AND (acctstoptime IS NULL OR acctstoptime >= @from)
                                 ORDER BY radacctid
                                 LIMIT @cap";

            long after = 0;
            var read = 0L;

            while (!ct.IsCancellationRequested)
            {
                var batch = 0;
                var pageStart = after;

                using (var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 300 })
                {
                    cmd.Parameters.AddWithValue("@after", pageStart);
                    cmd.Parameters.AddWithValue("@from", from);
                    cmd.Parameters.AddWithValue("@to", to);
                    cmd.Parameters.AddWithValue("@cap", 50_000);

                    using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        batch++;
                        var id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0));
                        if (id > after) after = id;

                        var started = r.GetDateTime(3);
                        var stop = r.IsDBNull(4) ? (DateTime?)null : r.GetDateTime(4);
                        var update = r.IsDBNull(5) ? (DateTime?)null : r.GetDateTime(5);

                        // المفتوحةُ تُختَم عند آخر تحديثٍ لا عند «الآن»: المحاسبُ قد
                        // يصمت ساعة، فتمديدُها إلى الآن يطيل الجلسةَ ويُخفض معدلَها قسراً.
                        var tail = stop ?? update ?? started;
                        if (tail < started) tail = started;

                        var bytesIn = Convert.ToInt64(r.GetValue(6));
                        var bytesOut = Convert.ToInt64(r.GetValue(7));
                        var clientId = ResolveClient(clientIds, r.IsDBNull(1) ? null : r.GetString(1));
                        var nasIp = r.IsDBNull(2) ? string.Empty : Truncate(r.GetString(2), 64);

                        Clip(result, started, tail, bytesIn, bytesOut, clientId, nasIp, from, to);
                    }
                }

                counted(batch);
                read += batch;
                if (batch == 0) break;

                // لا متقدِّمٌ بلا مفتاحٍ صالح (جدولٌ بلا radacctid أو عمودٌ غريب):
                // الوقفُ هنا أرحمُ من حلقةٍ لا تنتهي.
                if (after == pageStart) break;
                if (read >= cap)
                {
                    overflowed();
                    break;
                }
            }

            return result;
        }

        /// <summary>
        /// توزيعُ الجلسة على ساعاتها: الثواني تُقسَّم لا الجلسات، فبايتاتُ النصفِ من
        /// جلسةٍ طويلة نصفُ بايتاتها لا كلُّها.
        /// </summary>
        private static void Clip(Dictionary<HourKey, Agg> result, DateTime start, DateTime tail,
            long bytesIn, long bytesOut, int clientId, string nasIp, DateTime from, DateTime to)
        {
            var totalSec = (tail - start).TotalSeconds;

            var bucket = AlignHour(start > from ? start : from);
            var limit = tail < to ? tail : to;

            while (bucket < limit)
            {
                var bucketEnd = bucket.AddHours(1);
                var s = start > bucket ? start : bucket;
                var e = tail < bucketEnd ? tail : bucketEnd;

                if (e > s)
                {
                    var seg = (e - s).TotalSeconds;
                    var ratio = totalSec > 0 ? seg / totalSec : 1d;
                    var key = new HourKey(bucket, clientId, nasIp);
                    result.TryGetValue(key, out var agg);
                    agg.OnlineSeconds += seg;
                    agg.BytesIn += bytesIn * ratio;
                    agg.BytesOut += bytesOut * ratio;
                    if (start >= bucket && start < bucketEnd) agg.Sessions += 1;
                    result[key] = agg;
                }

                bucket = bucketEnd;
            }

            // جلسةٌ بلا ثانيةٍ واحدة (فُتحت وسُجّلت قبل أي تحديث): بايتاتُها إن وُجدت
            // تنتمي لساعة فتحها، ولا تختفي لأن القسمةَ على صفرٍ ممنوعة.
            if (totalSec <= 0 && (bytesIn > 0 || bytesOut > 0) && start >= from && start < to)
            {
                var key = new HourKey(AlignHour(start), clientId, nasIp);
                result.TryGetValue(key, out var agg);
                agg.BytesIn += bytesIn;
                agg.BytesOut += bytesOut;
                agg.Sessions += 1;
                result[key] = agg;
            }
        }

        /// <summary>
        /// حذفُ ساعات النافذة ثم كتابتُها: السطرُ مشتقٌّ يُعاد بناؤه، فالحذفُ أولاً يمنع
        /// أن تبقى ساعةٌ من radacct حُذف منها. الكتابةُ مُجمَّعة — صَفْرُ رحلةٍ لكل
        /// مئتي صَفّ، لا رحلةٌ لكل صَفّ.
        /// </summary>
        private static async Task WriteHourlyAsync(MySqlConnection conn, DateTime from, DateTime to,
            Dictionary<HourKey, Agg> buckets, CancellationToken ct)
        {
            await ExecAsync(conn, "DELETE FROM UsageHourly WHERE BucketAt >= @from AND BucketAt < @to",
                ("@from", from), ("@to", to), ct);

            if (buckets.Count == 0) return;

            const int batchSize = 200;
            var rows = buckets.ToList();
            for (var i = 0; i < rows.Count; i += batchSize)
            {
                ct.ThrowIfCancellationRequested();
                await InsertHourlyAsync(conn, rows.GetRange(i, Math.Min(batchSize, rows.Count - i)), ct);
            }
        }

        private static async Task InsertHourlyAsync(MySqlConnection conn,
            List<KeyValuePair<HourKey, Agg>> rows, CancellationToken ct)
        {
            var sql = new StringBuilder(
                "INSERT INTO UsageHourly (BucketAt, ClientId, NasIp, OnlineSeconds, BytesIn, BytesOut, Sessions, UpdatedAt) VALUES ");
            using var cmd = new MySqlCommand { Connection = conn };
            var stamp = DateTime.Now;

            for (var n = 0; n < rows.Count; n++)
            {
                if (n > 0) sql.Append(',');
                var kv = rows[n];
                sql.Append($"(@b{n},@c{n},@i{n},@o{n},@in{n},@ou{n},@s{n},@u{n})");
                cmd.Parameters.AddWithValue($"@b{n}", kv.Key.BucketAt);
                cmd.Parameters.AddWithValue($"@c{n}", kv.Key.ClientId);
                cmd.Parameters.AddWithValue($"@i{n}", kv.Key.NasIp);
                cmd.Parameters.AddWithValue($"@o{n}", (long)Math.Round(kv.Value.OnlineSeconds));
                cmd.Parameters.AddWithValue($"@in{n}", (long)Math.Round(kv.Value.BytesIn));
                cmd.Parameters.AddWithValue($"@ou{n}", (long)Math.Round(kv.Value.BytesOut));
                cmd.Parameters.AddWithValue($"@s{n}", kv.Value.Sessions);
                cmd.Parameters.AddWithValue($"@u{n}", stamp);
            }

            sql.Append(" ON DUPLICATE KEY UPDATE OnlineSeconds=VALUES(OnlineSeconds), BytesIn=VALUES(BytesIn),")
               .Append(" BytesOut=VALUES(BytesOut), Sessions=VALUES(Sessions), UpdatedAt=VALUES(UpdatedAt)");

            cmd.CommandText = sql.ToString();
            cmd.CommandTimeout = 300;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        /// <summary>
        /// اليومُ من الساعات لا من radacct: المجموعان يلتقيان، وإلا كان أيُ اختلافٍ
        /// بين لوحتين جدلاً لا نهاية له. كلُ ذلك في العبارة نفسها — set-based —
        /// فلا تمرُ الأرقامُ على الخادم مرتين.
        /// </summary>
        private static async Task<int> DeriveDailyAsync(MySqlConnection conn, DateTime from, DateTime to,
            CancellationToken ct)
        {
            var dayStart = from.Date;
            var dayEnd = to.Date.AddDays(1);

            await ExecAsync(conn, "DELETE FROM UsageDaily WHERE Day >= @from AND Day < @to",
                ("@from", dayStart), ("@to", dayEnd), ct);

            const string insert = @"INSERT INTO UsageDaily (Day, ClientId, NasIp, OnlineSeconds, BytesIn, BytesOut, Sessions, UpdatedAt)
                                    SELECT DATE(BucketAt), ClientId, NasIp,
                                           SUM(OnlineSeconds), SUM(BytesIn), SUM(BytesOut), SUM(Sessions), @now
                                    FROM UsageHourly
                                    WHERE BucketAt >= @from AND BucketAt < @to
                                    GROUP BY DATE(BucketAt), ClientId, NasIp";
            using var cmd = new MySqlCommand(insert, conn) { CommandTimeout = 300 };
            cmd.Parameters.AddWithValue("@from", dayStart);
            cmd.Parameters.AddWithValue("@to", dayEnd);
            cmd.Parameters.AddWithValue("@now", DateTime.Now);
            return await cmd.ExecuteNonQueryAsync(ct);
        }

        private static int ResolveClient(Dictionary<string, int> map, string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return 0;
            var bare = RadiusSessionService.StripRealm(username);
            return map.TryGetValue(bare, out var id) ? id : 0;
        }

        private static DateTime AlignHour(DateTime d) => new DateTime(d.Year, d.Month, d.Day, d.Hour, 0, 0);

        private static string Truncate(string s, int max)
            => string.IsNullOrEmpty(s) ? string.Empty : (s.Length <= max ? s : s.Substring(0, max));

        private static async Task ExecAsync(MySqlConnection conn, string sql,
            (string, object) p, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 300 };
            cmd.Parameters.AddWithValue(p.Item1, p.Item2 ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static async Task ExecAsync(MySqlConnection conn, string sql,
            (string, object) p0, (string, object) p1, CancellationToken ct)
        {
            await using var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 300 };
            cmd.Parameters.AddWithValue(p0.Item1, p0.Item2 ?? DBNull.Value);
            cmd.Parameters.AddWithValue(p1.Item1, p1.Item2 ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private readonly struct HourKey : IEquatable<HourKey>
        {
            public HourKey(DateTime bucketAt, int clientId, string nasIp)
            {
                BucketAt = bucketAt;
                ClientId = clientId;
                NasIp = nasIp ?? string.Empty;
            }

            public DateTime BucketAt { get; }
            public int ClientId { get; }
            public string NasIp { get; }

            public bool Equals(HourKey other)
                => BucketAt == other.BucketAt && ClientId == other.ClientId &&
                   string.Equals(NasIp, other.NasIp, StringComparison.OrdinalIgnoreCase);

            public override bool Equals(object obj) => obj is HourKey k && Equals(k);

            public override int GetHashCode()
                => HashCode.Combine(BucketAt, ClientId, (NasIp ?? string.Empty).ToLowerInvariant());
        }

        private struct Agg
        {
            public double OnlineSeconds;
            public double BytesIn;
            public double BytesOut;
            public int Sessions;
        }
    }
}
