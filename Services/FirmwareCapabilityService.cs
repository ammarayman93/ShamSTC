#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
    /// مصفوفةُ القدراتِ ومراقبةُ Firmware: ما ثبتَ فعلاً أن هذه النسخةَ من هذا الطرازِ تُجيبُ عنه.
    ///
    /// المصدرُ مزدوجٌ ولا يُخلَط: «Observed» من علبةٍ سُئِلت فأجابت، و«Manual» من وثيقةِ مصنعٍ
    /// قرأها إنسان. والقاعدةُ التي لا تنكسر: المشاهدةُ تُثبتُ وجودَ القدرةِ ولا تُثبتُ عَدَمَها
    /// أبداً — عمودٌ فارغٌ في عيّنةٍ قد يعني «لا تُجيبُ» أو «لم تُسأَل»، والفارقُ بينهما هو ما
    /// يقرّ به المشغّلُ كتابةً لا ما تخمّنُهُ شاشة.
    ///
    /// ولا أمرَ ترقيةٍ هنا: النسخةُ الموصى بها رقمٌ يُعرَضُ ويُراقَب، ومن يرفعُ البرامجَ قرارٌ
    /// آخرُ ومفتاحٌ آخر (Radio:Control:Enabled) لا تملكُهُ هذه الصفحة.
    /// </summary>
    public class FirmwareCapabilityService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<FirmwareCapabilityService> _logger;

        /// <summary>
        /// القدراتُ التي تُسألُ عنها العلَبُ اليوم: القائمةُ مغلقةٌ لأن قدرةً خارجَها لا يملأُ
        /// أحدٌ عمودَها، والشاشةُ تعرضُ مجهولاً لا مدعوماً.
        /// </summary>
        internal static readonly string[] Features =
            { "read", "signal", "noise", "snr", "cpu", "memory", "uptime", "traffic", "clients", "txpower", "frequency" };

        public FirmwareCapabilityService(AppDbContext context, ILogger<FirmwareCapabilityService> logger)
        {
            _context = context;
            _logger = logger;
        }

        // =========================================================
        // المطابقة
        // =========================================================

        /// <summary>
        /// أيُّ سطرٍ يصفُ هذه التركيبة؟ الأسبقُ هو الأدقّ: نسخةٌ بعينِها، ثم الطرازُ بكلِّ نسخه،
        /// ثم المشغّلُ كلُّه. «*» ليست حرفاً سحريّاً بل اعترافٌ بأن الحكمَ عامّ، فمن طبَّقَ
        /// العامَّ على الخاصِّ ضاعَ الفارقُ بين ما ثُبِتَ على علبةٍ وما خُمِّنَ على أخرى.
        /// </summary>
        internal static RadioFirmwareCapability Pick(IReadOnlyList<RadioFirmwareCapability> rows,
            string vendor, string model, string firmware)
        {
            if (rows == null || rows.Count == 0) return null;

            string Norm(string value, string wildcard)
                => string.IsNullOrWhiteSpace(value) ? wildcard : value.Trim();

            var v = Norm(vendor, "*");
            var m = Norm(model, "*");
            var f = Norm(firmware, "*");

            return rows.FirstOrDefault(r => Same(r.Vendor, v) && Same(r.Model, m) && Same(r.FirmwareVersion, f))
                ?? rows.FirstOrDefault(r => Same(r.Vendor, v) && Same(r.Model, m) && Same(r.FirmwareVersion, "*"))
                ?? rows.FirstOrDefault(r => Same(r.Vendor, v) && Same(r.Model, "*") && Same(r.FirmwareVersion, "*"));
        }

        private static bool Same(string left, string right)
            => string.Equals((left ?? "*").Trim(), (right ?? "*").Trim(), StringComparison.OrdinalIgnoreCase);

        public async Task<RadioCapabilityProfile> MatchAsync(string vendor, string model, string firmware,
            CancellationToken ct)
        {
            var rows = await _context.RadioFirmwareCapabilities.AsNoTracking()
                .Where(r => r.Vendor == vendor || r.Vendor == "*")
                .ToListAsync(ct);
            return Profile(rows, vendor, model, firmware);
        }

        private static RadioCapabilityProfile Profile(IReadOnlyList<RadioFirmwareCapability> rows,
            string vendor, string model, string firmware)
        {
            var hit = Pick(rows, vendor, model, firmware);
            var map = ParseFeatures(hit?.Features);

            var profile = new RadioCapabilityProfile
            {
                Vendor = vendor,
                Model = model,
                Firmware = firmware,
                Matched = hit != null,
                MatchLevel = hit == null ? "none"
                    : Same(hit.FirmwareVersion, (firmware ?? "").Trim()) ? "firmware"
                    : Same(hit.Model, (model ?? "").Trim()) ? "model" : "vendor",
                Source = hit?.Source,
                Evidence = hit?.Evidence,
                Recommended = hit?.Recommended ?? false,
                BaselineVersion = hit?.BaselineVersion,
                Reference = Reference(hit),
                Capabilities = Features.ToDictionary(
                    feature => feature,
                    feature => map.GetValueOrDefault(feature.ToLowerInvariant())),
                Unproven = Features.Where(feature => map.GetValueOrDefault(feature) != "yes").ToList()
            };

            return profile;
        }

        /// <summary>النسخةُ المرجعيةُ التي يُقاسُ إليها الأسطول: الموصى بها إن وُصِفَت، وإلا السطرُ نفسُهُ.</summary>
        internal static string Reference(RadioFirmwareCapability row)
        {
            if (row == null) return null;
            if (row.Recommended && !string.IsNullOrWhiteSpace(row.FirmwareVersion)) return row.FirmwareVersion.Trim();
            return string.IsNullOrWhiteSpace(row.BaselineVersion) ? null : row.BaselineVersion.Trim();
        }

        /// <summary>
        /// قراءةُ الخريطةِ لا حكمُها: سطرٌ بلا JSONٍ خريطةٌ فارغةٌ أي «لم نثبِتْ شيئاً»، وقيمةٌ
        /// غيرُ yes/no تُترَكُ مجهولةً لا تُقلَبُ مدعومةً بحرفٍ زائدٍ في الملف.
        /// </summary>
        internal static Dictionary<string, string> ParseFeatures(string json)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) return map;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var value = prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString()
                        : prop.Value.ValueKind == JsonValueKind.True ? "yes"
                        : prop.Value.ValueKind == JsonValueKind.False ? "no"
                        : prop.Value.ToString();
                    value = (value ?? "").Trim().ToLowerInvariant();
                    if (value != "yes" && value != "no") continue;
                    map[prop.Name.Trim().ToLowerInvariant()] = value;
                }
            }
            catch (JsonException)
            {
                // خريطةٌ لا تُقرَأُ مجهولةٌ كلُّها، ولا تُعرَضُ مدعومةً لأن نصفَها فاسد.
            }

            return map;
        }

        // =========================================================
        // الأسطولُ والنسخ
        // =========================================================

        /// <summary>
        /// بطاقةٌ بنُسَخِها تُعرَضُ في شاشةِ الأسطول: ما عليها الآن، وما ينبغي، وما لم يُثبَت
        /// عنها. الفارغُ حالةٌ قائمةٌ بحدِّ ذاتِهِ لا تُخلَطُ بالمتطابق.
        /// </summary>
        public async Task<List<RadioFleetFirmwareRow>> FleetAsync(CancellationToken ct)
        {
            var devices = await _context.RadioDevices.AsNoTracking()
                .OrderBy(d => d.Vendor).ThenBy(d => d.Name)
                .Select(d => new FirmwareDevice
                {
                    Id = d.Id,
                    Name = d.Name,
                    Vendor = d.Vendor,
                    Model = d.Model,
                    Firmware = d.Firmware,
                    TowerSiteId = d.TowerSiteId,
                    Tower = d.TowerSite.Name,
                    Lifecycle = d.Lifecycle,
                    Status = d.Status,
                    FirmwareSeenAt = d.FirmwareSeenAt
                })
                .ToListAsync(ct);

            var rows = await _context.RadioFirmwareCapabilities.AsNoTracking().ToListAsync(ct);

            return devices.Select(d =>
            {
                var hit = Pick(rows, d.Vendor, d.Model, d.Firmware);
                var reference = Reference(hit);
                var map = ParseFeatures(hit?.Features);

                return new RadioFleetFirmwareRow
                {
                    DeviceId = d.Id,
                    Name = d.Name,
                    Vendor = d.Vendor,
                    Model = d.Model,
                    Tower = d.Tower,
                    Firmware = d.Firmware,
                    SeenAt = d.FirmwareSeenAt,
                    Recommended = reference,
                    IsRecommendedRow = hit?.Recommended ?? false,
                    State = Classify(d.Firmware, reference),
                    Proven = Features.Count(f => map.GetValueOrDefault(f) == "yes"),
                    Denied = Features.Count(f => map.GetValueOrDefault(f) == "no"),
                    Unknown = Features.Count(f => map.GetValueOrDefault(f) == null),
                    Source = hit?.Source,
                    Matched = hit != null
                };
            }).ToList();
        }

        /// <summary>
        /// خمسُ حالاتٍ لا أربعاً: «لم يُقرَأْ» غيرُ «غيرُ موصىً بها»، ومن يخلطُهما شاشةٌ تقولُ
        /// للأسطولِ كلِّهِ محدَّثٌ فيما البطاقاتُ لم تُسأَلْ قطّ.
        /// </summary>
        internal static string Classify(string seen, string reference)
        {
            if (string.IsNullOrWhiteSpace(seen)) return "Unreported";
            if (string.IsNullOrWhiteSpace(reference)) return "Unknown";

            var cmp = CompareVersions(seen, reference);
            if (cmp == null) return "Unknown";
            if (cmp.Value == 0) return "Current";
            return cmp.Value < 0 ? "Behind" : "Ahead";
        }

        /// <summary>
        /// مقارنةُ أرقامٍ لا نصوص: v8.7.14 قبلَ v8.7.9 كتابةً وبعدها فعلاً. تركيبةٌ بلا رقمٍ
        /// واحدٍ تُرجِعُ مجهولاً، لأن «-beta» ليست أصغرَ من «-stable» بأيِّ قاعدةٍ عامة.
        /// </summary>
        internal static int? CompareVersions(string left, string right)
        {
            var a = Numbers(left);
            var b = Numbers(right);
            if (a == null || b == null) return null;

            var length = Math.Max(a.Length, b.Length);
            for (var i = 0; i < length; i++)
            {
                var x = i < a.Length ? a[i] : 0;
                var y = i < b.Length ? b[i] : 0;
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        private static int[] Numbers(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return null;
            var parts = version.Split(new[] { '.', '-', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<int>();
            foreach (var raw in parts)
            {
                var part = raw;
                // «v8.7.14» بناءٌ مرقّمٌ لا كلمة: بادئةُ النسخةِ حرفُ كتابةٍ لا رقمٌ يُقارَن،
                // ولو تُرِكت لانقلبَ الأسطولُ كلُّهُ إلى «مجهول» لأن علَبَ الهواءِ تكتبُها.
                if (part.Length > 1 && (part[0] == 'v' || part[0] == 'V') && char.IsDigit(part[1]))
                    part = part.Substring(1);
                var digits = new string(part.TakeWhile(char.IsDigit).ToArray());
                if (digits.Length == 0) break;
                if (!int.TryParse(digits, out var value)) return null;
                list.Add(value);
            }
            return list.Count > 0 ? list.ToArray() : null;
        }

        /// <summary>
        /// أيُّ قدرةٍ عرفَنا عليها المشغّلُ أم لا تزالُ مجهولة: الشاشةُ تعرضُ القائمةَ مرتّبةً
        /// لأن «خمسةَ عشرَ مجهولاً» قرارُ عملٍ و«لا شيءَ مجهولاً» طمأنينةٌ لا تُشترى بالكذب.
        /// </summary>
        public async Task<RadioCapabilityGapResponse> GapsAsync(CancellationToken ct)
        {
            var fleet = await FleetAsync(ct);
            return new RadioCapabilityGapResponse
            {
                Profiles = fleet.GroupBy(f => new { f.Vendor, f.Model })
                    .Select(g => new RadioCapabilityGapProfile
                    {
                        Vendor = g.Key.Vendor,
                        Model = g.Key.Model,
                        Devices = g.Count(),
                        Firmwares = g.Select(x => x.Firmware).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Count(),
                        Unknown = g.Max(x => x.Unknown),
                        Denied = g.Max(x => x.Denied),
                        Unreported = g.Count(x => x.State == "Unreported"),
                        Behind = g.Count(x => x.State == "Behind")
                    })
                    .OrderByDescending(p => p.Devices)
                    .ToList(),
                Tracked = Features.ToList()
            };
        }

        // =========================================================
        // الكتابةُ في المصفوفة: مشاهدةٌ أو قرار
        // =========================================================

        /// <summary>
        /// ما أجابتهُ العلبةُ يُثبَتُ كما هو: قدرةٌ ردّت عليها أرقامٌ تُغلَقُ بـ«yes»، والغيابُ لا
        /// يُقلَبُ «no» لأنَّ السكوتَ في عيّنةٍ واحدةٍ قد يكونَ بطاقةً لم تُسأَل، وهو ليس دليلاً.
        /// </summary>
        public async Task<bool> ObserveAsync(RadioDevice device, IReadOnlyDictionary<string, bool> answered,
            CancellationToken ct)
        {
            if (device == null || answered == null || answered.Count == 0) return false;
            if (string.IsNullOrWhiteSpace(device.Vendor) || string.IsNullOrWhiteSpace(device.Firmware)) return false;

            var vendor = device.Vendor.Trim();
            var model = string.IsNullOrWhiteSpace(device.Model) ? "*" : device.Model.Trim();
            var firmware = device.Firmware.Trim();

            var row = await _context.RadioFirmwareCapabilities.FirstOrDefaultAsync(
                r => r.Vendor == vendor && r.Model == model && r.FirmwareVersion == firmware, ct);
            if (row == null)
            {
                row = new RadioFirmwareCapability
                {
                    Vendor = vendor,
                    Model = model,
                    FirmwareVersion = firmware,
                    Features = "{}",
                    Source = "Observed",
                    CreatedAt = DateTime.Now
                };
                _context.RadioFirmwareCapabilities.Add(row);
            }

            var map = ParseFeatures(row.Features);
            var changed = false;
            foreach (var (feature, proven) in answered)
            {
                var key = (feature ?? "").Trim().ToLowerInvariant();
                if (Array.IndexOf(Features, key) < 0 || !proven) continue;
                if (map.GetValueOrDefault(key) == "yes") continue;
                map[key] = "yes";
                changed = true;
            }

            if (!changed && row.Id != 0) return false;

            row.Features = JsonSerializer.Serialize(map.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value));
            row.Evidence = $"علبةٌ باسم {device.Name} أجابت في قراءةٍ حقيقية.";
            row.Source = "Observed";
            row.UpdatedAt = DateTime.Now;
            await _context.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>
        /// ما جمعَتهُ الدورةُ حديثاً يُثبَتُ دفعةً واحدة: النوافذُ الصغيرةُ تعني أنَّ السطرَ
        /// المكتوبَ هنا شاهدٌ على قراءةٍ جرت، لا على تاريخٍ أُعيدَ قراءتُهُ كلَّ جولة.
        /// المصفوفةُ تُكتبُ من آخرِ عيّنةٍ لكلِّ بطاقةٍ لا من كلِّ عيّنة، لأنَّ الرقمَ نفسَهُ
        /// مئةَ مرةٍ ليس مئةَ شاهد.
        /// </summary>
        public async Task<int> ObserveLatestAsync(TimeSpan window, CancellationToken ct)
        {
            var since = DateTime.Now - (window <= TimeSpan.Zero ? TimeSpan.FromMinutes(10) : window);

            var rows = await _context.RadioMetricSamples.AsNoTracking()
                .Where(s => s.SampledAt >= since && s.Outcome == "Read")
                .OrderByDescending(s => s.SampledAt)
                .ToListAsync(ct);

            if (rows.Count == 0) return 0;

            var newest = rows.GroupBy(s => s.DeviceId).ToDictionary(g => g.Key, g => g.First());
            var ids = newest.Keys.ToList();
            var devices = await _context.RadioDevices.AsNoTracking()
                .Where(d => ids.Contains(d.Id))
                .ToListAsync(ct);

            var written = 0;
            foreach (var device in devices)
            {
                if (!newest.TryGetValue(device.Id, out var sample)) continue;

                // النسخةُ لحظةَ العيّنةِ هي صاحبةُ الشاهد: بعدَ ترقيةٍ لا يجوزُ أن يُنسَبَ
                // جوابُ الأمسِ إلى نسخةِ اليوم.
                var seen = new RadioDevice
                {
                    Id = device.Id,
                    Name = device.Name,
                    Vendor = device.Vendor,
                    Model = device.Model,
                    Firmware = string.IsNullOrWhiteSpace(sample.Firmware) ? device.Firmware : sample.Firmware
                };

                if (await ObserveAsync(seen, Answered(sample), ct)) written++;
            }

            return written;
        }

        /// <summary>
        /// القدراتُ التي أثبتَها التاريخُ لبطاقةٍ بعينِها: عمودٌ فيه رقمٌ يعني أنَّ العلبةَ ردّت،
        /// لا أنَّ الرقاقةَ تملكُ هواءً أفضل.
        /// </summary>
        internal static Dictionary<string, bool> Answered(RadioMetricSample sample)
        {
            if (sample == null) return new Dictionary<string, bool>();
            return new Dictionary<string, bool>
            {
                ["read"] = true,
                ["signal"] = sample.SignalDbm.HasValue,
                ["noise"] = sample.NoiseDbm.HasValue,
                ["snr"] = sample.SnrDb.HasValue,
                ["cpu"] = sample.CpuLoadPercent.HasValue,
                ["memory"] = sample.MemoryUsedPercent.HasValue,
                ["uptime"] = sample.UptimeSeconds.HasValue,
                ["traffic"] = sample.TrafficInBytes.HasValue || sample.TrafficOutBytes.HasValue,
                ["clients"] = sample.ConnectedClients.HasValue,
                ["txpower"] = sample.TxPowerDbm.HasValue,
                ["frequency"] = sample.FrequencyMHz.HasValue
            };
        }

        /// <summary>
        /// قرارُ المشغّلِ مكتوبٌ بحرفِه: «no» مثبتةُ العَدَمِ لا تُخلَطُ بالمجهول، والمصدرُ Manual
        /// يقولُ لمن يقرأُ بعدَ سنةٍ إن بشراً قرأوا وثيقةً لا علبةً سكتت.
        /// </summary>
        public async Task<RadioFirmwareCapability> UpsertAsync(RadioFirmwareCapabilityInput input, int userId,
            CancellationToken ct)
        {
            if (input == null) throw new ArgumentException("لا قدرةَ في الطلب");
            var vendor = (input.Vendor ?? "").Trim();
            if (vendor.Length == 0) throw new ArgumentException("اسمُ المشغّلِ مطلوب");
            var model = string.IsNullOrWhiteSpace(input.Model) ? "*" : input.Model.Trim();
            var firmware = string.IsNullOrWhiteSpace(input.FirmwareVersion) ? "*" : input.FirmwareVersion.Trim();
            if (vendor.Length > 24 || model.Length > 96 || firmware.Length > 64)
                throw new ArgumentException("اسمُ المشغّلِ أو الطرازِ أو النسخةُ أطولُ من العمود");

            var features = (input.Features ?? new Dictionary<string, string>())
                .Where(kv => Array.IndexOf(Features, (kv.Key ?? "").Trim().ToLowerInvariant()) >= 0)
                .ToDictionary(
                    kv => kv.Key.Trim().ToLowerInvariant(),
                    kv => string.Equals((kv.Value ?? "").Trim(), "no", StringComparison.OrdinalIgnoreCase) ? "no" : "yes");

            var row = await _context.RadioFirmwareCapabilities.FirstOrDefaultAsync(
                r => r.Vendor == vendor && r.Model == model && r.FirmwareVersion == firmware, ct);
            var isNew = row == null;
            if (isNew)
            {
                row = new RadioFirmwareCapability
                {
                    Vendor = vendor,
                    Model = model,
                    FirmwareVersion = firmware,
                    CreatedAt = DateTime.Now
                };
                _context.RadioFirmwareCapabilities.Add(row);
            }

            // القرارُ المكتوبُ يُلغِي مشاهدةً ولا يمسحُ أخرى لم تُذكَر: حفظُ مصفوفةٍ ناقصةٍ يجبُ
            // ألّا يُرجِعَ قدرةً مثبتةً على علبةٍ إلى المجهولِ لأنَّ أحداً لم يكتبْها في الطلب.
            var merged = ParseFeatures(row.Features);
            foreach (var (feature, verdict) in features) merged[feature] = verdict;

            row.Features = JsonSerializer.Serialize(merged.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value));
            row.Recommended = input.Recommended;
            row.BaselineVersion = string.IsNullOrWhiteSpace(input.BaselineVersion) ? null : input.BaselineVersion.Trim();
            row.Evidence = string.IsNullOrWhiteSpace(input.Evidence) ? null : input.Evidence.Trim();
            row.Source = "Manual";
            row.VerifiedByUserId = userId;
            row.VerifiedAt = DateTime.Now;
            row.UpdatedAt = DateTime.Now;

            await _context.SaveChangesAsync(ct);
            _logger.LogInformation("مصفوفةُ القدراتِ: سطرٌ {Action} لـ{Vendor} {Model} {Firmware}",
                isNew ? "جديدٌ" : "تحديثٌ", vendor, model, firmware);
            return row;
        }

        private sealed class FirmwareDevice
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public string Vendor { get; set; }
            public string Model { get; set; }
            public string Firmware { get; set; }
            public int? TowerSiteId { get; set; }
            public string Tower { get; set; }
            public string Lifecycle { get; set; }
            public string Status { get; set; }
            public DateTime? FirmwareSeenAt { get; set; }
        }
    }
}
