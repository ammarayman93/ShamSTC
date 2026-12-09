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

            TowerSite tower;
            bool isNew;
            await using (var gate = await DiscoveryInventory.EnterAsync(_context))
            {
                await using var tx = await _context.Database.BeginTransactionAsync();
                (tower, isNew) = await EnsureTowerAsync(device);
                await EnsureRouterRowAsync(device, tower);
                await tx.CommitAsync();
            }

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

            var merged = await MergeSightingsAsync(device, neighbors);
            merged.TowerIsNew |= report.TowerIsNew && merged.TowerSiteId == report.TowerSiteId;
            await _audit.Log("AdoptTower", "TowerSite", merged.TowerSiteId, merged.Sentence);
            return merged;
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

        public async Task<TowerAdoptionReport> MergeSightingsAsync(MikroTikDevice device, List<RouterNeighbor> neighbors)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            await using var tx = await _context.Database.BeginTransactionAsync();
            var (tower, isNew) = await EnsureTowerAsync(device);
            await EnsureRouterRowAsync(device, tower);
            var report = new TowerAdoptionReport { TowerSiteId = tower.Id, TowerName = tower.Name, TowerIsNew = isNew };
            await MergeCoreAsync(device, tower, neighbors, report);
            await tx.CommitAsync();
            return report;
        }

        internal async Task MergeEquipmentAsync(MikroTikDevice device, TowerSite tower,
            List<RouterNeighbor> neighbors, TowerAdoptionReport report)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            await using var tx = await _context.Database.BeginTransactionAsync();
            await MergeCoreAsync(device, tower, neighbors, report);
            await tx.CommitAsync();
        }

        internal static (string Vendor, bool PtpOnly) Classify(RouterNeighbor n)
        {
            var model = (n.Model ?? "").Trim();
            var platform = (n.Platform ?? "").Trim();
            bool Has(string pattern) => System.Text.RegularExpressions.Regex.IsMatch(model, pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // الاسم الحر ليس دليلاً على نوع العتاد أو دوره.
            if (Has(@"\b(?:airFiber|AF-(?:5XHD|5X|11FX|24HD|24|60-LR|60))\b")) return ("Ubiquiti", true);
            if (Has(@"\bMimosa\s+B(?:5c|5x|5|11|24)\b")
                || (platform.Contains("Mimosa", StringComparison.OrdinalIgnoreCase) && Has(@"^B(?:5c|5x|5|11|24)$"))) return ("Mimosa", true);
            if (Has(@"\bCambium\s+PTP\s*(?:550|650|670|700|820|850)\b")
                || (platform.Contains("Cambium", StringComparison.OrdinalIgnoreCase) && Has(@"^PTP\s*(?:550|650|670|700|820|850)\b"))) return ("Cambium", true);
            if (Has(@"\b(?:LHG|SXT|SXTsq|NetMetal|NetBox|Metal|Groove|OmniTIK|MantBox|mANTBox|wAP|cAP|hAP|Wireless Wire|Cube)\b")) return ("MikroTik", false);
            if (Has(@"\b(?:NanoStation|NanoBeam|PowerBeam|LiteBeam|Rocket|airMAX|airCube|GigaBeam|Wave)\b")) return ("Ubiquiti", false);
            if (Has(@"\b(?:Mimosa|ePMP|Force\s*(?:180|200|300|400|425))\b"))
                return (Has(@"\bMimosa\b") ? "Mimosa" : "Cambium", false);
            if (platform.Contains("Mimosa", StringComparison.OrdinalIgnoreCase)) return ("Mimosa", false);
            if (platform.Equals("airOS", StringComparison.OrdinalIgnoreCase)
                || platform.Equals("airMAX", StringComparison.OrdinalIgnoreCase)) return ("Ubiquiti", false);
            if (platform.Equals("TaRdya", StringComparison.OrdinalIgnoreCase)) return ("TaRdya", false);
            return (null, false);
        }

        private sealed class Endpoint
        {
            public string Kind { get; set; }
            public int Id { get; set; }
            public bool IsTo { get; set; }
            public int? Tower { get; set; }
            public string Mac { get; set; }
            public string Ip { get; set; }
        }

        private async Task<List<Endpoint>> EndpointsAsync()
        {
            // إسقاط حقول الهوية فقط؛ لا قراءة لكلمات المرور أو مفاتيح الترخيص.
            var endpoints = await _context.AccessPoints.AsNoTracking().Select(a => new Endpoint
            { Kind = DiscoveryInventory.AccessPointKind, Id = a.Id, Tower = a.TowerSiteId, Mac = a.MacAddress, Ip = a.ManagementIp }).ToListAsync();
            endpoints.AddRange(await _context.RadioDevices.AsNoTracking().Select(a => new Endpoint
            { Kind = DiscoveryInventory.RadioKind, Id = a.Id, Tower = a.TowerSiteId, Mac = a.MacAddress, Ip = a.ManagementIp }).ToListAsync());
            endpoints.AddRange(await _context.PtpLinks.AsNoTracking().Select(a => new Endpoint
            { Kind = DiscoveryInventory.PtpKind, Id = a.Id, Tower = a.FromTowerSiteId, Mac = a.FromMac, Ip = a.FromIp }).ToListAsync());
            endpoints.AddRange(await _context.PtpLinks.AsNoTracking().Select(a => new Endpoint
            { Kind = DiscoveryInventory.PtpKind, Id = a.Id, IsTo = true, Tower = a.ToTowerSiteId, Mac = a.ToMac, Ip = a.ToIp }).ToListAsync());
            return endpoints;
        }

        private async Task MergeCoreAsync(MikroTikDevice device, TowerSite tower,
            List<RouterNeighbor> neighbors, TowerAdoptionReport report)
        {
            var endpoints = await EndpointsAsync();
            var owners = await _context.DiscoveryOwnerships.AsNoTracking().ToListAsync();
            var trackedOwners = _context.ChangeTracker.Entries<DiscoveryOwnership>()
                .Where(e => e.State != EntityState.Added).ToDictionary(e => e.Entity.Id);
            for (var i = 0; i < owners.Count; i++)
            {
                if (trackedOwners.TryGetValue(owners[i].Id, out var entry))
                {
                    entry.CurrentValues.SetValues(owners[i]);
                    entry.OriginalValues.SetValues(owners[i]);
                    owners[i] = entry.Entity;
                }
                else _context.DiscoveryOwnerships.Attach(owners[i]);
            }
            var servers = (await _context.MikroTikDevices.Select(d => new { d.IpAddress, d.VpnIp, d.PublicIp }).ToListAsync())
                .SelectMany(d => new[] { d.IpAddress, d.VpnIp, d.PublicIp }).Select(DiscoveryInventory.Ip)
                .Where(ip => ip != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var equipment = (neighbors ?? new List<RouterNeighbor>()).Where(IsEquipment).ToList();
            var conflictingIps = equipment.Where(n => DiscoveryInventory.Ip(n.Address) != null && DiscoveryInventory.Mac(n.MacAddress) != null)
                .GroupBy(n => DiscoveryInventory.Ip(n.Address)).Where(g => g.Select(n => DiscoveryInventory.Mac(n.MacAddress)).Distinct().Count() > 1)
                .Select(g => g.Key).ToHashSet();
            var counted = new HashSet<string>();
            foreach (var n in equipment)
            {
                var mac = DiscoveryInventory.Mac(n.MacAddress);
                var ip = DiscoveryInventory.Ip(n.Address);
                var identity = DiscoveryInventory.Identity(mac, tower.Id, ip);
                if (identity == null) { Skip(report, "جار بلا هوية صالحة؛ لم تُنشأ بطاقة"); continue; }
                if (!counted.Add(identity)) continue;
                report.EquipmentSeen++;
                if (ip != null && servers.Contains(ip)) { Skip(report, "الجار سيرفر مسجّل؛ لم يُكرر في جرد التجهيزات"); continue; }
                var existingMacs = endpoints.Where(e => ip != null && e.Tower == tower.Id && DiscoveryInventory.Ip(e.Ip) == ip)
                    .Select(e => DiscoveryInventory.Mac(e.Mac)).Where(m => m != null).Distinct().ToList();
                if (ip != null && (conflictingIps.Contains(ip) || existingMacs.Count > 1
                    || mac != null && existingMacs.Any(m => m != mac)))
                { Skip(report, "عنوان مشترك بين أكثر من MAC؛ يلزم تحقق يدوي"); continue; }
                var classification = Classify(n);
                bool Known(string inventoryKind) => owners.Any(o => o.Kind == inventoryKind
                        && (o.Identity == identity || (ip != null && o.TowerSiteId == tower.Id && o.ObservedIp == ip
                            && (mac == null || o.MacAddress == null || o.MacAddress == mac))))
                    || endpoints.Any(e => e.Kind == inventoryKind && (mac != null && DiscoveryInventory.Mac(e.Mac) == mac
                        || ip != null && e.Tower == tower.Id && DiscoveryInventory.Ip(e.Ip) == ip
                            && (mac == null || DiscoveryInventory.Mac(e.Mac) == null || DiscoveryInventory.Mac(e.Mac) == mac)));
                var kind = classification.Vendor != null || Known(DiscoveryInventory.RadioKind)
                    ? DiscoveryInventory.RadioKind : DiscoveryInventory.AccessPointKind;
                await MergeOneAsync(kind, classification.Vendor, classification.PtpOnly, device, tower, n, mac, ip, identity, endpoints, owners, report);
                if (classification.PtpOnly || Known(DiscoveryInventory.PtpKind))
                    await MergeOneAsync(DiscoveryInventory.PtpKind, classification.Vendor, true, device, tower, n, mac, ip, identity, endpoints, owners, report);
            }
            await _context.SaveChangesAsync();
        }

        private async Task MergeOneAsync(string kind, string vendor, bool ptpOnly, MikroTikDevice device,
            TowerSite tower, RouterNeighbor n, string mac, string ip, string identity,
            List<Endpoint> endpoints, List<DiscoveryOwnership> owners, TowerAdoptionReport report)
        {
            var owner = owners.FirstOrDefault(o => o.Kind == kind && o.Identity == identity);
            if (mac == null && ip != null && owner != null && endpoints.Any(e => e.Kind == kind
                && e.Tower == tower.Id && DiscoveryInventory.Ip(e.Ip) == ip
                && (e.Id != owner.TargetId || e.IsTo != owner.TargetIsTo)))
            { Skip(report, "عنوان اكتشاف له أكثر من بطاقة محتملة؛ لم يُدمج"); return; }
            if (mac == null && owner != null && !owner.IsSuppressed && owner.ObservedIp != ip)
            { Skip(report, "عنوان قديم بلا MAC يؤكد الهوية؛ يلزم تحقق يدوي"); return; }
            Endpoint match = null;
            if (owner == null && mac != null)
            {
                var matches = endpoints.Where(e => e.Kind == kind && DiscoveryInventory.Mac(e.Mac) == mac).ToList();
                if (matches.Count > 1) { Skip(report, "MAC مسجّل على أكثر من بطاقة؛ لم يُعدّل الجرد"); return; }
                match = matches.SingleOrDefault();
            }
            if (owner == null && match == null && ip != null)
            {
                var atIp = endpoints.Where(e => e.Kind == kind && e.Tower == tower.Id && DiscoveryInventory.Ip(e.Ip) == ip).ToList();
                var ipOwners = owners.Where(o => o.Kind == kind && o.TowerSiteId == tower.Id && o.ObservedIp == ip).ToList();
                if (atIp.Count > 1 || (mac != null && (atIp.Any(e => DiscoveryInventory.Mac(e.Mac) is string m && m != mac)
                    || ipOwners.Any(o => o.MacAddress != null && o.MacAddress != mac))))
                { Skip(report, "تعارض MAC على عنوان الإدارة؛ لم تُدمج بطاقتان"); return; }
                if (ipOwners.Select(o => (o.TargetId, o.TargetIsTo))
                    .Concat(atIp.Select(e => ((int?)e.Id, e.IsTo))).Distinct().Count() > 1)
                { Skip(report, "عنوان اكتشاف ملتبس؛ يلزم تحقق يدوي"); return; }
                owner = ipOwners.FirstOrDefault();
                match = atIp.SingleOrDefault();
            }
            if (owner != null)
            {
                if (owner.IsSuppressed) { report.Suppressed++; Skip(report, "بطاقة محذوفة سابقاً؛ مُنعت إعادة اكتشافها"); return; }
                match = endpoints.FirstOrDefault(e => e.Kind == kind && e.Id == owner.TargetId && e.IsTo == owner.TargetIsTo);
                if (match == null)
                {
                    owner.IsSuppressed = true;
                    report.Suppressed++;
                    Skip(report, "بطاقة اكتشاف أزيلت؛ لن يُعاد إنشاؤها");
                    return;
                }
            }
            if (match != null && owner == null)
                owner = owners.FirstOrDefault(o => o.Kind == kind && o.TargetId == match.Id && o.TargetIsTo == match.IsTo);
            if (owner?.IsSuppressed == true) { report.Suppressed++; Skip(report, "بطاقة محذوفة سابقاً؛ مُنعت إعادة اكتشافها"); return; }

            bool added = match == null;
            if (added)
            {
                match = await CreateEndpointAsync(kind, vendor, ptpOnly, tower, device, n, mac, ip);
                endpoints.Add(match);
            }
            if (owner == null)
            {
                owner = new DiscoveryOwnership
                {
                    Kind = kind, Identity = identity, TargetId = match.Id, TargetIsTo = match.IsTo,
                    TowerSiteId = tower.Id, MacAddress = mac, ObservedIp = ip, IsManual = !added
                };
                owners.Add(owner);
                _context.DiscoveryOwnerships.Add(owner);
            }
            else if (owner.Identity != identity && !owners.Any(o => o.Kind == kind && o.Identity == identity))
            {
                var alias = new DiscoveryOwnership
                {
                    Kind = kind, Identity = identity, TargetId = match.Id, TargetIsTo = match.IsTo,
                    TowerSiteId = tower.Id, MacAddress = mac ?? owner.MacAddress, ObservedIp = ip,
                    IsManual = owner.IsManual
                };
                owners.Add(alias);
                _context.DiscoveryOwnerships.Add(alias);
            }
            var related = owners.Where(o => o.Kind == kind && o.TargetId == match.Id && o.TargetIsTo == match.IsTo).ToList();
            var manual = related.Any(o => o.IsManual) || (!added && DiscoveryInventory.Ip(match.Ip) != owner.ObservedIp);
            foreach (var row in related)
            {
                row.IsManual |= manual;
                if (mac != null) row.MacAddress ??= mac;
            }
            if (match.Tower != tower.Id)
                Note(report, "البطاقة في برجٍ آخر؛ احتُفظ بموقعها ولم تُكرر");
            if (!added)
            {
                Patch(match, "LastSeenAt", DateTime.Now);
                if (!manual && ip != null)
                {
                    Patch(match, kind == DiscoveryInventory.PtpKind ? (match.IsTo ? "ToIp" : "FromIp") : "ManagementIp", ip);
                    match.Ip = ip;
                    foreach (var row in related) row.ObservedIp = ip;
                }
                if (!manual && mac != null && DiscoveryInventory.Mac(match.Mac) == null)
                {
                    Patch(match, kind == DiscoveryInventory.PtpKind ? (match.IsTo ? "ToMac" : "FromMac") : "MacAddress", mac);
                    match.Mac = mac;
                }
            }
            if (kind == DiscoveryInventory.AccessPointKind) { if (added) report.EquipmentAdded++; else report.EquipmentRefreshed++; }
            else if (kind == DiscoveryInventory.RadioKind) { if (added) report.RadiosAdded++; else report.RadiosRefreshed++; }
            else { if (added) report.PtpDraftsAdded++; else report.PtpDraftsRefreshed++; }
        }

        private async Task<Endpoint> CreateEndpointAsync(string kind, string vendor, bool ptpOnly, TowerSite tower,
            MikroTikDevice device, RouterNeighbor n, string mac, string ip)
        {
            int id;
            var note = DiscoveryNote(device, n);
            if (kind == DiscoveryInventory.AccessPointKind)
            {
                var row = new AccessPoint { Name = Truncate(EquipmentName(n), 150), TowerSiteId = tower.Id,
                    Model = Truncate(n.Model, 100), ManagementIp = ip, MacAddress = mac,
                    Status = "Unknown", LastSeenAt = DateTime.Now, Notes = Truncate(note, 300), CreatedAt = DateTime.Now };
                _context.AccessPoints.Add(row);
                await _context.SaveChangesAsync();
                id = row.Id;
            }
            else if (kind == DiscoveryInventory.RadioKind)
            {
                var row = new RadioDevice { Name = Truncate(EquipmentName(n), 120), TowerSiteId = tower.Id,
                    Vendor = vendor, Role = "Unknown", Kind = ptpOnly ? "PtP" : "Unknown", Model = Truncate(n.Model, 96),
                    ManagementIp = ip ?? string.Empty, MacAddress = mac, Port = vendor == "MikroTik" ? 8728 : 443,
                    UseTls = vendor != "MikroTik", Status = "NeedsConfig", LastSeenAt = DateTime.Now,
                    LastError = "يلزم إعداد بيانات الوصول قبل القراءة", Notes = Truncate(note, 300) };
                _context.RadioDevices.Add(row);
                await _context.SaveChangesAsync();
                id = row.Id;
            }
            else
            {
                var row = new PtpLink { Name = Truncate("مسودة — الطرف المقابل غير متحقق: " + EquipmentName(n), 150),
                    FromTowerSiteId = tower.Id, FromEndpoint = Truncate(EquipmentName(n), 120), FromModel = Truncate(n.Model, 96),
                    FromIp = ip, FromMac = mac, FromPort = Truncate(n.Interface, 40), LinkRole = "Unknown", Status = "Unknown",
                    Notes = Truncate("مسودة غير مكتملة؛ ظهور MNDP لا يثبت موقع الطرف المقابل أو اتصال برجين. " + note, 600) };
                _context.PtpLinks.Add(row);
                await _context.SaveChangesAsync();
                id = row.Id;
            }
            return new Endpoint { Kind = kind, Id = id, Tower = tower.Id, Mac = mac, Ip = ip };
        }

        private void Patch(Endpoint endpoint, string property, object value)
        {
            object entity = endpoint.Kind == DiscoveryInventory.AccessPointKind
                ? _context.AccessPoints.Local.FirstOrDefault(e => e.Id == endpoint.Id) ?? new AccessPoint { Id = endpoint.Id }
                : endpoint.Kind == DiscoveryInventory.RadioKind
                    ? _context.RadioDevices.Local.FirstOrDefault(e => e.Id == endpoint.Id) ?? new RadioDevice { Id = endpoint.Id }
                    : _context.PtpLinks.Local.FirstOrDefault(e => e.Id == endpoint.Id) ?? new PtpLink { Id = endpoint.Id };
            var entry = _context.Entry(entity);
            if (entry.State == EntityState.Detached) _context.Attach(entity);
            entry.Property(property).CurrentValue = value;
            entry.Property(property).IsModified = true;
        }

        private static void Skip(TowerAdoptionReport report, string message)
        {
            report.Skipped++;
            Note(report, message);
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
