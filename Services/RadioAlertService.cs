#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// محرّكُ التنبيهات: قواعدٌ موصوفةٌ لا كودٌ مكتوب، وعيّناتٌ متتاليةٌ لا عيّنةٌ واحدة.
    ///
    /// الفرقُ بين جرسٍ يُطفِيءُ نفسَه كلَّ خمسِ دقائق وجرسٍ يُعلنُ عطباً هو كلمة «متتالية»:
    /// عيّنةٌ خارجَ الحدِّ اهتزازُ قناةٍ عابر، والثلاثُ المتتالياتُ قرار. ولهذا يقرأُ المحرّكُ
    /// تاريخَ القياساتِ ولا يسألُ العلَبَ شيئاً — لا كتابةَ على الهواء هنا إطلاقاً.
    ///
    /// التنبيهُ الحيُّ واحدٌ للجهازِ والقاعدةِ معاً (ActiveKey الفريد)، والاعترافُ حالةٌ لا حذف،
    /// والإغلاقُ إمّا تعافٍ بشاهدٍ أو قرارُ مشغّلٍ يُنسَبُ لصاحبِه. غيابُ البيانات ليس تعافياً:
    /// بطاقةٌ سكتت لا ترجعُ إلى قائمةِ الأحياءِ بحُكمٍ من صمتِها.
    /// </summary>
    public class RadioAlertService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<RadioAlertService> _logger;

        /// <summary>
        /// تعديلٌ على معرّفٍ لا صفَّ له: الحالةُ «غيرُ موجود» لا «طلبٌ سيّئ» ولا إنشاءٌ
        /// جديدٌ برسالةِ نجاحٍ، لأنَّ الشاشةَ التي أُرسلَت لها تُغلقُ النافذةَ وتُحدِّثُ
        /// القائمةَ بدلَ أن تكتشفَ قاعدةً لم تطلبْها.
        /// </summary>
        public sealed class RadioAlertRuleMissingException : InvalidOperationException
        {
            public int RequestedId { get; }

            public RadioAlertRuleMissingException(int requestedId) : base(
                "لا قاعدةَ تنبيهٍ بالمعرّفِ " + requestedId) => RequestedId = requestedId;
        }

        /// <summary>
        /// نافذةُ القراءةِ بالساعات: تتّسعُ لمئتينِ وأربعٍ وعشرينَ دورةً بفاصلِ خمسِ دقائقَ ولا
        /// تُحمّلُ المحرّكَ شهراً من الأسطرِ لسؤالٍ عن الآن. قاعدةٌ تطلبُ عيّناتٍ أكثرَ مما في
        /// النافذةِ لا تُطلَق: الرقمُ المفقودُ جهلٌ، والجهلُ لا يقرعُ جرساً.
        /// </summary>
        internal const int LookbackHours = 48;

        internal static readonly string[] KnownMetrics =
            { "signal", "noise", "snr", "cpu", "memory", "unreachable", "availability",
              "tx", "rx", "clients", "uptime", "latency", "firmware" };

        private static readonly Dictionary<string, string> Units = new()
        {
            ["signal"] = "ديسيبل",
            ["noise"] = "ديسيبل",
            ["snr"] = "ديسيبل",
            ["cpu"] = "بالمئة",
            ["memory"] = "بالمئة",
            ["unreachable"] = "سؤالاً بلا جواب",
            ["availability"] = "بالمئة",
            ["tx"] = "ميغابت/ث",
            ["rx"] = "ميغابت/ث",
            ["clients"] = "جهازاً",
            ["uptime"] = "ثانيةً منذ الإقلاع",
            ["latency"] = "ميلي ثانية",
            ["firmware"] = "خارجَ المرجع"
        };

        public RadioAlertService(AppDbContext context, ILogger<RadioAlertService> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>حصيلةُ جولةِ تقييمٍ واحدة: كم فُتِحَ وكم أُغلِق، فلا يُحسَبُ الصمتُ عملاً.</summary>
        public sealed class RadioAlertRunSummary
        {
            public int Rules { get; set; }
            public int Evaluated { get; set; }
            public int Opened { get; set; }
            public int Updated { get; set; }
            public int Closed { get; set; }
        }

        // =========================================================
        // التقييم
        // =========================================================

        /// <summary>
        /// جولةُ تقييمٍ على كلِّ قاعدةٍ مفعّلة: لا سؤالَ إلى الهواء، وكلُّ حكمٍ على ما حُفِظَ
        /// في تاريخِ القياسات. البطاقةُ التي لم تُسألْ في النافذةِ لا يُفتَحُ لها ولا يُغلَق.
        /// </summary>
        public async Task<RadioAlertRunSummary> EvaluateAsync(CancellationToken ct)
        {
            var rules = await _context.RadioAlertRules.AsNoTracking()
                .Where(r => r.Enabled)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            var summary = new RadioAlertRunSummary { Rules = rules.Count };
            if (rules.Count == 0) return summary;

            var from = DateTime.Now.AddHours(-LookbackHours);

            var devices = await _context.RadioDevices.AsNoTracking()
                .Select(d => new DeviceRow
                {
                    Id = d.Id,
                    Name = d.Name,
                    Vendor = d.Vendor,
                    Kind = d.Kind,
                    Availability30d = d.Availability30d,
                    Firmware = d.Firmware,
                    FirmwareBaseline = d.FirmwareBaseline
                })
                .ToListAsync(ct);

            // الأحدثُ أولاً من الاستعلام: السلسلةُ تُقرأُ من الرأس، فلا تُكسَرُ دقيقةٌ جديدةٌ
            // بقديمةٍ بعدها ولا يُحمَلُ الماضي على الحاضر.
            var rows = await _context.RadioMetricSamples.AsNoTracking()
                .Where(s => s.SampledAt >= from)
                .OrderByDescending(s => s.SampledAt)
                .Select(s => new SampleRow
                {
                    DeviceId = s.DeviceId,
                    SampledAt = s.SampledAt,
                    Outcome = s.Outcome,
                    IsUp = s.IsUp,
                    SignalDbm = s.SignalDbm,
                    NoiseDbm = s.NoiseDbm,
                    SnrDb = s.SnrDb,
                    CpuLoadPercent = s.CpuLoadPercent,
                    MemoryUsedPercent = s.MemoryUsedPercent,
                    TxMbps = s.TxMbps,
                    RxMbps = s.RxMbps,
                    ConnectedClients = s.ConnectedClients,
                    UptimeSeconds = s.UptimeSeconds,
                    DurationMs = s.DurationMs
                })
                .ToListAsync(ct);
            var history = rows.GroupBy(s => s.DeviceId).ToDictionary(g => g.Key, g => g.ToList());

            // ما هو حيٌّ الآن: المفتاحُ الفريدُ وحدهُ يعرّفُ الحيَّ، والحكمُ يُقرأُ من القاعدةِ
            // لا من منسوخِها لأن اتجاهَ الحدِّ قد يكونَ المشغّلُ غيّرَهُ بعدَ الفتح.
            var live = (await _context.RadioAlerts
                    .Where(a => a.ActiveKey != null && a.ActiveKey != "")
                    .Select(a => new AlertRow { Id = a.Id, ActiveKey = a.ActiveKey })
                    .ToListAsync(ct))
                .GroupBy(a => a.ActiveKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First());

            var opens = new List<RadioAlert>();
            var updates = new List<AlertRow>();
            var recoveries = new List<AlertRow>();

            foreach (var rule in rules)
            {
                foreach (var device in devices.Where(d => Applies(rule, d.Vendor, d.Kind)))
                {
                    var verdict = Assess(rule, device.Availability30d,
                        history.GetValueOrDefault(device.Id) ?? new List<SampleRow>(), device.FirmwareDrift);
                    if (verdict == null) continue;

                    summary.Evaluated++;
                    var key = ActiveKey(device.Id, rule.Id);
                    var reached = verdict.Streak >= Math.Max(1, rule.ConsecutiveSamples)
                        && Violates(rule.Operator, rule.Threshold, verdict.Value ?? 0);

                    if (reached)
                    {
                        if (live.ContainsKey(key))
                        {
                            updates.Add(new AlertRow
                            {
                                Id = live[key].Id,
                                ActiveKey = key,
                                Streak = verdict.Streak,
                                Observed = verdict.Value,
                                At = verdict.At
                            });
                            summary.Updated++;
                        }
                        else
                        {
                            opens.Add(NewAlert(rule, device.Id, device.Name, verdict, key));
                            summary.Opened++;
                        }
                        continue;
                    }

                    // التعافيُ يحتاجُ شاهداً لا غيابَ دليل: بطاقةٌ لم تُجِبْ لا تُغلقُ تنبيهَها.
                    if (verdict.ProvesRecovery && live.TryGetValue(key, out var open))
                    {
                        recoveries.Add(new AlertRow
                        {
                            Id = open.Id,
                            ActiveKey = key,
                            Streak = verdict.Streak,
                            Observed = verdict.Value,
                            At = verdict.At
                        });
                        summary.Closed++;
                    }
                }
            }

            if (opens.Count > 0) _context.RadioAlerts.AddRange(opens);

            var updateIds = updates.Select(u => u.Id).ToList();
            var recoveryIds = recoveries.Select(r => r.Id).ToList();
            var touched = updateIds.Count + recoveryIds.Count == 0
                ? new List<RadioAlert>()
                : await _context.RadioAlerts.Where(a => updateIds.Contains(a.Id) || recoveryIds.Contains(a.Id)).ToListAsync(ct);

            var now = DateTime.Now;
            var updateMap = updates.ToDictionary(u => u.Id);
            var recoveryMap = recoveries.ToDictionary(r => r.Id);

            foreach (var alert in touched)
            {
                if (updateMap.TryGetValue(alert.Id, out var bump))
                {
                    alert.SampleCount = bump.Streak;
                    alert.LastSeenAt = bump.At == default ? now : bump.At;
                    if (bump.Observed.HasValue) alert.ObservedValue = bump.Observed;
                    continue;
                }

                if (recoveryMap.TryGetValue(alert.Id, out var back))
                {
                    alert.Status = "Closed";
                    alert.CloseReason = "Recovered";
                    alert.ClosedAt = now;
                    alert.SampleCount = back.Streak;
                    alert.LastSeenAt = back.At == default ? now : back.At;
                    if (back.Observed.HasValue) alert.ObservedValue = back.Observed;
                    // المفتاحُ يُفرَّغُ لا الصفُّ يُمحى: الفهرسُ الفريدُ في MySQL يُكرّرُ الفارغَ
                    // بلا حدّ، فيبقى التاريخُ مكدَّساً والحيُّ وحدَه لا يتكرّر.
                    alert.ActiveKey = null;
                }
            }

            await _context.SaveChangesAsync(ct);

            if (summary.Opened > 0 || summary.Closed > 0)
                _logger.LogInformation("تقييمُ التنبيهات: فُتِح {Opened} وأُغلِق {Closed} وحُدِّث {Updated}",
                    summary.Opened, summary.Closed, summary.Updated);

            return summary;
        }

        private sealed class DeviceRow
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Vendor { get; set; }
            public string Kind { get; set; }
            public double? Availability30d { get; set; }
            public string Firmware { get; set; }
            public string FirmwareBaseline { get; set; }

            /// <summary>لا أساسَ موصوفٍ أو لا نسخةٍ مقروءة: لا حكم، لا «مطابق» ولا «منحرف».</summary>
            public bool? FirmwareDrift
                => string.IsNullOrWhiteSpace(FirmwareBaseline) || string.IsNullOrWhiteSpace(Firmware)
                    ? null
                    : !string.Equals(Firmware.Trim(), FirmwareBaseline.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private sealed class AlertRow
        {
            public long Id { get; set; }
            public string ActiveKey { get; set; }
            public int Streak { get; set; }
            public double? Observed { get; set; }
            public DateTime At { get; set; }
        }

        // =========================================================
        // القرار
        // =========================================================

        /// <summary>
        /// ما رأته القاعدةُ الآن: طولُ السلسلةِ المخالفةِ من رأسِ التاريخ، والرقمُ الذي يُعرَضُ
        /// في الشاشة، وهل شاهدُ هذه الجولةِ يثبتُ تعافياً. لا حكمَ بلا عيّنةٍ واحدة.
        /// </summary>
        internal sealed class Verdict
        {
            public int Streak { get; set; }
            public double? Value { get; set; }
            public DateTime At { get; set; }
            public bool ProvesRecovery { get; set; }
        }

        /// <summary>
        /// المنطقُ خالصٌ بلا قاعدةٍ ولا سياق: سطرٌ هنا يُثبتُ أنَّ ثلاثَ عيّناتٍ تحتَ الحدِّ
        /// تُفتَحُ واثنتانِ لا تُفتحان، وأنَّ الصمتَ لا يُغلِقُ ما فتحَهُ الجواب.
        /// </summary>
        internal static Verdict Assess(RadioAlertRule rule, double? availability, List<SampleRow> newestFirst,
            bool? firmwareDrift = null)
        {
            if (rule == null) return null;
            var metric = (rule.Metric ?? "").Trim().ToLowerInvariant();

            if (metric == "availability")
            {
                if (availability == null) return null;
                var clean = !Violates(rule.Operator, rule.Threshold, availability.Value);
                return new Verdict
                {
                    Streak = 1,
                    Value = availability,
                    At = DateTime.Now,
                    ProvesRecovery = clean
                };
            }

            // النسخةُ خارجَ مرجعِ الأسطولِ حالةٌ على البطاقةِ لا عيّنةٌ في التاريخ: تُقاسُ
            // مرةً واحدة، والاتجاهُ فيها «> ٠» لأنَّ الصفرَ هو التوفيقُ والواحدَ هو الانحراف.
            // بلا مرجعٍ موصوفٍ لا حكمَ إطلاقاً — المقارنةُ مع فراغٍ تفتحُ جرساً لكلِّ بطاقة.
            if (metric == "firmware")
            {
                if (firmwareDrift == null) return null;
                return new Verdict
                {
                    Streak = 1,
                    Value = firmwareDrift.Value ? 1d : 0d,
                    At = DateTime.Now,
                    ProvesRecovery = !firmwareDrift.Value
                };
            }

            if (newestFirst == null || newestFirst.Count == 0) return null;

            // «يلزمُ إعداد» سؤالٌ لم يُطرَحْ على الهواء: لا يقطعُ سلسلةً ولا يبني واحدة.
            var asked = newestFirst
                .Where(s => !string.Equals(s.Outcome, "NeedsConfig", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (asked.Count == 0) return null;

            var streak = 0;
            foreach (var sample in asked)
            {
                if (!Supports(metric, rule, sample)) break;
                streak++;
            }

            var newest = asked[0];
            var newestValue = Measure(metric, newest);
            if (newestValue == null && metric != "unreachable") return null;

            return new Verdict
            {
                Streak = streak,
                Value = metric == "unreachable" ? streak : newestValue,
                At = newest.SampledAt,
                ProvesRecovery = !Supports(metric, rule, newest)
            };
        }

        /// <summary>
        /// الحدُّ بلا اتجاهٍ لا يعني شيئاً: ستٌّ وأربعون ديسيبل جيّدٌ وسيّئٌ معاً. الاتجاهُ
        /// جزءٌ من القاعدةِ لا من العرض، والفارغُ يُقرأُ «أقلُّ من» كما بذرَها النظام.
        /// </summary>
        internal static bool Violates(string op, double threshold, double value)
            => string.Equals((op ?? "<").Trim(), ">", StringComparison.Ordinal)
                ? value > threshold
                : value < threshold;

        /// <summary>هل تُحسَبُ هذه العيّنةُ في السلسلة؟ الصمتُ هنا جوابٌ، والفراغُ رقمٌ مجهول.</summary>
        internal static bool Supports(string metric, RadioAlertRule rule, SampleRow sample)
        {
            if (sample == null) return false;
            if (metric == "unreachable") return !sample.IsUp;
            var value = Measure(metric, sample);
            return value != null && Violates(rule.Operator, rule.Threshold, value.Value);
        }

        internal static double? Measure(string metric, SampleRow sample)
        {
            if (sample == null) return null;
            switch ((metric ?? "").Trim().ToLowerInvariant())
            {
                case "signal": return sample.SignalDbm;
                case "noise": return sample.NoiseDbm;
                case "snr": return sample.SnrDb;
                case "cpu": return sample.CpuLoadPercent;
                case "memory": return sample.MemoryUsedPercent;
                case "tx": return sample.TxMbps;
                case "rx": return sample.RxMbps;
                case "clients": return sample.ConnectedClients;
                case "uptime": return sample.UptimeSeconds;
                case "latency": return sample.DurationMs;
                // الجوابُ صفرٌ والسكتةُ واحد: «لم يُجِب» هو القياسُ هنا لا وصفٌ له.
                case "unreachable": return sample.IsUp ? 0d : 1d;
                default: return null;
            }
        }

        /// <summary>الفارغُ يشملُ كلَّ المشغّلينَ والأشكال: عتبةُ الضجيجِ عند مصنعٍ ليست عند آخر.</summary>
        internal static bool Applies(RadioAlertRule rule, string vendor, string kind)
        {
            if (!string.IsNullOrWhiteSpace(rule.VendorScope)
                && !string.Equals(rule.VendorScope.Trim(), (vendor ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(rule.KindScope)
                && !string.Equals(rule.KindScope.Trim(), (kind ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        internal static string ActiveKey(int deviceId, int ruleId) => $"{deviceId}|{ruleId}";

        internal sealed class SampleRow
        {
            public int DeviceId { get; set; }
            public DateTime SampledAt { get; set; }
            public string Outcome { get; set; }
            public bool IsUp { get; set; }
            public double? SignalDbm { get; set; }
            public double? NoiseDbm { get; set; }
            public double? SnrDb { get; set; }
            public double? CpuLoadPercent { get; set; }
            public double? MemoryUsedPercent { get; set; }
            public double? TxMbps { get; set; }
            public double? RxMbps { get; set; }
            public int? ConnectedClients { get; set; }
            public long? UptimeSeconds { get; set; }
            public int? DurationMs { get; set; }
        }

        private static RadioAlert NewAlert(RadioAlertRule rule, int deviceId, string deviceName,
            Verdict verdict, string key)
        {
            var now = DateTime.Now;
            return new RadioAlert
            {
                DeviceId = deviceId,
                RuleId = rule.Id,
                RuleName = rule.Name,
                Kind = rule.Metric,
                Severity = rule.Severity,
                Status = "Open",
                Title = $"{deviceName}: {rule.Name}",
                Details = Describe(rule, verdict),
                ObservedValue = verdict.Value,
                Threshold = rule.Threshold,
                SampleCount = verdict.Streak,
                ActiveKey = key,
                StartedAt = now,
                LastSeenAt = verdict.At == default ? now : verdict.At
            };
        }

        /// <summary>
        /// الشاهدُ مكتوبٌ لا مُخَمَّن: الرقمُ المخالِفُ والحدُّ وعددُ العيناتِ المتتالية، لأن من
        /// يُطفِئُ القاعدةَ بعدَ سنةٍ يسألُ عن هذه الثلاثةِ قبلَ أن يلمسَ شيئاً.
        /// </summary>
        internal static string Describe(RadioAlertRule rule, Verdict verdict)
        {
            var unit = Units.GetValueOrDefault((rule.Metric ?? "").Trim().ToLowerInvariant(), "");
            var observed = verdict.Value.HasValue ? verdict.Value.Value.ToString("0.##") : "لا رقم";
            var read = string.Equals((rule.Operator ?? "<").Trim(), ">", StringComparison.Ordinal) ? "فوقَ" : "تحتَ";
            return $"{verdict.Streak} عيّناتٍ متتاليةٍ عند {observed} {unit}، والحدُّ {read} {rule.Threshold:0.##}.";
        }

        // =========================================================
        // الحياةُ اليومية: قائمة، اعتراف، إغلاق
        // =========================================================

        /// <summary>
        /// «الحيُّ» هو الافتراضُ لا «المفتوحُ» وحدَه: المنبّهُ المعترفُ به ما زال عطباً، وسكتَ
        /// الجرسُ لأن أحداً رآه لا لأن الهواءَ رجَع.
        /// </summary>
        public async Task<List<RadioAlertResponse>> ListAsync(string status, int? deviceId, int limit,
            CancellationToken ct)
        {
            var wanted = (status ?? "live").Trim().ToLowerInvariant();

            var query = _context.RadioAlerts.AsNoTracking();
            if (deviceId.HasValue) query = query.Where(a => a.DeviceId == deviceId.Value);

            query = wanted switch
            {
                "closed" => query.Where(a => a.Status == "Closed"),
                "acknowledged" => query.Where(a => a.Status == "Acknowledged"),
                "open" => query.Where(a => a.Status == "Open"),
                _ => query.Where(a => a.Status == "Open" || a.Status == "Acknowledged")
            };

            return await query
                .OrderByDescending(a => a.Severity == "critical")
                .ThenByDescending(a => a.LastSeenAt)
                .Take(Math.Clamp(limit, 1, 500))
                .Select(a => new RadioAlertResponse
                {
                    Id = a.Id,
                    DeviceId = a.DeviceId,
                    DeviceName = a.Device.Name,
                    RuleId = a.RuleId,
                    RuleName = a.RuleName,
                    Kind = a.Kind,
                    Severity = a.Severity,
                    Status = a.Status,
                    Title = a.Title,
                    Details = a.Details,
                    ObservedValue = a.ObservedValue,
                    Threshold = a.Threshold,
                    SampleCount = a.SampleCount,
                    StartedAt = a.StartedAt,
                    LastSeenAt = a.LastSeenAt,
                    AcknowledgedAt = a.AcknowledgedAt,
                    AcknowledgedByUserId = a.AcknowledgedByUserId,
                    ClosedAt = a.ClosedAt,
                    CloseReason = a.CloseReason
                })
                .ToListAsync(ct);
        }

        /// <summary>
        /// الاعترافُ إطفاءُ الجرسِ لا إنكارُ العطل: يبقى السطرُ حيّاً في القائمةِ بفارقِ أنه
        /// معروفٌ ومَن أطفَأَه، ولا يفتحُ توأمٌ مكانَه لأن ActiveKey لم يُفرَّغ.
        /// </summary>
        public async Task<bool> AcknowledgeAsync(long alertId, int userId, CancellationToken ct)
        {
            var alert = await _context.RadioAlerts
                .FirstOrDefaultAsync(a => a.Id == alertId && a.Status == "Open", ct);
            if (alert == null) return false;

            alert.Status = "Acknowledged";
            alert.AcknowledgedAt = DateTime.Now;
            alert.AcknowledgedByUserId = userId;
            await _context.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>الإغلاقُ اليدويُّ قرارٌ يُنسَب: السطرُ لا يُمحى، بل يفقدُ مفتاحَ الحيِّ فيسمحُ لغيرِه.</summary>
        public async Task<bool> CloseAsync(long alertId, int userId, CancellationToken ct)
        {
            var alert = await _context.RadioAlerts
                .FirstOrDefaultAsync(a => a.Id == alertId && a.Status != "Closed", ct);
            if (alert == null) return false;

            alert.Status = "Closed";
            alert.ClosedAt = DateTime.Now;
            alert.ClosedByUserId = userId;
            alert.CloseReason = "Manual";
            alert.ActiveKey = null;
            await _context.SaveChangesAsync(ct);
            return true;
        }

        // =========================================================
        // القواعدُ نفسها
        // =========================================================

        public async Task<List<RadioAlertRuleResponse>> RulesAsync(CancellationToken ct)
            => await _context.RadioAlertRules.AsNoTracking()
                .OrderBy(r => r.Id)
                .Select(r => new RadioAlertRuleResponse
                {
                    Id = r.Id,
                    Name = r.Name,
                    Metric = r.Metric,
                    Operator = r.Operator,
                    Threshold = r.Threshold,
                    ConsecutiveSamples = r.ConsecutiveSamples,
                    Severity = r.Severity,
                    VendorScope = r.VendorScope,
                    KindScope = r.KindScope,
                    Enabled = r.Enabled,
                    Description = r.Description,
                    IsSystem = r.IsSystem,
                    OpenAlerts = _context.RadioAlerts.Count(a => a.RuleId == r.Id
                        && (a.Status == "Open" || a.Status == "Acknowledged")),
                    LastTriggeredAt = _context.RadioAlerts.Where(a => a.RuleId == r.Id)
                        .Select(a => (DateTime?)a.LastSeenAt).Max()
                })
                .ToListAsync(ct);

        /// <summary>
        /// سببُ الرفضِ يُقالُ للمشغّلِ حرفيّاً: قاعدةٌ بلا مقياسٍ معروفٍ لا تُقيّمُ شيئاً، والفارغُ
        /// هنا ليس خطأً لطيفاً بل جرسٌ لا يدري أحدٌ لماذا يدقّ.
        /// </summary>
        internal static string ValidateRule(RadioAlertRuleInput input)
        {
            if (input == null) return "لا قاعدةَ في الطلب";
            if (string.IsNullOrWhiteSpace(input.Name)) return "اسمُ القاعدةِ مطلوب";
            if (input.Name.Trim().Length > 120) return "اسمُ القاعدةٍ أطولُ من مئةٍ وعشرينَ حرفاً";
            var metric = (input.Metric ?? "").Trim().ToLowerInvariant();
            if (Array.IndexOf(KnownMetrics, metric) < 0)
                return "مقياسٌ غيرُ معروف: " + string.Join("، ", KnownMetrics);
            var op = (input.Operator ?? "<").Trim();
            if (op != "<" && op != ">") return "الاتجاهُ إمّا «<» أو «>»";
            if (input.ConsecutiveSamples < 1 || input.ConsecutiveSamples > 24)
                return "عددُ العيناتِ المتتاليةِ بين واحدةٍ وأربعٍ وعشرين";
            if (double.IsNaN(input.Threshold) || double.IsInfinity(input.Threshold))
                return "الحدُّ رقمٌ غيرُ مفهوم";
            var severity = (input.Severity ?? "warning").Trim().ToLowerInvariant();
            if (severity != "info" && severity != "warning" && severity != "critical")
                return "الشدّةُ info أو warning أو critical";
            return null;
        }

        public async Task<RadioAlertRule> SaveRuleAsync(int? id, RadioAlertRuleInput input, CancellationToken ct)
        {
            var error = ValidateRule(input);
            if (error != null) throw new ArgumentException(error);

            // معرّفٌ غائبٌ ليس طلبَ إنشاءٍ: الشاشةُ التي تعدّلُ قاعدةً حُذفت أو لم توجد
            // كانت تكتبُ صفاً جديداً برقمٍ لا يعرفُهُ صاحبُ الطلبِ وتُبلغُ «حُدّثت».
            // الوجودُ يُقرأُ قبلَ فحصِ الاسمِ لأنَّ رسالةَ «غيرُ موجودة» أصدقُ للمشغّلِ
            // من رسالةِ تضاربِ اسمٍ على تعديلٍ لم يكن له محلٌّ أصلاً.
            RadioAlertRule rule = null;
            if (id.HasValue)
            {
                rule = await _context.RadioAlertRules.FirstOrDefaultAsync(r => r.Id == id.Value, ct);
                if (rule == null) throw new RadioAlertRuleMissingException(id.Value);
            }

            var name = input.Name.Trim();
            var clash = await _context.RadioAlertRules.AnyAsync(r => r.Name == name && r.Id != (id ?? 0), ct);
            if (clash) throw new ArgumentException("قاعدةٌ بهذا الاسمِ موجودةٌ بالفعل");

            var isNew = rule == null;
            if (isNew) rule = new RadioAlertRule { CreatedAt = DateTime.Now };

            rule.Name = name;
            rule.Metric = input.Metric.Trim().ToLowerInvariant();
            rule.Operator = input.Operator.Trim();
            rule.Threshold = input.Threshold;
            rule.ConsecutiveSamples = input.ConsecutiveSamples;
            rule.Severity = (input.Severity ?? "warning").Trim().ToLowerInvariant();
            rule.VendorScope = NullIfBlank(input.VendorScope);
            rule.KindScope = NullIfBlank(input.KindScope);
            rule.Description = NullIfBlank(input.Description);
            rule.Enabled = input.Enabled;
            rule.UpdatedAt = DateTime.Now;

            if (isNew) _context.RadioAlertRules.Add(rule);
            await _context.SaveChangesAsync(ct);
            return rule;
        }

        /// <summary>
        /// حذفُ القاعدةِ لا يمحو شاهداً على عطلٍ وقع: التنبيهاتُ المفتوحةُ تُغلَقُ بـ«قاعدةٌ سُحِبت»
        /// ويبقى اسمُها منسوخاً في السطر، لأن الشاشةَ التي تنسى أن القناةَ سقَطت ثلاثَ مراتٍ
        /// هذا الأسبوعَ شاشةٌ تقرأُ صفحةً بيضاء.
        /// </summary>
        public async Task<bool> DeleteRuleAsync(int id, int userId, CancellationToken ct)
        {
            var rule = await _context.RadioAlertRules.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (rule == null) return false;

            var open = await _context.RadioAlerts
                .Where(a => a.RuleId == id && a.Status != "Closed")
                .ToListAsync(ct);

            var now = DateTime.Now;
            foreach (var alert in open)
            {
                alert.Status = "Closed";
                alert.ClosedAt = now;
                alert.ClosedByUserId = userId;
                alert.CloseReason = "RuleRemoved";
                alert.ActiveKey = null;
            }

            _context.RadioAlertRules.Remove(rule);
            await _context.SaveChangesAsync(ct);
            return true;
        }

        private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
