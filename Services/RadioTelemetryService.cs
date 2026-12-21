#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>
    /// إعدادات جامع القياسات — تُربط من قسم Radio:Telemetry.
    ///
    /// Enabled=false افتراضياً: الجامعُ قرارٌ تشغيليٌّ يسأل علباً على الهواء كلَّ دورة،
    /// فلا يُفتَح بضربةِ نشرٍ بل من البيئة وقتَ الحاجة.
    /// </summary>
    public class RadioTelemetryOptions
    {
        public bool Enabled { get; set; }

        public int[] TargetDeviceIds { get; set; } = Array.Empty<int>();

        public int[] TargetTowerIds { get; set; } = Array.Empty<int>();

        public int IntervalSeconds { get; set; } = 300;

        /// <summary>كم يوماً تبقى العيّنات: بعدَه يُحذَفُ التاريخُ بدُفعاتٍ صغيرة.</summary>
        public int SampleRetentionDays { get; set; } = 30;

        /// <summary>كم يوماً تبقى التنبيهاتُ المغلقة: الشاهدُ لا يُمحى بقدومِ شاهدٍ مثله.</summary>
        public int ClosedAlertRetentionDays { get; set; } = 90;

        /// <summary>أجهزةُ المشتركين تُسأل كل كم دورة: كثرتُها هي ما يُطيل الجولة.</summary>
        public int CpeEveryCycles { get; set; } = 3;

        public int RollupEveryCycles { get; set; } = 12;

        public int TrimEveryCycles { get; set; } = 24;

        /// <summary>حجمُ الدفعةِ الواحدةِ في الحذف: مئةُ ألفِ سطرٍ مرةً واحدةً تقفلُ الجدول.</summary>
        public int DeleteBatchSize { get; set; } = 2000;

        public int TrimMaxBatches { get; set; } = 20;

        /// <summary>سقفُ الدورةِ بالدقائق: علبةٌ معلّقةٌ في شبكةٍ لا تُوقفُ التاريخَ كلَّه.</summary>
        public int CycleBudgetMinutes { get; set; } = 15;

        /// <summary>بطاقاتُ الاكتشافِ المنتظرةُ مراجعةً لا تُسألُ إلا حين يُصرَّح.</summary>
        public bool IncludePending { get; set; }

        internal void BindTargets(IConfiguration configuration)
        {
            TargetDeviceIds = ReadTargetIds(configuration.GetSection(nameof(TargetDeviceIds)));
            TargetTowerIds = ReadTargetIds(configuration.GetSection(nameof(TargetTowerIds)));
        }

        private static int[] ReadTargetIds(IConfigurationSection section)
        {
            var values = section.Value != null
                ? section.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : section.GetChildren().Select(child => child.Value);
            return values.Select(value =>
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                    throw new InvalidOperationException($"يجب أن يحتوي {section.Path} على معرّفات صحيحة موجبة فقط.");
                return id;
            }).Distinct().ToArray();
        }
    }

    /// <summary>
    /// تاريخُ القياسات: جمعٌ وحفظٌ واستعلامٌ واحتفاظ.
    ///
    /// البطاقةُ (RadioDevice) تبقى «آخرَ صورة»، وهذا المكانُ هو السجلّ: سطرٌ لكل سؤالٍ
    /// في دورة، ناجحاً كان أم ساقطاً. تُترك أعمدةُ القياس فارغةً حين لا جواب — الصفرُ في
    /// الضجيجِ كذبةٌ تُقرأ هواءً صافياً، والفراغُ اعترافٌ بالجهل.
    /// </summary>
    public class RadioTelemetryService
    {
        private readonly AppDbContext _context;
        private readonly RadioControlService _radio;
        private readonly RadioTelemetryOptions _options;
        private readonly ILogger<RadioTelemetryService> _logger;

        public RadioTelemetryService(AppDbContext context, RadioControlService radio,
            IOptions<RadioTelemetryOptions> options, ILogger<RadioTelemetryService> logger)
        {
            _context = context;
            _radio = radio;
            _options = options.Value ?? new RadioTelemetryOptions();
            _logger = logger;
        }

        public bool Enabled => _options.Enabled;

        // =========================================================
        // الدورة
        // =========================================================

        /// <summary>حصيلةُ دورةٍ واحدة: تُسجَّلُ في اللوج، فلا يُقرأُ صمتُ الجامع نجاحاً.</summary>
        public sealed class RadioCycleSummary
        {
            public int Asked { get; set; }
            public int Read { get; set; }
            public int Failed { get; set; }
            public int NeedsConfig { get; set; }
            public int Skipped { get; set; }
            public int Stored { get; set; }
        }

        public async Task<RadioCycleSummary> CollectOnceAsync(int cycle, CancellationToken ct)
        {
            var devices = await EligibleAsync(cycle, ct);
            var summary = new RadioCycleSummary();
            if (devices.Count == 0) return summary;

            // لحظةٌ واحدةٌ لكل الدورة: عيّنتانِ بساعتينِ مختلفتينِ لبطاقةٍ واحدةٍ في
            // دورةٍ واحدة يعنيانِ منحنىً يتقدّمُ على الواقع.
            var now = DateTime.Now;
            var reads = await _radio.ReadCycleAsync(devices, now, ct);

            foreach (var r in reads)
            {
                switch (r.Outcome)
                {
                    case "Read": summary.Read++; break;
                    case "Failed": summary.Failed++; break;
                    case "NeedsConfig": summary.NeedsConfig++; break;
                    default: summary.Skipped++; break;
                }
            }
            summary.Asked = summary.Read + summary.Failed + summary.NeedsConfig;
            summary.Stored = await StoreAsync(reads, now, ct);

            return summary;
        }

        /// <summary>
        /// البطاقاتُ التي تُسألُ هذه الدورة. المرفوضةُ خارجُ الجرد فلا تُسأل، والتي بلا
        /// عنوانِ إدارةٍ لم تُسأل أصلاً — لا سجلَّ لعطلٍ لم يُطرَحْ سؤاله.
        /// </summary>
        private async Task<List<RadioDevice>> EligibleAsync(int cycle, CancellationToken ct)
        {
            var all = await _context.RadioDevices.ToListAsync(ct);
            return all.Where(d => IsEligible(d, _options) && IsDue(cycle, d, _options)).ToList();
        }

        internal static bool IsEligible(RadioDevice device, RadioTelemetryOptions options)
            => device != null && IsEligibleRow(new EligibilityRow(device.Id, device.ManagementIp,
                device.Lifecycle, device.TowerSiteId, device.TelemetryReadAt, device.LastError), options);

        /// <summary>الدورةُ الأولى تسألُ كلَّ شيء، ثم تُبطَأُ أجهزةُ المشتركين وحدَها.</summary>
        internal static bool IsDue(int cycle, RadioDevice device, RadioTelemetryOptions options)
        {
            var every = string.Equals(device.Kind, "CPE", StringComparison.OrdinalIgnoreCase)
                ? Math.Max(1, options.CpeEveryCycles)
                : 1;
            return (Math.Max(1, cycle) - 1) % every == 0;
        }

        internal async Task<int> StoreAsync(List<RadioControlService.RadioCycleRead> reads, DateTime now,
            CancellationToken ct)
        {
            var samples = reads
                .Where(r => r.Outcome != "Skipped")
                .Select(r => ToSample(r, now))
                .ToList();
            if (samples.Count == 0) return 0;

            // الفهرسُ الفريدُ (بطاقةٌ، لحظةٌ) يرفضُ التكرار، والمرفوضُ استثناءٌ يُسقط
            // الدورةَ كلَّها: السؤالُ عمّا سبقَ حفظهُ يجعلُ إعادةَ الدورةِ بلا أثر.
            var ids = samples.Select(s => s.DeviceId).Distinct().ToList();
            var clashes = (await _context.RadioMetricSamples.AsNoTracking()
                .Where(s => s.SampledAt == now && ids.Contains(s.DeviceId))
                .Select(s => s.DeviceId).ToListAsync(ct)).ToHashSet();

            foreach (var s in samples.Where(s => !clashes.Contains(s.DeviceId)))
                _context.RadioMetricSamples.Add(s);

            await _context.SaveChangesAsync(ct);
            return samples.Count - samples.Count(s => clashes.Contains(s.DeviceId));
        }

        /// <summary>
        /// صورةُ السؤالِ سطراً في التاريخ: الناجحُ يحملُ أرقامَهُ كما جاءت، والساقطُ
        /// يحملُ جنسَ العطلِ لا نصَّه — العنوانُ والرسالةُ ليسا مكانهما جدولٌ بملايينِ الأسطر.
        /// </summary>
        internal static RadioMetricSample ToSample(RadioControlService.RadioCycleRead read, DateTime now)
        {
            var sample = new RadioMetricSample
            {
                DeviceId = read.DeviceId,
                SampledAt = now,
                Outcome = read.Outcome,
                IsUp = read.Outcome == "Read",
                ErrorKind = read.Outcome == "Read" ? null : read.ErrorKind,
                DurationMs = read.DurationMs,
                Source = "Telemetry"
            };

            var s = read.Settings;
            if (s == null) return sample;

            sample.RadioEnabled = s.RadioEnabled;
            sample.FrequencyMHz = s.FrequencyMHz;
            sample.ChannelWidthMHz = s.ChannelWidthMHz;
            sample.TxPowerDbm = s.TxPowerDbm;
            sample.SignalDbm = s.SignalDbm;
            sample.NoiseDbm = s.NoiseDbm;
            sample.SnrDb = s.SnrDb;
            sample.TxMbps = s.TxRateMbps;
            sample.RxMbps = s.RxRateMbps;
            sample.ConnectedClients = s.ConnectedClients;
            sample.CpuLoadPercent = s.CpuLoadPercent;
            sample.MemoryUsedPercent = s.MemoryUsedPercent;
            sample.UptimeSeconds = s.UptimeSeconds;
            sample.TrafficInBytes = s.TrafficInBytes;
            sample.TrafficOutBytes = s.TrafficOutBytes;

            if (!string.IsNullOrWhiteSpace(s.Firmware))
                sample.Firmware = s.Firmware.Length > 64 ? s.Firmware.Substring(0, 64) : s.Firmware.Trim();

            return sample;
        }

        // =========================================================
        // الاحتفاظ
        // =========================================================

        /// <summary>
        /// يحذفُ ما تجاوزَ عمرَهُ المحددَ بدُفعاتٍ صغيرة. الحذفُ الكبيرُ مرةً واحدةً يقفلُ
        /// الجدولَ ويُطيلَ المعاملة، فسطورٌ بألفينِ كلَّ مرةٍ تكسرُ الظهرَ بلا قفل.
        /// </summary>
        public async Task<(int Samples, int Alerts)> TrimAsync(CancellationToken ct)
        {
            var sampleCut = DateTime.Now.AddDays(-Math.Clamp(_options.SampleRetentionDays, 1, 3650));
            var alertCut = DateTime.Now.AddDays(-Math.Clamp(_options.ClosedAlertRetentionDays, 1, 3650));

            var samples = await DeleteInBatchesAsync(
                "DELETE FROM RadioMetricSamples WHERE SampledAt < {0} LIMIT {1}", sampleCut, ct);
            var alerts = await DeleteInBatchesAsync(
                "DELETE FROM RadioAlerts WHERE Status = 'Closed' AND ClosedAt IS NOT NULL AND ClosedAt < {0} LIMIT {1}",
                alertCut, ct);

            if (samples > 0 || alerts > 0)
                _logger.LogInformation("احتفاظُ القياسات: حُذف {Samples} عيّنةٌ و{Alerts} تنبيهاً مغلقاً",
                    samples, alerts);

            return (samples, alerts);
        }

        private async Task<int> DeleteInBatchesAsync(string sql, DateTime cut, CancellationToken ct)
        {
            var batch = Math.Clamp(_options.DeleteBatchSize, 100, 20000);
            var maxBatches = Math.Clamp(_options.TrimMaxBatches, 1, 500);
            var removed = 0;

            for (var i = 0; i < maxBatches; i++)
            {
                ct.ThrowIfCancellationRequested();
                var hit = await _context.Database.ExecuteSqlRawAsync(sql, new object[] { cut, batch }, ct);
                removed += hit;
                if (hit < batch) break;
            }

            return removed;
        }

        // =========================================================
        // التلخيصُ على البطاقة
        // =========================================================

        /// <summary>
        /// يثبتُ على البطاقةِ ما يقرأُهُ المشغّلُ قبلَ أن يفتحَ المنحنى: توفّرُ ثلاثينَ يوماً
        /// وآخرُ صعودٍ وآخرُ هبوطٍ وعددُ الانقطاعاتِ التي بدأت في النافذة. بطاقةٌ لم تُسألْ قطّ
        /// تبقى أرقامُها فارغةً، لا صفراً ولا مئة.
        /// </summary>
        public async Task<int> RollupAsync(CancellationToken ct)
        {
            var cut = DateTime.Now.AddDays(-Math.Clamp(_options.SampleRetentionDays, 1, 3650));

            // «يلزمُ إعداد» سؤالٌ لم يُطرَحْ على الهواء، فلا يدخلُ حسابَ التوفّر:
            // بطاقةٌ لم تُجهَّز ليست خارجةً، بل مجهولة.
            var asked = _context.RadioMetricSamples.Where(s => s.SampledAt >= cut && s.Outcome != "NeedsConfig");

            var stats = await asked
                .GroupBy(s => s.DeviceId)
                .Select(g => new { DeviceId = g.Key, Asked = g.Count(), Up = g.Count(x => x.IsUp) })
                .ToListAsync(ct);

            var upSince = await asked.Where(s => s.IsUp)
                .GroupBy(s => s.DeviceId)
                .Select(g => new { DeviceId = g.Key, At = g.Max(x => x.SampledAt) })
                .ToListAsync(ct);

            var downSince = await asked.Where(s => !s.IsUp)
                .GroupBy(s => s.DeviceId)
                .Select(g => new { DeviceId = g.Key, At = g.Max(x => x.SampledAt) })
                .ToListAsync(ct);

            if (stats.Count == 0) return 0;

            var deviceIds = stats.Select(s => s.DeviceId).ToList();
            var devices = await _context.RadioDevices
                .Where(d => deviceIds.Contains(d.Id))
                .ToListAsync(ct);

            var upMap = upSince.ToDictionary(x => x.DeviceId, x => (DateTime?)x.At);
            var downMap = downSince.ToDictionary(x => x.DeviceId, x => (DateTime?)x.At);
            var statMap = stats.ToDictionary(x => x.DeviceId, x => x);
            var outageMap = await OutagesAsync(cut, ct);

            foreach (var d in devices)
            {
                if (!statMap.TryGetValue(d.Id, out var st) || st.Asked == 0) continue;
                d.Availability30d = Math.Round(st.Up * 100.0 / st.Asked, 1);
                d.LastUpAt = upMap.GetValueOrDefault(d.Id);
                d.LastDownAt = downMap.GetValueOrDefault(d.Id);
                d.Outages30d = outageMap.GetValueOrDefault(d.Id);
                d.UpdatedAt = DateTime.Now;
            }

            await _context.SaveChangesAsync(ct);
            return devices.Count;
        }

        /// <summary>
        /// انقطاعٌ يبدأ داخلَ النافذة: عيّنةٌ هابطةٌ يسبقُها صاعدةٌ مباشرةً على البطاقةِ نفسِها.
        /// السؤالُ عن «كم مرةً انقطعت» لا عن «كم عيّنةً هابطة»، لأنَّ انقطاعاً طويلاً بساعتينِ
        /// ثمانيةُ أسطرٍ في التاريخِ انقطاعٌ واحدٌ في الميدان. ما يبقَى صفراً في بطاقةٍ لم
        /// يَسبِقْ هبوطُها صعودٌ داخلَ النافذةِ صادقٌ: انقطاعٌ بدأَ قبلَها لا يُرى من هنا.
        /// </summary>
        private async Task<Dictionary<int, int>> OutagesAsync(DateTime cut, CancellationToken ct)
        {
            var map = new Dictionary<int, int>();
            var connection = _context.Database.GetDbConnection();

            await _context.Database.OpenConnectionAsync(ct);
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = @"
                    SELECT DeviceId, COUNT(*) AS Starts
                    FROM (
                        SELECT DeviceId, IsUp,
                               LAG(IsUp) OVER (PARTITION BY DeviceId ORDER BY SampledAt) AS Previous
                        FROM RadioMetricSamples
                        WHERE SampledAt >= @cut AND Outcome <> 'NeedsConfig'
                    ) AS runs
                    WHERE IsUp = 0 AND Previous = 1
                    GROUP BY DeviceId";

                var parameter = command.CreateParameter();
                parameter.ParameterName = "cut";
                parameter.Value = cut;
                command.Parameters.Add(parameter);

                using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    map[reader.GetInt32(0)] = Convert.ToInt32(reader.GetValue(1));
            }
            finally
            {
                await _context.Database.CloseConnectionAsync();
            }

            return map;
        }

        // =========================================================
        // السلاسلُ الزمنية
        // =========================================================

        /// <summary>
        /// نافذةٌ بسِعتها: ساعةٌ بدقيقةٍ، يومٌ بربعِ ساعة، أسبوعٌ بساعتين، شهرٌ بيوم.
        /// السعةُ هي ما يمنعُ الشاشةَ تطلبُ مئةَ ألفِ نقطةٍ لرسمِها على عرضٍ محدود.
        /// </summary>
        internal static (DateTime From, int StepMinutes) ResolveWindow(string window, DateTime now)
        {
            switch ((window ?? "24h").Trim().ToLowerInvariant())
            {
                case "1h": return (now.AddHours(-1), 1);
                case "7d": return (now.AddDays(-7), 120);
                case "30d": return (now.AddDays(-30), 1440);
                default: return (now.AddDays(-1), 15);
            }
        }

        public async Task<RadioSeriesResponse> SeriesAsync(int deviceId, string window, CancellationToken ct)
        {
            var now = DateTime.Now;
            var (from, step) = ResolveWindow(window, now);

            var device = await _context.RadioDevices.AsNoTracking()
                .Where(d => d.Id == deviceId).Select(d => new { d.Name }).SingleOrDefaultAsync(ct);

            var rows = await _context.RadioMetricSamples.AsNoTracking()
                .Where(s => s.DeviceId == deviceId && s.SampledAt >= from && s.SampledAt <= now)
                .OrderBy(s => s.SampledAt)
                .ToListAsync(ct);

            var points = Bucketize(rows, from, now, step);

            return new RadioSeriesResponse
            {
                DeviceId = deviceId,
                DeviceName = device?.Name,
                Window = string.IsNullOrWhiteSpace(window) ? "24h" : window.Trim().ToLowerInvariant(),
                From = from,
                To = now,
                StepMinutes = step,
                Samples = rows.Count,
                EmptyBuckets = points.Count(p => p.Samples == 0),
                Points = points
            };
        }

        /// <summary>
        /// تجميعُ العيّنات في دلاءَ متساوية: المتوسطُ للمنحنياتِ لأنّ قناةً تهتزُّ كلَّ ثانيةٍ
        /// لا تُقرأ في مئةِ نقطة، والقمةُ للزحمة لأنّ الذروةَ هي ما يُخطَّط له.
        /// </summary>
        internal static List<RadioSeriesPoint> Bucketize(List<RadioMetricSample> rows, DateTime from,
            DateTime to, int stepMinutes)
        {
            var step = TimeSpan.FromMinutes(Math.Max(1, stepMinutes));
            var points = new List<RadioSeriesPoint>();
            var byBucket = rows
                .GroupBy(r => BucketStart(r.SampledAt, from, step))
                .ToDictionary(g => g.Key, g => g.ToList());

            for (var start = from; start <= to; start += step)
            {
                var bucket = new RadioSeriesPoint { At = start };
                if (byBucket.TryGetValue(start, out var hit) && hit.Count > 0)
                {
                    var asked = hit.Where(s => s.Outcome != "NeedsConfig").ToList();
                    bucket.Samples = hit.Count;
                    bucket.IsUp = asked.Count == 0 ? (bool?)null : asked.Any(s => s.IsUp);
                    bucket.SignalDbm = Avg(hit.Select(s => s.SignalDbm));
                    bucket.NoiseDbm = Avg(hit.Select(s => s.NoiseDbm));
                    bucket.SnrDb = Avg(hit.Select(s => s.SnrDb));
                    bucket.TxMbps = Avg(hit.Select(s => s.TxMbps));
                    bucket.RxMbps = Avg(hit.Select(s => s.RxMbps));
                    bucket.CpuLoadPercent = Avg(hit.Select(s => s.CpuLoadPercent));
                    bucket.MemoryUsedPercent = Avg(hit.Select(s => s.MemoryUsedPercent));
                    bucket.LatencyMs = Avg(hit.Select(s => s.DurationMs == null ? (double?)null : s.DurationMs.Value));
                    // أعلىُ ما أُجيبَ في الدلو، لا أعلىُ ما افترضنا: صفرةُ المجموعِ الفارغِ
                    // كانت تقولُ «لا مشتركين» لعلبةٍ لم تُجِبْ قطّ، والخبَرانِ مختلفان.
                    var clients = hit.Select(s => s.ConnectedClients)
                        .Where(v => v != null).Select(v => v.Value).ToList();
                    bucket.ConnectedClients = clients.Count > 0 ? clients.Max() : (int?)null;
                    if (hit.All(s => s.Outcome == "NeedsConfig")) bucket.ConnectedClients = null;

                    // الإعدادُ الحيُّ يُقرأُ من آخرِ عيّنةٍ لا من متوسطِها: قناةٌ تبدّلت في
                    // منتصفِ الدلو ليست «5180.5 ميغاهرتز»، ومتوسّطُ العدّادِ رقمٌ لا معنى له.
                    var ordered = hit.OrderBy(s => s.SampledAt).ToList();
                    bucket.UptimeSeconds = Last(ordered.Select(s => s.UptimeSeconds));
                    bucket.TxPowerDbm = Last(ordered.Select(s => s.TxPowerDbm));
                    bucket.FrequencyMHz = Last(ordered.Select(s => s.FrequencyMHz));
                    bucket.ChannelWidthMHz = Last(ordered.Select(s => s.ChannelWidthMHz));
                    bucket.TrafficInBytes = Carried(ordered.Select(s => s.TrafficInBytes));
                    bucket.TrafficOutBytes = Carried(ordered.Select(s => s.TrafficOutBytes));
                }
                points.Add(bucket);
            }

            return points;
        }

        /// <summary>بدايةُ الدلو: أقربُ حدودٍ لا تتجاوزُ العيّنة، بلا منزلقَ توقيتٍ ولا تحويل.</summary>
        internal static DateTime BucketStart(DateTime at, DateTime from, TimeSpan step)
        {
            var ticks = step.Ticks;
            var offset = at.Ticks - from.Ticks;
            if (offset < 0) offset = 0;
            return new DateTime(from.Ticks + offset / ticks * ticks, at.Kind);
        }

        /// <summary>الفارغُ يسقطُ من المتوسط لا فيه: «لم يُجَب» لا يعني «صفر».</summary>
        private static double? Avg(IEnumerable<double?> values)
        {
            var list = values.Where(v => v != null).Select(v => v.Value).ToList();
            return list.Count == 0 ? null : Math.Round(list.Average(), 1);
        }

        /// <summary>آخرُ جوابٍ في الدلو: الإعدادُ الحيُّ لا متوسّطُ ما تبدّل.</summary>
        private static long? Last(IEnumerable<long?> values) => values.LastOrDefault(v => v != null);

        private static int? Last(IEnumerable<int?> values) => values.LastOrDefault(v => v != null);

        /// <summary>
        /// المرورُ داخلَ الدلو: مجموعُ الخطواتِ الموجبةِ بينَ عيّنتَين، ولا يمتدُّ الحسابُ
        /// إلى الدلوِ السابق لأنَّ الفجوةَ بينَ جولتَينِ صمتٌ لا حمل. عيّنةٌ واحدةٌ جوابُها
        /// فراغٌ لا صفر، وعدّادٌ ارتدَّ إلى الأولِ إعادةُ تشغيلٍ تُتَّخَذُ قاعدتُها الجديدةُ
        /// رقماً ولا تُجمَعُ خطوتُها سالبة.
        /// </summary>
        private static long? Carried(IEnumerable<long?> ordered)
        {
            long? prev = null;
            long sum = 0;
            var stepped = false;

            foreach (var value in ordered)
            {
                if (value == null) continue;
                if (prev != null)
                {
                    stepped = true;
                    if (value.Value > prev.Value) sum += value.Value - prev.Value;
                }
                prev = value;
            }

            return stepped ? sum : (long?)null;
        }

        // =========================================================
        // الحالة
        // =========================================================

        public async Task<RadioTelemetryStatusResponse> StatusAsync(CancellationToken ct)
        {
            // أقدمُ عيّنةٍ وأحدثُها وعددها تُقرأُ من مسحةٍ واحدةٍ على فهرسِ التوقيت:
            // ثلاثُ دوراتٍ على الجدولِ نفسِه كانت تُعيدُ مسحَ الفهرسِ كلَّ مرة، وشاشةُ
            // التاريخِ تفتحُ بها لا بجولةِ قياسٍ جديدة.
            var span = await _context.RadioMetricSamples.AsNoTracking()
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Oldest = g.Min(s => (DateTime?)s.SampledAt),
                    Newest = g.Max(s => (DateTime?)s.SampledAt),
                    Stored = (long)g.Count(),
                })
                .FirstOrDefaultAsync(ct);

            // خمسةُ أعمدةٍ قليلةِ العرضٍ تكفي: الأعمدةُ الثقيلةُ (لقطةُ الإعداداتِ وما يُرافقُها)
            // لا تسكنُ بطاقةَ الحالة، وحملُ صفٍّ كاملٍ لكلِّ بطاقةٍ ثمنُهُ ما لا تُظهرُهُ الشاشة.
            var devices = await _context.RadioDevices.AsNoTracking()
                .Select(d => new EligibilityRow(d.Id, d.ManagementIp, d.Lifecycle, d.TowerSiteId,
                    d.TelemetryReadAt, d.LastError))
                .ToListAsync(ct);

            var eligible = devices.Count(d => IsEligibleRow(d, _options));
            var lastCycle = devices.Where(d => IsEligibleRow(d, _options)).Select(d => d.TelemetryReadAt).Max();

            // السببُ إن كانَ فشلٌ لا إيقافٌ: العمودُ يُمحى عندَ أولِ قراءةٍ تنجح، فما بقيَ فيهِ
            // نصٌّ جوابُ العلبةِ لا تخمينُ اللوحةِ — و«متوقفٌ» بلا سببٍ تُرسلُ ناظراً إلى وصلةٍ سليمة.
            var firstError = devices
                .Where(d => IsEligibleRow(d, _options) && !string.IsNullOrWhiteSpace(d.LastError))
                .OrderBy(d => d.Id)
                .Select(d => d.LastError.Trim())
                .FirstOrDefault();

            var (state, note) = Explain(_options.Enabled, Math.Max(30, _options.IntervalSeconds),
                eligible, lastCycle, firstError, DateTime.Now);

            return new RadioTelemetryStatusResponse
            {
                Enabled = _options.Enabled,
                State = state,
                Note = note,
                SampleError = firstError,
                IntervalSeconds = Math.Max(30, _options.IntervalSeconds),
                SampleRetentionDays = _options.SampleRetentionDays,
                ClosedAlertRetentionDays = _options.ClosedAlertRetentionDays,
                DevicesEligible = eligible,
                StoredSamples = span?.Stored ?? 0L,
                OldestSample = span?.Oldest,
                NewestSample = span?.Newest,
                LastCycleAt = lastCycle
            };
        }

        /// <summary>خمسةُ أحوالٍ لا حالةٌ واحدةٌ تُطلَقُ على الجميعِ «متوقف».</summary>
        internal const string StateOff = "Off";
        internal const string StateNoTarget = "NoTarget";
        internal const string StateNoCycle = "NoCycle";
        internal const string StateStalled = "Stalled";
        internal const string StateRunning = "Running";

        /// <summary>
        /// ما تَعنيهِ الأرقامُ في بطاقةِ الحالةِ بجملةٍ عربيةٍ واحدةٍ. والصمتُ هنا خمسةُ أحوالٍ لا واحدٌ:
        /// مطفوءٌ بقرارِ المالكِ، ومفعولٌ بلا بطاقةٍ في النطاقِ، ومفعولٌ لم تبدأ دورتُهُ، ومفعولٌ
        /// توقّفَتْ دورتُهُ، ويعملُ — والأولُ قرارٌ إداريٌّ لا يُنزَلُ منزلةَ العطلِ، والأخيرُ وحدهُ
        /// يحتاجُ سبباً. السقفُ أربعةُ أمثالِ الدورةِ لأنه أقصى ما يصنعُهُ التراجعُ في العاملِ:
        /// من تجاوزَهُ لا يُنتظَرُ أن يعودَ وحدَهُ.
        /// </summary>
        internal static (string State, string Note) Explain(bool enabled, int intervalSeconds,
            int eligible, DateTime? lastCycle, string sampleError, DateTime now)
        {
            var every = Math.Max(30, intervalSeconds);

            if (!enabled)
                return (StateOff,
                    "مطفوءٌ بإعدادِ المالكِ لا بعطلٍ: Radio:Telemetry:Enabled=false "
                    + "(في البيئة RADIO_TELEMETRY_ENABLED). لا دورةَ قراءةٍ، وما يُعرَضُ هنا عيِّناتٌ "
                    + $"حُفظتْ قبلَ الإطفاءِ؛ وتُستأنَفُ بدورةٍ كلَّ {every} ثانيةً برفْعِ الإعدادِ.");

            if (eligible == 0)
                return (StateNoTarget,
                    "مفعولٌ (Radio:Telemetry:Enabled=true) لكن لا بطاقةَ مؤهَّلةً واحدة: كلُّ البطاقاتِ "
                    + "خارجَ نطاقِ التصفيةِ (Radio:Telemetry:TargetDeviceIds/TargetTowerIds) أو بلا عنوانِ "
                    + "إدارةٍ أو غيرُ معتمدةِ الدورةِ — فلا عيِّناتٍ جديدةٍ متوقَّعةٌ ولا عطلَ يُبحثُ عنهُ.");

            if (!lastCycle.HasValue)
                return (StateNoCycle,
                    $"مفعولٌ وفي نطاقِهِ {eligible} بطاقةً مؤهَّلةً، لكن لم تُختَمْ دورةٌ بعدُ على أيٍّ منها "
                    + $"(الدورةُ كلَّ {every} ثانيةً) — انتظرْ جولةً أولى، أو اقرأْ سطرَ الجامعِ في سجلِّ الخدمةِ.");

            var silence = now - lastCycle.Value;
            if (silence > TimeSpan.FromSeconds(every * 4L))
                return (StateStalled,
                    $"مفعولٌ لكن الجولةَ ساكتةٌ منذَ {Shown(silence)} (آخرُ قراءةٍ ناجحةٍ "
                    + $"{lastCycle.Value:yyyy-MM-dd HH:mm}، والدورةُ كلَّ {every} ثانيةً)"
                    + (string.IsNullOrWhiteSpace(sampleError)
                        ? " — لا جوابَ خطأٍ محفوظٌ على بطاقةٍ مؤهَّلةٍ، فالحالُ انتظارٌ لا رفضٌ."
                        : $" — وآخرُ جوابٍ من البطاقاتِ: «{sampleError}»."));

            return (StateRunning,
                $"يعملُ: آخرُ جولةٍ {lastCycle.Value:yyyy-MM-dd HH:mm} (قبلَ {Shown(silence)})، "
                + $"وفي نطاقِهِ {eligible} بطاقةً مؤهَّلةً، والدورةُ كلَّ {every} ثانيةً."
                + (string.IsNullOrWhiteSpace(sampleError)
                    ? ""
                    : $" وبطاقةٌ أو أكثرُ آخرُ جوابِها: «{sampleError}»."));
        }

        /// <summary>طولُ الصمتِ بصيغةٍ لا تُخطِئُ الناظرَ ساعةً بيومٍ.</summary>
        private static string Shown(TimeSpan span)
            => span.TotalHours < 1
                ? $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} دقيقةً"
                : span.TotalDays < 2
                    ? $"{Math.Round(span.TotalHours)} ساعةً"
                    : $"{(int)Math.Round(span.TotalDays)} يوماً";

        /// <summary>خمسةُ أعمدةٍ من البطاقةِ تكفي لسؤالِ الحالة: ما عداها لا يُقرأُ هنا.</summary>
        internal record EligibilityRow(int Id, string ManagementIp, string Lifecycle,
            int? TowerSiteId, DateTime? TelemetryReadAt, string LastError);

        /// <summary>
        /// القاعدةُ نفسُها على الصفِّ الخفيفِ الذي تُرجعُهُ بطاقةُ الحالة: لا نسختانِ تتباعَدانِ
        /// بين ما تَعُدُّهُ الشاشةُ وما تسألُهُ الدورة.
        /// </summary>
        internal static bool IsEligibleRow(EligibilityRow row, RadioTelemetryOptions options)
        {
            if (row == null) return false;
            if (string.IsNullOrWhiteSpace(row.ManagementIp)) return false;
            if (string.Equals(row.Lifecycle, "Rejected", StringComparison.OrdinalIgnoreCase)) return false;
            if (!options.IncludePending
                && !string.Equals(row.Lifecycle, "Approved", StringComparison.OrdinalIgnoreCase)) return false;
            return (options.TargetDeviceIds.Length == 0 && options.TargetTowerIds.Length == 0)
                || options.TargetDeviceIds.Contains(row.Id)
                || (row.TowerSiteId.HasValue && options.TargetTowerIds.Contains(row.TowerSiteId.Value));
        }
    }
}
