using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// السيرفرُ برجٌ قبلَ أن يكونَ سيرفراً: المشغّلُ الذي يُدخلُ راوترَ برجٍ جديدٍ يريدُ
    /// بطاقتَهُ في الأبراجِ وقائمةَ ما عليه من علَبٍ لا صفحةٍ فارغةً يسألُهُ فيها الجردُ
    /// «لا راوتر NAS مسجّل لهذا البرج». هنا تُنشَأُ البرجُ وربطُ الراوترِ — وهما كتابةٌ
    /// في القاعدةِ لا تُخطِئُ هدفَها — ثمَّ تُقرَأُ جيرانُ الماندبُ فتُدْمَجُ في جردِ البرجِ.
    ///
    /// القراءةُ من الراوترِ تُغلَفُ ولا تُعلَّنُ: البطاقةُ حُدِّثَتْ وصارَ البرجُ حيّاً
    /// سواءٌ أجابَ الراوترُ أم لا، والفشلُ جملةٌ يقرأُها المشغّلُ لا استثناءٌ يُجهضُ الإضافة.
    ///
    /// البصمةُ الماكُ لا العنوانُ: عنوانُ الإدارةِ يتبدّلُ بين مساءٍ وصباح، ومن قارنَ
    /// بالعنوانِ أنشَأَ لكلِّ تبدّلٍ بطاقةً جديدةً حتى يمتلئَ الجردُ أشباحاً لعلبةٍ واحدة.
    /// أمّا العنوانُ فيتفرّعُ إلى أبراجٍ أخرى، لذا يُقارَنُ داخلَ البرجِ وحدَهُ.
    /// </summary>
    public class TowerAdoptionService
    {
        private readonly AppDbContext _context;
        private readonly MikroTikService _mikroTik;
        private readonly AuditService _audit;
        private readonly ILogger<TowerAdoptionService> _logger;

        public TowerAdoptionService(AppDbContext context, MikroTikService mikroTik,
            AuditService audit, ILogger<TowerAdoptionService> logger)
        {
            _context = context;
            _mikroTik = mikroTik;
            _audit = audit;
            _logger = logger;
        }

        /// <summary>
        /// إبراجُ سيرفرٍ + قراءةُ ما عليه. لا ترمي: الخطأُ في القراءةِ جملةٌ في التقرير،
        /// وخطأُ القاعدةِ وحدهُ ما يعلو لأنَّهُ يعني أنَّ البطاقةَ لم تُحفَظ.
        /// </summary>
        public async Task<TowerAdoptionReport> AdoptAsync(int mikrotikDeviceId)
        {
            var device = await _context.MikroTikDevices.FindAsync(mikrotikDeviceId);
            if (device == null) return null;

            var (tower, isNew) = await EnsureTowerAsync(device);
            await EnsureRouterRowAsync(device, tower);

            var report = new TowerAdoptionReport
            {
                TowerSiteId = tower.Id,
                TowerName = tower.Name,
                TowerIsNew = isNew
            };
            if (!device.IsEnabled)
            {
                report.ReadFailure = "السيرفرُ مُعطَّلٌ في اللوحة، فلم يُسأَلْ عن جيرانِه";
                return report;
            }

            List<RouterNeighbor> neighbors;
            try
            {
                neighbors = await _mikroTik.GetNeighborsAsync(device);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Adopt tower: تعذّرت قراءة جيران السيرفر {Device}", device.Name);
                report.ReadFailure = ex.Message;
                return report;
            }

            await MergeEquipmentAsync(device, tower, neighbors ?? new List<RouterNeighbor>(), report);
            await _audit.Log("AdoptTower", "TowerSite", tower.Id, report.Sentence);
            return report;
        }

        // ===== البرجُ والراوترُ عليه =====

        /// <summary>
        /// الرمزُ مشتقٌّ من معرّفِ البطاقةِ لا من اسمِها: الاسمُ يُعادُ تسميتُهُ في اللوحةِ
        /// فيبقى البرجُ بلا مرجع، والمعرّفُ لا يتبدّل. به نُعرَفُ في الرميةِ التاليةِ لا
        /// بالاسمِ ولا بالعنوانِ — كلاهُما يتغيّرُ بيدِ المشغّل.
        /// </summary>
        internal static string TowerCodeFor(int deviceId) => $"SRV-{deviceId}";

        internal static string TowerNameFor(string deviceName)
        {
            var n = (deviceName ?? "").Trim();
            return n.Length == 0 ? "برج بلا اسم" : n;
        }

        internal async Task<(TowerSite Tower, bool IsNew)> EnsureTowerAsync(MikroTikDevice device)
        {
            var code = TowerCodeFor(device.Id);

            // مفتاحُ البحثِ سطرُ NASِ أوّلًا: ربَّ برجٍ سمّاهُ المشغّلُ وربطَهُ بالبطاقةِ
            // يدوياً — فإعادةُ استخدامِهِ أحقُّ من إنشاءٍ ثانٍ بجانبِه.
            var linked = await _context.NasRouters
                .Where(n => n.MikroTikDeviceId == device.Id && n.TowerSiteId != null)
                .Select(n => n.TowerSiteId)
                .FirstOrDefaultAsync();

            if (linked > 0)
            {
                var existing = await _context.TowerSites.FindAsync(linked);
                if (existing != null) return (existing, false);
            }

            var byCode = await _context.TowerSites.FirstOrDefaultAsync(t => t.Code == code);
            if (byCode != null) return (byCode, false);

            var tower = new TowerSite
            {
                // العمودُ هنا أضيقُ من عمودِ البطاقةِ (تلكَ LONGTEXT): اسمٌ طويلٌ أو
                // منطقةٌ طويلةٌ لا تُرجِم استثناءً في منتصفِ الإضافة، بل تُقطَع عند حدِّها.
                Name = Truncate(TowerNameFor(device.Name), 150),
                Code = code,
                Region = Truncate(TrimOrNull(device.Region), 80),
                Location = Truncate(TrimOrNull(device.Location), 200),
                Notes = Truncate($"بُرِّجَ تلقائياً عند إضافة السيرفر «{device.Name}»", 300),
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _context.TowerSites.Add(tower);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateTower", "TowerSite", tower.Id, $"{tower.Name} (تلقائي من السيرفر)");
            return (tower, true);
        }

        /// <summary>
        /// سطرُ NASِ هو ما يجعلُ السيرفرَ «في» البرجِ: بدونِهِ يبقى البرجُ فارغاً في اللوحةِ
        /// ولا يُعرَفُ هدفُ قطعِ الجلسة. عنوانُ النفقِ لا يُنسَخُ إن كانَ مأخوذاً — الفهرسُ
        /// فريدٌ والإصرارُ عليهِ يُجهضُ الإضافةَ كلَّها.
        /// </summary>
        internal async Task EnsureRouterRowAsync(MikroTikDevice device, TowerSite tower)
        {
            var router = await _context.NasRouters.FirstOrDefaultAsync(n => n.MikroTikDeviceId == device.Id);
            if (router == null)
            {
                var vpn = string.IsNullOrWhiteSpace(device.VpnIp) ? null : device.VpnIp.Trim();
                if (vpn != null && await _context.NasRouters.AnyAsync(n => n.VpnIp == vpn)) vpn = null;

                router = new NasRouter
                {
                    Name = Truncate(TowerNameFor(device.Name), 150),
                    TowerSiteId = tower.Id,
                    MikroTikDeviceId = device.Id,
                    ManagementIp = Truncate(TrimOrNull(device.IpAddress), 45),
                    VpnIp = Truncate(vpn, 45),
                    RouterOsVersion = Truncate(TrimOrNull(device.RouterOsVersion), 30),
                    Status = Truncate(string.IsNullOrWhiteSpace(device.Status) ? "Unknown" : device.Status.Trim(), 20),
                    LastSeenAt = device.LastCheckedAt,
                    Notes = "ربطٌ تلقائيٌّ عند إضافة السيرفر",
                    CreatedAt = DateTime.Now
                };
                _context.NasRouters.Add(router);
            }
            else if (router.TowerSiteId == null)
            {
                router.TowerSiteId = tower.Id;
            }

            await _context.SaveChangesAsync();
        }

        // ===== التجهيزاتُ الموصولةُ عليه =====

        /// <summary>
        /// جيرانُ الماندبِ وحدَهم عُلَبٌ: يردُّونَ بأنفُسِهم باسمِ الجهازِ ومنصَّتِهِ، فهمُ
        /// المرسلاتُ والقطاعاتُ والمبدلات. أمّا قائمةُ DHCPِ فكلُّ هاتفٍ التقطَ وصلةً،
        /// وجعلُها تجهيزاتٍ يملأُ البرجَ بمشتركينَ لا بعتادِه.
        /// </summary>
        internal static bool IsEquipment(RouterNeighbor n)
            => n != null && string.Equals(n.Method, "MNDP", StringComparison.OrdinalIgnoreCase);

        internal static string EquipmentName(RouterNeighbor n)
        {
            var identity = (n.Identity ?? "").Trim();
            if (identity.Length > 0) return identity.Length <= 150 ? identity : identity.Substring(0, 150);
            var model = (n.Model ?? "").Trim();
            var via = (n.Interface ?? "").Trim();
            if (model.Length > 0 && via.Length > 0) return $"{model} على {via}";
            if (model.Length > 0) return model;
            return (n.Address ?? "").Trim() is { Length: > 0 } a ? "جارٍ بلا اسم " + a : "جارٍ بلا اسم";
        }

        /// <summary>
        /// اسمُ بطاقةِ الجردِ كما تُلفَظُ في الميدان: ما وُصِفَ من الراوترِ يُحفَظُ،
        /// وما تركَهُ المشغّلُ فارغاً لا تملؤُهُ القراءةُ باسمٍ خمّنَتْه.
        /// </summary>
        internal static bool ShouldRename(string current) => string.IsNullOrWhiteSpace(current);

        internal async Task MergeEquipmentAsync(MikroTikDevice device, TowerSite tower,
            List<RouterNeighbor> neighbors, TowerAdoptionReport report)
        {
            var onTower = await _context.AccessPoints
                .Where(a => a.TowerSiteId == tower.Id)
                .ToListAsync();

            // الماكُ بصمةٌ على مستوى الشركةِ لا على مستوىِ البرج: العلبةُ التي في برجٍ
            // لا تُنشَأُ شبحاً لها في ثانٍ، بل تُعلَنُ لأنَّ تكرارَها يُضلّلُ حسابَ التغطية.
            var macsElsewhere = await _context.AccessPoints
                .Where(a => a.MacAddress != null && a.MacAddress != "" && a.TowerSiteId != tower.Id)
                .Select(a => new { a.MacAddress, a.TowerSiteId })
                .ToListAsync();

            var otherServers = (await _context.MikroTikDevices
                    .Where(d => d.Id != device.Id)
                    .Select(d => new { d.IpAddress, d.VpnIp })
                    .ToListAsync())
                .SelectMany(d => new[] { d.IpAddress, d.VpnIp })
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var n in neighbors.Where(IsEquipment))
            {
                var mac = MikroTikService.NormalizeMac(n.MacAddress);
                var ip = (n.Address ?? "").Trim();

                if (ip.Length > 0 && otherServers.Contains(ip))
                {
                    Note(report, $"«{EquipmentName(n)}» على {ip} سيرفرٌ مسجَّلٌ في اللوحةِ — تُرِكَ في السيرفراتِ لا عُلَبُ البرجِ");
                    continue;
                }

                var match = mac != null
                    ? onTower.FirstOrDefault(a => string.Equals(MikroTikService.NormalizeMac(a.MacAddress), mac, StringComparison.OrdinalIgnoreCase))
                    : null;

                if (match == null && mac != null
                    && macsElsewhere.Any(a => string.Equals(MikroTikService.NormalizeMac(a.MacAddress), mac, StringComparison.OrdinalIgnoreCase)))
                {
                    Note(report, $"«{EquipmentName(n)}» ماكتُهُ مسجَّلٌ في برجٍ آخر — لم يُكرَّرْ في «{tower.Name}»");
                    continue;
                }

                if (match == null && ip.Length > 0)
                {
                    match = onTower.FirstOrDefault(a =>
                        string.Equals((a.ManagementIp ?? "").Trim(), ip, StringComparison.OrdinalIgnoreCase));
                }

                if (match == null)
                {
                    var created = new AccessPoint
                    {
                        Name = EquipmentName(n),
                        TowerSiteId = tower.Id,
                        Model = Truncate((n.Model ?? "").Trim(), 100),
                        ManagementIp = Truncate(ip, 45),
                        MacAddress = Truncate(mac, 30),
                        Status = "Unknown",
                        LastSeenAt = DateTime.Now,
                        Notes = Truncate(DiscoveryNote(device, n), 300),
                        CreatedAt = DateTime.Now
                    };
                    _context.AccessPoints.Add(created);

                    // البطاقةُ نفسُها في القائمةِ لا نسخةٌ عنها: جارٌ ثانٍ يحملُ ماكَ
                    // معلَّقاً يجبُ أن يُحدِّثَ السطرَ المعلَّقَ هو لا ظلَّه.
                    onTower.Add(created);
                    report.EquipmentAdded++;
                }
                else
                {
                    Refresh(match, n, ip, mac);
                    report.EquipmentRefreshed++;
                }

                report.EquipmentSeen++;
            }

            await _context.SaveChangesAsync();
        }

        /// <summary>ملءُ الفارغِ وتحديثُ العنوانِ وحده: اسمُ المشغّلِ ووصفُهُ ليسا للقراءةِ عليهما يد.</summary>
        private static void Refresh(AccessPoint match, RouterNeighbor n, string ip, string mac)
        {
            match.LastSeenAt = DateTime.Now;

            if (ShouldRename(match.Name)) match.Name = EquipmentName(n);
            if (string.IsNullOrWhiteSpace(match.Model) && !string.IsNullOrWhiteSpace(n.Model))
                match.Model = Truncate(n.Model.Trim(), 100);
            if (string.IsNullOrWhiteSpace(match.MacAddress) && mac != null)
                match.MacAddress = Truncate(mac, 30);
            if (ip.Length > 0 && !string.Equals((match.ManagementIp ?? "").Trim(), ip, StringComparison.OrdinalIgnoreCase))
                match.ManagementIp = Truncate(ip, 45);
        }

        private static string DiscoveryNote(MikroTikDevice device, RouterNeighbor n)
        {
            var bits = new List<string> { $"قُرِئَ من «{device.Name}»" };
            if (!string.IsNullOrWhiteSpace(n.Interface)) bits.Add($"على {n.Interface.Trim()}");
            if (!string.IsNullOrWhiteSpace(n.Version)) bits.Add($"RouterOS {n.Version.Trim()}");
            return string.Join(" — ", bits);
        }

        private const int MaxNotes = 8;

        private static void Note(TowerAdoptionReport report, string message)
        {
            if (report.Notes.Count < MaxNotes) report.Notes.Add(message);
        }

        private static string TrimOrNull(string value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string Truncate(string value, int max)
            => string.IsNullOrEmpty(value) ? null : (value.Length <= max ? value : value.Substring(0, max));
    }
}
