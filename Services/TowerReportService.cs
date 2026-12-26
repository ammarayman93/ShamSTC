using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// «برج 360»: كل ما يعرفه النظام عن برج في شاشة واحدة — عتاده، عائلته من الأبراج،
    /// مشتركوته، عايدُه، تذاكرُه المفتوحة، ونقاط الخطر فيه.
    /// كل الحسابات تُترجَم إلى SQL بسلسلة استعلامات قليلة ثابتة العدد (لا N+1 لكل برج
    /// ولا لكل مشترك)، والمخرجات DTO مسطّح فلا تدور المراجع في JSON ولا يخرج سرّ.
    ///
    /// قاعدتان للنطاق هنا، لا واحدة، لأن ما يُعرض نوعان:
    /// <list type="bullet">
    /// <item><b>العتادُ</b> (برجٌ، راوترٌ، نقطة وصول، بطاقة، وصلة، حزمة عناوين) يُحاسَب
    /// بقاعدة <see cref="BranchScopeService.SeesAsset"/>: البرجُ بلا مركزٍ عهدةُ الشركة
    /// كلها، فمَن قُسِّمت مراكزُه لاحقاً لا تُسقِط ترقيةٌ بقيةَ الشبكة من الوجود.</item>
    /// <item><b>الناسُ والمالُ</b> (مشتركٌ، اشتراكٌ، فاتورةٌ، تذكرةٌ) يُحاسَب بقاعدة
    /// <see cref="Filter"/> الصارمة على مركز العميل: برجٌ في نطاق الموظف لا يُسرّبُ
    /// أسماءَ مَن على أجهزةِهِ من مركزٍ جارٍ ولا مجاميعَ أموالِهم.</item>
    /// </list>
    /// </summary>
    public class TowerReportService
    {
        /// <summary>آخر قياس قديم بعد هذه المدة يُعدّ «لا بيانات حية» لا «جهاز حيّ».</summary>
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

        /// <summary>إشارة أقل من هذا الحد (dBm) تستحق زيارة فنية.</summary>
        private const double WeakSignalDbm = -70;

        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public TowerReportService(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        // ======================= لوحة الأبراج =======================

        public async Task<List<TowerBoardRowDto>> GetBoard()
        {
            var now = DateTime.Now;
            var scope = await _branches.CurrentAsync();

            var towers = await _context.TowerSites.AsNoTracking()
                .OrderBy(t => t.Region).ThenBy(t => t.Name)
                .Select(t => new TowerInfoDto
                {
                    Id = t.Id, Name = t.Name, Code = t.Code, Region = t.Region,
                    Location = t.Location, Latitude = t.Latitude, Longitude = t.Longitude,
                    IsActive = t.IsActive, Notes = t.Notes, CreatedAt = t.CreatedAt,
                    BranchId = t.BranchId
                })
                .ToListAsync();

            // البرجُ عتادٌ لا مشتركٌ: ما لم يُنسَب إلى مركزٍ يبقى عهدةَ الشركة كلِّها،
            // وإلا كانت الترقيةُ تُسقط نصفَ الشبكة من غرفةِ العمليات قبل أن يُقسَّم شيء.
            towers = towers.Where(t => BranchScopeService.SeesAsset(scope, t.BranchId)).ToList();

            var result = towers.Select(t => new TowerBoardRowDto
            {
                Tower = t,
                HasCoords = t.Latitude != null && t.Longitude != null,
                Status = t.IsActive ? "Unknown" : "Disabled"
            }).ToList();

            if (towers.Count == 0) return result;

            var apStats = await _context.AccessPoints.AsNoTracking()
                .Select(a => new
                {
                    TowerId = a.TowerSiteId,
                    Online = a.Status == "Online"
                })
                .ToListAsync();

            var routerReadings = await _context.NasRouters.AsNoTracking()
                .Where(r => r.TowerSiteId != null)
                .Select(r => new
                {
                    r.TowerSiteId, r.Status, r.LastSeenAt, r.ActiveSessions,
                    HasMetrics = r.CpuLoadPercent != null && r.MemoryUsedPercent != null && r.UptimeSeconds != null,
                    DeviceOnline = r.MikroTikDevice != null ? (bool?)r.MikroTikDevice.IsOnline : null,
                    DeviceLastCheckedAt = r.MikroTikDevice != null ? r.MikroTikDevice.LastCheckedAt : null,
                    DeviceEnabled = r.MikroTikDevice != null ? (bool?)r.MikroTikDevice.IsEnabled : null
                })
                .ToListAsync();
            var routerStats = routerReadings.Select(r => new
            {
                r.TowerSiteId, r.ActiveSessions,
                Reading = TowerRouterStatus.Resolve(r.Status, r.LastSeenAt, r.DeviceOnline,
                    r.DeviceLastCheckedAt, r.DeviceEnabled, now, r.HasMetrics)
            }).ToList();

            var linkStats = await _context.PtpLinks.AsNoTracking()
                .Select(l => new { l.FromTowerSiteId, l.ToTowerSiteId, l.Status })
                .ToListAsync();

            var poolStats = await _context.IpPools.AsNoTracking()
                .Where(p => p.TowerSiteId != null)
                .Select(p => new { p.TowerSiteId, Used = p.Assignments.Count })
                .ToListAsync();

            var radioStats = await _context.RadioDevices.AsNoTracking()
                .Select(r => new
                {
                    r.TowerSiteId, r.ClientId, Online = r.Status == "Online",
                    OwnerBranchId = r.Client.BranchId
                })
                .ToListAsync();

            // جردُ أجهزةِ المشتركين في مسحةٍ واحدةٍ تحملُ مركزَ صاحبِ الجهاز: عددُ العلبةِ
            // على جدارِ البرجِ عتادٌ، ومن يملكُها ناسٌ بمركزِه. بلا هذه العمودِ لا يُعرَفَ
            // أيُّ عدَدٍ يُسرَّبُ من مركزٍ جارٍ حين تعدُّ اللوحةُ ما لا تُريهُ الصفحة.
            var cpeRows = await _context.SubscriberCpes.AsNoTracking()
                .Where(c => c.AccessPointId != null)
                .Select(c => new
                {
                    c.ClientId, TowerId = c.AccessPoint.TowerSiteId,
                    ClientBranchId = c.Client.BranchId, c.Status, c.SignalLevel
                })
                .ToListAsync();

            // تذاكر مفتوحة منسوبة لبرج عبر جهاز CPE المسجَّل لصاحب التذكرة.
            // زوج (عميل، برج) مميز في SQL ثم العدّ في الذاكرة — الاستعلام الفرعي المتداخل
            // داخل projection لا يترجم بثقة عبر مزوّد MySQL.
            var clientTowers = cpeRows
                .Select(c => new { c.ClientId, c.TowerId })
                .Distinct()
                .ToList();

            var towerOfClients = clientTowers
                .GroupBy(x => x.ClientId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.TowerId).Distinct().ToList());

            var cpeStatsByTower = cpeRows
                .Where(c => SeesPerson(scope, c.ClientBranchId))
                .GroupBy(c => c.TowerId)
                .ToDictionary(g => g.Key, g => new
                {
                    Total = g.Count(),
                    Online = g.Count(c => c.Status == "Online"),
                    Weak = g.Count(c => c.SignalLevel != null && c.SignalLevel <= WeakSignalDbm)
                });

            // بطاقةُ راديو عند مشتركٍ يخدمه البرج تُعَدّ من عتاده كما يُعَدّ جهازُه:
            // الاستقبالُ عند السطح طرفٌ من سلسلة هذا البرج، وإن تُرِكت بطاقتُه بلا برج.
            // وصاحبُها ناسٌ بمركزِه، فلا تعدُّها اللوحةُ لموظفٍ لا يرى صاحبه ولا توريهِ الصفحة.
            var radioCountByTower = new Dictionary<int, int>();
            var radioOnlineByTower = new Dictionary<int, int>();
            void CountRadio(int towerKey, bool online)
            {
                radioCountByTower.TryGetValue(towerKey, out var c);
                radioCountByTower[towerKey] = c + 1;
                if (!online) return;
                radioOnlineByTower.TryGetValue(towerKey, out var o);
                radioOnlineByTower[towerKey] = o + 1;
            }
            foreach (var r in radioStats)
            {
                if (r.TowerSiteId != null)
                {
                    CountRadio(r.TowerSiteId.Value, r.Online);
                    continue;
                }
                if (r.ClientId == null || !SeesPerson(scope, r.OwnerBranchId)) continue;
                if (towerOfClients.TryGetValue(r.ClientId.Value, out var towersOfRadio))
                    foreach (var t in towersOfRadio) CountRadio(t, r.Online);
            }

            var openTicketClients = await _context.Tickets.AsNoTracking()
                .Where(t => t.Status != "Closed" && t.Status != "Resolved")
                .Select(t => new { t.ClientId, ClientBranchId = t.Client.BranchId })
                .Distinct()
                .ToListAsync();

            var ticketCountByTower = new Dictionary<int, int>();
            foreach (var ticket in openTicketClients)
            {
                if (!SeesPerson(scope, ticket.ClientBranchId)) continue;
                if (!towerOfClients.TryGetValue(ticket.ClientId, out var towerIds)) continue;
                foreach (var towerId in towerIds)
                {
                    ticketCountByTower.TryGetValue(towerId, out var c);
                    ticketCountByTower[towerId] = c + 1;
                }
            }

            foreach (var row in result)
            {
                var id = row.Tower.Id;

                var trs = routerStats.Where(r => r.TowerSiteId == id).ToList();
                row.RouterCount = trs.Count;
                row.RoutersOnline = trs.Count(r => r.Reading.Status == "Online");
                row.ActiveSessions = trs.Sum(r => r.ActiveSessions ?? 0);
                row.StaleTelemetry = trs.Any(r => r.Reading.IsStale);
                row.TelemetryEverRead = trs.Any(r => r.Reading.TelemetryEverRead);

                // اللوحةُ كانت تقولُ «قديمةٌ» ولا تقولُ من كم: «قديمةٌ» بعدَ ستَّ
                // عشرةَ دقيقةً غيرُ «قديمةٍ» بعدَ أربعةِ أيامٍ، والفارقُ بينهما قرارُ إرسالِ فنّيٍّ.
                var tele = TowerTelemetry.Resolve(trs.Select(r => r.Reading), now);
                row.TelemetryAt = tele.LastReadingAt;
                row.TelemetryAgeMinutes = tele.AgeMinutes;
                row.TelemetryState = tele.State;
                row.TelemetrySource = tele.Source;

                var tas = apStats.Where(a => a.TowerId == id).ToList();
                row.ApCount = tas.Count;
                row.ApsOnline = tas.Count(a => a.Online);
                cpeStatsByTower.TryGetValue(id, out var cps);
                row.CpeCount = cps?.Total ?? 0;
                row.CpeOnline = cps?.Online ?? 0;
                row.WeakSignals = cps?.Weak ?? 0;

                radioCountByTower.TryGetValue(id, out var radios);
                radioOnlineByTower.TryGetValue(id, out var radiosOnline);
                row.RadioCount = radios;
                row.RadiosOnline = radiosOnline;

                var tls = linkStats.Where(l => l.FromTowerSiteId == id || l.ToTowerSiteId == id).ToList();
                row.LinkCount = tls.Count;
                row.LinksDown = tls.Count(l => l.Status == "Offline");

                row.IpAssigned = poolStats.Where(p => p.TowerSiteId == id).Sum(p => p.Used);
                ticketCountByTower.TryGetValue(id, out var tickets);
                row.OpenTickets = tickets;

                row.Status = !row.Tower.IsActive ? "Disabled"
                    : row.LinksDown > 0 ? "Critical"
                    : row.RoutersOnline > 0 ? "Online"
                    : trs.Count > 0 && trs.All(r => r.Reading.Status == "Disabled") ? "Disabled"
                    : trs.Any(r => r.Reading.Status == "Unreachable") ? "Unreachable"
                    : "Unknown";
            }

            return result;
        }

        // ======================= تقرير برج واحد =======================

        public async Task<TowerReportDto> GetReport(int towerId)
        {
            var scope = await _branches.CurrentAsync();

            var tower = await _context.TowerSites.AsNoTracking()
                .Where(t => t.Id == towerId)
                .Select(t => new TowerInfoDto
                {
                    Id = t.Id, Name = t.Name, Code = t.Code, Region = t.Region,
                    Location = t.Location, Latitude = t.Latitude, Longitude = t.Longitude,
                    IsActive = t.IsActive, Notes = t.Notes, CreatedAt = t.CreatedAt,
                    BranchId = t.BranchId
                })
                .FirstOrDefaultAsync();

            if (tower == null) return null;

            // رقمُ البرج في شريط العنوان لا يفتح برجَ مركزٍ جارٍ: رفضٌ (٤٠٣) لا «غير
            // موجود» — السطرُ موجودٌ وصاحبُ السؤالِ ليس مَن يُخبَرُ به.
            _branches.EnsureAssetVisible(scope, tower.BranchId, "البرج");

            var now = DateTime.Now;
            var monthStart = new DateTime(now.Year, now.Month, 1);

            var routers = await _context.NasRouters.AsNoTracking()
                .Where(r => r.TowerSiteId == towerId)
                .OrderBy(r => r.Name)
                .Select(r => new TowerRouterDto
                {
                    Id = r.Id, Name = r.Name, NasIdentifier = r.NasIdentifier,
                    ManagementIp = r.ManagementIp, VpnIp = r.VpnIp, RouterOsVersion = r.RouterOsVersion,
                    Status = r.Status, LastSeenAt = r.LastSeenAt, CpuLoadPercent = r.CpuLoadPercent,
                    MemoryUsedPercent = r.MemoryUsedPercent, UptimeSeconds = r.UptimeSeconds,
                    ActiveSessions = r.ActiveSessions, Notes = r.Notes,
                    DeviceId = r.MikroTikDeviceId,
                    DeviceName = r.MikroTikDevice.Name,
                    DeviceOnline = r.MikroTikDevice != null ? r.MikroTikDevice.IsOnline : (bool?)null,
                    DeviceLastCheckedAt = r.MikroTikDevice != null ? r.MikroTikDevice.LastCheckedAt : null,
                    DeviceEnabled = r.MikroTikDevice != null ? (bool?)r.MikroTikDevice.IsEnabled : null
                })
                .ToListAsync();

            // الساعةُ الحيّةُ تُبنى من قرارِ كلِّ راوترٍ بعدَ أن يُقرَّرَ، لا من سطرِ
            // القياساتِ نفسِهِ: حكمُ البرجِ وحكمُ الراوترِ من شاهدٍ واحدٍ فلا ينحرفانِ.
            var readings = new List<TowerRouterStatus>();
            foreach (var router in routers)
            {
                var reading = TowerRouterStatus.Resolve(router.Status, router.LastSeenAt, router.DeviceOnline,
                    router.DeviceLastCheckedAt, router.DeviceEnabled, now,
                    router.CpuLoadPercent != null && router.MemoryUsedPercent != null && router.UptimeSeconds != null);
                router.Status = reading.Status;
                router.StatusSource = reading.Source;
                router.LastSeenAt = reading.LastSeenAt;
                router.IsStale = reading.IsStale;
                router.ReachabilityIsStale = reading.ReachabilityIsStale;
                router.DeviceIsStale = reading.DeviceIsStale;
                router.DeviceOnline = reading.DeviceOnline;
                readings.Add(reading);
            }

            var accessPoints = await _context.AccessPoints.AsNoTracking()
                .Where(a => a.TowerSiteId == towerId)
                .OrderBy(a => a.Name)
                .Select(a => new TowerApDto
                {
                    Id = a.Id, Name = a.Name, Model = a.Model, Ssid = a.Ssid,
                    ManagementIp = a.ManagementIp, Status = a.Status, LastSeenAt = a.LastSeenAt,
                    Notes = a.Notes
                })
                .ToListAsync();

            var apIds = accessPoints.Select(a => a.Id).ToList();

            // جهازُ البرجِ عتادٌ في نطاقه، وصاحبُ الجهازِ مشتركٌ بمركزِه: قد ينقلُ الفنيُّ
            // جهازاً أو يُبرِجَ بطاقةً فيبقى سطرٌ لمالكٍ جارٍ. القائمةُ تُقرأُ على مركزِ
            // صاحبِ الجهازِ لا على مركزِ الجدارِ الذي يعلو عليه، فلا تُسرَّبُ أسماءٌ ولا
            // أرقامُ هواتفَ، وتبقى الخلاصةُ عدّاً لما يُعرَضُ لا لما يُحمَلُ من القاعدةِ.
            var cpes = await _branches.Filter(
                    _context.SubscriberCpes.AsNoTracking()
                        .Where(c => c.AccessPointId != null && apIds.Contains(c.AccessPointId.Value)),
                    scope, c => c.Client.BranchId)
                .OrderBy(c => c.SignalLevel ?? 0)
                .Select(c => new TowerCpeDto
                {
                    Id = c.Id, ClientId = c.ClientId, Model = c.Model, SerialNumber = c.SerialNumber,
                    MacAddress = c.MacAddress, ManagementIp = c.ManagementIp, Status = c.Status,
                    LastSeenAt = c.LastSeenAt, SignalLevel = c.SignalLevel, InstalledAt = c.InstalledAt,
                    Notes = c.Notes, AccessPointId = c.AccessPointId,
                    AccessPointName = c.AccessPoint.Name,
                    ClientName = c.Client.FullName, ClientUsername = c.Client.Username,
                    ClientPhone = c.Client.Phone, ServerId = c.Client.MikroTikServerId
                })
                .ToListAsync();

            // عدَدُ الأجهزةِ على كلِّ نقطةٍ يُحصَى من القائمةِ المعروضةِ لا من القاعدةِ:
            // نقطةٌ تخدمُ خمسةً منها اثنانِ في مركزِ الطالبِ لا تقولُ «خمسةٌ» ثم تسردُ
            // اثنين، والفرقُ بين الرقمين هو التسريبُ نفسُهُ في ثوبِ عدَدٍ لا اسمٍ.
            foreach (var ap in accessPoints)
            {
                var owned = cpes.Where(c => c.AccessPointId == ap.Id).ToList();
                ap.CpeCount = owned.Count;
                ap.CpeOnline = owned.Count(c => c.Status == "Online");
                var signals = owned.Where(c => c.SignalLevel != null).Select(c => c.SignalLevel.Value).ToList();
                if (signals.Count > 0) ap.AvgSignal = Math.Round(signals.Average(), 1);
            }

            var cpeSummary = new TowerCpeSummaryDto
            {
                Total = cpes.Count,
                Online = cpes.Count(c => c.Status == "Online"),
                Offline = cpes.Count(c => c.Status == "Offline"),
                Unknown = cpes.Count(c => c.Status != "Online" && c.Status != "Offline"),
                Weak = cpes.Count(c => c.SignalLevel != null && c.SignalLevel <= WeakSignalDbm),
                Weakest = cpes.Where(c => c.SignalLevel != null).Take(10).ToList()
            };
            var measured = cpes.Where(c => c.SignalLevel != null).Select(c => c.SignalLevel.Value).ToList();
            if (measured.Count > 0) cpeSummary.AvgSignal = Math.Round(measured.Average(), 1);

            var links = await _context.PtpLinks.AsNoTracking()
                .Where(l => l.FromTowerSiteId == towerId || l.ToTowerSiteId == towerId)
                .OrderBy(l => l.Name)
                .Select(l => new TowerLinkDto
                {
                    Id = l.Id, Name = l.Name, Status = l.Status, LinkRole = l.LinkRole,
                    Band = l.Band, Frequency = l.Frequency, ChannelWidth = l.ChannelWidth,
                    Modulation = l.Modulation, DistanceKm = l.DistanceKm, CapacityMbps = l.CapacityMbps,
                    IsBackup = l.IsBackup, IsExternalTower = l.IsExternalTower,
                    FromIp = l.FromIp, ToIp = l.ToIp, FromPort = l.FromPort, ToPort = l.ToPort,
                    FromModel = l.FromModel, ToModel = l.ToModel,
                    TxMbps = l.TxMbps, RxMbps = l.RxMbps, UtilizationPercent = l.UtilizationPercent,
                    SignalDbm = l.SignalDbm, ErrorSeconds = l.ErrorSeconds,
                    LastSeenAt = l.LastSeenAt, LastUpAt = l.LastUpAt, LastDownAt = l.LastDownAt,
                    Notes = l.Notes,
                    FromTowerId = l.FromTowerSiteId,
                    FromTowerName = l.FromTowerSite != null ? l.FromTowerSite.Name : l.FromEndpoint,
                    ToTowerId = l.ToTowerSiteId,
                    ToTowerName = l.ToTowerSite != null ? l.ToTowerSite.Name : l.ToEndpoint
                })
                .ToListAsync();

            var pools = await _context.IpPools.AsNoTracking()
                .Where(p => p.TowerSiteId == towerId)
                .OrderBy(p => p.Name)
                .Select(p => new TowerPoolDto
                {
                    Id = p.Id, Name = p.Name, Subnet = p.Subnet, Gateway = p.Gateway,
                    PoolType = p.PoolType, VlanId = p.VlanId, Dns1 = p.Dns1, Dns2 = p.Dns2,
                    IsActive = p.IsActive, Notes = p.Notes,
                    Assigned = p.Assignments.Count
                })
                .ToListAsync();

            foreach (var pool in pools)
            {
                pool.AddressCount = UsableHosts(pool.Subnet);
                if (pool.AddressCount is > 0)
                    pool.UsedPercent = Math.Round(pool.Assigned * 100d / pool.AddressCount.Value, 1);
            }

            // مشتركو البرج = صاحبُ جهاز CPE على نقاط وصوله + صاحبُ حساب يستضيفه راوتر البرج
            var deviceIds = routers.Where(r => r.DeviceId != null).Select(r => r.DeviceId.Value).ToList();

            var cpeClientIds = cpes.Select(c => c.ClientId).Distinct().ToList();
            var homedClientIds = deviceIds.Count == 0
                ? new List<int>()
                : await _branches.Filter(_context.Clients.AsNoTracking(), scope, c => c.BranchId)
                    .Where(c => c.MikroTikServerId != null && deviceIds.Contains(c.MikroTikServerId.Value))
                    .Select(c => c.Id).ToListAsync();

            var clientIds = cpeClientIds.Concat(homedClientIds).Distinct().ToList();

            // بطاقاتُ الوصول الموصولة بهذا البرج: ما سُجِّل للبرج مباشرة، وما لم يُبرجَد
            // لكن صاحبه مشتركٌ هنا — الاستقبالُ عند السطح طرفٌ من سلسلة هذا البرج.
            // عمودُ كلمةِ المرورِ لا يُذكَر في السلسلة كلها، فلا يفكّ تشفيرَه شيء.
            // الشرطُ صيغةٌ واحدةٌ لا Where متسلسلة: التتابعُ يعني «و» فتُقصى بطاقةُ
            // السطحِ دائمًا لأن برجَها فارغ، وتبقى اللوحةُ تعدُّها والصفحةُ لا تراها.
            // فرعُ المشتركين وحده يحمل Contains، فلا IN فارغة حين لا أحد في البرج.
            var cards = _context.RadioDevices.AsNoTracking();
            var radioRows = clientIds.Count == 0
                ? cards.Where(r => r.TowerSiteId == towerId)
                : cards.Where(r => r.TowerSiteId == towerId
                    || (r.TowerSiteId == null && r.ClientId != null && clientIds.Contains(r.ClientId.Value)));

            var radios = await radioRows
                .OrderBy(r => r.Name)
                .Select(r => new TowerRadioDto
                {
                    Id = r.Id, Name = r.Name, Vendor = r.Vendor, Role = r.Role, Kind = r.Kind,
                    Model = r.Model, ManagementIp = r.ManagementIp, Port = r.Port,
                    Status = r.Status, LastSeenAt = r.LastSeenAt, LastError = r.LastError,
                    RadioEnabled = r.RadioEnabled, FrequencyMHz = r.FrequencyMHz,
                    ChannelWidthMHz = r.ChannelWidthMHz, TxPowerDbm = r.TxPowerDbm,
                    Ssid = r.Ssid, Mode = r.Mode, Firmware = r.Firmware,
                    SignalDbm = r.SignalDbm, TxMbps = r.TxMbps, RxMbps = r.RxMbps,
                    ConnectedClients = r.ConnectedClients, ConfigReadAt = r.ConfigReadAt,
                    Notes = r.Notes, TowerSiteId = r.TowerSiteId, ClientId = r.ClientId,
                    ClientName = r.Client.FullName
                })
                .ToListAsync();

            foreach (var r in radios)
            {
                r.Owner = r.TowerSiteId != null ? "Tower" : "Client";
                r.IsStale = r.ConfigReadAt == null || r.ConfigReadAt < now - StaleAfter;
            }

            // بطاقةٌ مثبّتةٌ على البرجِ عتادُهُ يرى صاحبُ البرجِ عددَها كما تعدُّهُ اللوحةُ،
            // لكن مالكَها إن كان من مركزٍ جارٍ فاسمُهُ ورقمُ سطرِهِ ليسا من عتادِهِ:
            // يُحجَبُ وصفُ الشخصِ لا السطرُ، فلا تنفصلُ عدّةُ اللوحةِ عن عدّةِ الصفحة.
            var cardOwners = await VisibleClientIdsAsync(scope,
                radios.Where(r => r.ClientId != null).Select(r => r.ClientId.Value).ToList());
            if (!scope.Unrestricted)
                foreach (var r in radios.Where(r => r.ClientId != null && !cardOwners.Contains(r.ClientId.Value)))
                {
                    r.ClientId = null;
                    r.ClientName = null;
                }

            // مطابقةُ البطاقة بالجرد بلا مفتاحٍ ثانٍ: العلبةُ واحدةٌ إن اتفق عنوانُ الإدارة
            // داخل البرج نفسه، فالتطابقُ هنا وصفٌ للقارئ لا مصدرُ حقيقةٍ جديدٌ ينحرف عن الجرد.
            var towerCards = radios.Where(r => r.TowerSiteId == towerId).ToList();
            foreach (var ap in accessPoints)
            {
                if (string.IsNullOrWhiteSpace(ap.ManagementIp)) continue;
                var ip = ap.ManagementIp.Trim();
                ap.RadioDeviceId = towerCards.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.ManagementIp)
                    && r.ManagementIp.Trim().Equals(ip, StringComparison.OrdinalIgnoreCase))?.Id;
            }
            foreach (var c in cpes)
                c.RadioDeviceId = radios.FirstOrDefault(r => r.ClientId == c.ClientId)?.Id;

            var subs = clientIds.Count == 0
                ? new List<Subscription>()
                : await _context.Subscriptions.AsNoTracking()
                    .Where(s => clientIds.Contains(s.ClientId))
                    .ToListAsync();

            var billing = clientIds.Count == 0
                ? null
                : await _context.Invoices.AsNoTracking()
                    .Where(i => clientIds.Contains(i.ClientId))
                    .GroupBy(i => 1)
                    .Select(g => new
                    {
                        MonthCollected = g.Where(i => i.IsPaid && i.PaidAt != null && i.PaidAt >= monthStart)
                            .Sum(i => (decimal?)i.Total) ?? 0m,
                        Outstanding = g.Where(i => !i.IsPaid).Sum(i => (decimal?)i.Total) ?? 0m,
                        Overdue = g.Count(i => !i.IsPaid && i.DueDate < now)
                    })
                    .FirstOrDefaultAsync();

            var planMix = clientIds.Count == 0
                ? new List<TowerPlanDto>()
                : await _context.Subscriptions.AsNoTracking()
                    .Where(s => clientIds.Contains(s.ClientId) && s.IsActive)
                    .GroupBy(s => s.Plan.Name)
                    .Select(g => new TowerPlanDto
                    {
                        Plan = g.Key,
                        Count = g.Count(),
                        Speed = g.Select(s => s.Plan.Speed).FirstOrDefault()
                    })
                    .OrderByDescending(x => x.Count)
                    .ToListAsync();

            var tickets = clientIds.Count == 0
                ? new List<TowerTicketDto>()
                : await _context.Tickets.AsNoTracking()
                    .Where(t => clientIds.Contains(t.ClientId))
                    .OrderByDescending(t => t.CreatedAt)
                    .Select(t => new TowerTicketDto
                    {
                        Id = t.Id, Title = t.Title, Status = t.Status, Priority = t.Priority,
                        Category = t.Category, CreatedAt = t.CreatedAt, ResolvedAt = t.ResolvedAt,
                        ClientName = t.Client.FullName,
                        IsOpen = t.Status != "Closed" && t.Status != "Resolved"
                    })
                    .ToListAsync();

            var issues = BuildIssues(tower, routers, accessPoints, cpeSummary, links, pools, radios, subs, tickets, now);

            var health = new TowerHealthDto
            {
                Issues = issues,
                Errors = issues.Count(i => i.Severity == "error"),
                Warnings = issues.Count(i => i.Severity == "warning")
            };
            health.Score = Math.Max(0, 100 - issues.Sum(i => i.Severity switch
            {
                "error" => 25,
                "warning" => 10,
                _ => 3
            }));
            health.Grade = health.Score >= 85 ? "good" : health.Score >= 60 ? "warn" : "bad";

            var summary = new TowerSummaryDto
            {
                RouterCount = routers.Count,
                RoutersOnline = routers.Count(r => r.Status == "Online"),
                ApCount = accessPoints.Count,
                ApsOnline = accessPoints.Count(a => a.Status == "Online"),
                RadioCount = radios.Count,
                RadiosOnline = radios.Count(r => r.Status == "Online"),
                SubscriberCount = clientIds.Count,
                ActiveSubscriptions = subs.Count(s => s.IsActive && s.EndDate >= now),
                ExpiringSoon = subs.Count(s => s.IsActive && s.EndDate >= now && s.EndDate <= now.AddDays(3)),
                ExpiredSubscriptions = subs.Count(s => s.EndDate < now),
                LinkCount = links.Count,
                LinksDown = links.Count(l => l.Status == "Offline"),
                OpenTickets = tickets.Count(t => t.IsOpen),
                ActiveSessions = routers.Sum(r => r.ActiveSessions ?? 0),
                MonthCollected = billing?.MonthCollected ?? 0m,
                Outstanding = billing?.Outstanding ?? 0m,
                OverdueInvoices = billing?.Overdue ?? 0,
                Health = health
            };

            return new TowerReportDto
            {
                Tower = tower,
                Summary = summary,
                Health = health,
                Telemetry = TowerTelemetry.Resolve(readings, now),
                Routers = routers,
                AccessPoints = accessPoints,
                CpeSummary = cpeSummary,
                Cpes = cpes,
                Links = links,
                Radios = radios,
                Pools = pools,
                PlanMix = planMix,
                Tickets = tickets.Take(50).ToList(),
                GeneratedAt = now
            };
        }

        // ======================= المساعدة =======================

        /// <summary>
        /// قاعدةُ «الناسِ» في العدّ: مشتركٌ بلا مركزٍ لا يراهُ موظفٌ مُقيَّدٌ كما لا تراهُ
        /// <see cref="BranchScopeService.Filter"/>، ونطاقُ المشرفِ مفتوحٌ فلا يُسألُ أحدٌ.
        /// </summary>
        private static bool SeesPerson(BranchScope scope, int? clientBranchId) =>
            scope == null || scope.Unrestricted || scope.Sees(clientBranchId);

        /// <summary>
        /// أيُّ هؤلاءِ العملاءِ داخلُ نطاقِ الطالبِ؟ سؤالٌ على مركزِ العميلِ لا على مركزِ
        /// البرجِ — قاعدةُ «الناسِ والمالِ» صارمةٌ فلا يستثنى فراغُ المركزِ كما يُستثنى
        /// العتادُ. النطاقُ المفتوحُ لا يسألُ القاعدةَ عن شيءٍ هو راؤهُ كلُّهُ.
        /// </summary>
        private async Task<HashSet<int>> VisibleClientIdsAsync(BranchScope scope, List<int> clientIds)
        {
            if (scope == null || scope.Unrestricted) return clientIds.ToHashSet();
            if (clientIds.Count == 0) return new HashSet<int>();

            var ids = clientIds.Distinct().ToList();
            var rows = await _branches.Filter(
                    _context.Clients.AsNoTracking().Where(c => ids.Contains(c.Id)), scope, c => c.BranchId)
                .Select(c => c.Id).ToListAsync();
            return rows.ToHashSet();
        }

        /// <summary>
        /// عدد العناوين المضيّفة في CIDR (بلا عنوان الشبكة ولا البث العام).
        /// null عند صيغة غير مفهومة — لا نجمد افتراضاً عن حجم نطاق كتبه بشر.
        /// </summary>
        public static int? UsableHosts(string cidr)
        {
            if (string.IsNullOrWhiteSpace(cidr)) return null;
            var parts = cidr.Trim().Split('/');
            if (parts.Length != 2) return null;
            if (!IPAddress.TryParse(parts[0], out var addr)) return null;
            if (!int.TryParse(parts[1], out var mask) || mask < 0 || mask > 32) return null;
            if (addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;

            var hosts = 1L << (32 - mask);
            if (hosts <= 2) return (int)hosts;
            if (hosts - 2 > int.MaxValue) return null;
            return (int)(hosts - 2);
        }

        private static List<TowerIssueDto> BuildIssues(
            TowerInfoDto tower,
            List<TowerRouterDto> routers,
            List<TowerApDto> accessPoints,
            TowerCpeSummaryDto cpeSummary,
            List<TowerLinkDto> links,
            List<TowerPoolDto> pools,
            List<TowerRadioDto> radios,
            List<Subscription> subs,
            List<TowerTicketDto> tickets,
            DateTime now)
        {
            var issues = new List<TowerIssueDto>();
            void Add(string severity, string message) => issues.Add(new TowerIssueDto { Severity = severity, Message = message });

            if (!tower.IsActive)
                Add("warning", "البرج معطّل في الجرد — أجهزته لا تظهر في حسابات التغطية");

            if (tower.Latitude == null || tower.Longitude == null)
                Add("info", "البرج بلا إحداثيات — لن يظهر على خريطة الشبكة");

            if (routers.Count == 0)
                Add("warning", "لا راوتر NAS مسجّل لهذا البرج");

            foreach (var r in routers)
            {
                if (r.DeviceId == null)
                    Add("info", $"«{r.Name}» غير مربوط بسجل جهاز MikroTik — لا يمكن التحكم به من المنصة");
                if (string.IsNullOrWhiteSpace(r.NasIdentifier))
                    Add("info", $"«{r.Name}» بلا NAS-Identifier — لن يُنسب إليه شيء في RADIUS");
                if (r.Status == "Unreachable")
                    Add("warning", $"تعذّر الوصول إلى راوتر «{r.Name}» عبر فحص الإدارة — لا يثبت ذلك انقطاع الخدمة");
                if (r.IsStale)
                    Add("warning", $"مقاييس SNMP لراوتر «{r.Name}» قديمة أو غير مكتملة — القيم المحفوظة ليست قياساً حياً");
                if (!r.IsStale && r.CpuLoadPercent >= 85)
                    Add("warning", $"معالج «{r.Name}» عند {r.CpuLoadPercent:0}% — قرب التشبّع");
                if (!r.IsStale && r.MemoryUsedPercent >= 90)
                    Add("warning", $"ذاكرة «{r.Name}» عند {r.MemoryUsedPercent:0}%");
            }

            foreach (var a in accessPoints)
            {
                if (a.CpeCount == 0)
                    Add("info", $"نقطة وصول «{a.Name}» بلا أي جهاز مشترك عليها");
                if (string.IsNullOrWhiteSpace(a.ManagementIp))
                    Add("info", $"نقطة وصول «{a.Name}» بلا IP إدارة");
                if (a.Status == "Offline")
                    Add("error", $"نقطة الوصول «{a.Name}» offline");
            }

            if (cpeSummary.Total == 0 && accessPoints.Count > 0)
                Add("warning", "لا أجهزة مشتركين مسجّلة على نقاط وصول هذا البرج");

            foreach (var r in radios)
            {
                if (r.Status == "Rejected")
                    Add("error", $"بطاقة الراديو «{r.Name}» ({r.ManagementIp}) رُفض الدخول إليها — بيانات الدخول تحتاج تحديثاً");
                else if (r.Status == "Unreachable")
                    Add("warning", $"راديو «{r.Name}» ({r.ManagementIp}) لم يُجب وقت آخر قراءة");
                if (r.RadioEnabled == false)
                    Add("warning", $"راديو «{r.Name}» مفصول على الهواء — إن لم تكن هذه الصيانة المقصودة فالهواءُ في جهتِه صامت");
            }

            if (radios.Count == 0 && (accessPoints.Count > 0 || links.Count > 0))
                Add("info", "لا بطاقة وصول (راديو) مسجّلة لهذا البرج: الجرد يصف العلَب ولا أحد يتحكم بها من المنصة");

            var staleRadios = radios.Count(r => r.IsStale);
            if (staleRadios > 0)
                Add("info", $"{staleRadios} بطاقة راديو بلا قراءة حيّة — الإعدادات المعروضة بقايا آخر نجاح لا حالة الآن");

            if (cpeSummary.Weak > 0)
                Add("warning", $"{cpeSummary.Weak} جهاز بإشارة أضعف من {WeakSignalDbm:0} dBm");

            var primary = links.Where(l => !l.IsBackup).ToList();
            var down = links.Where(l => l.Status == "Offline").ToList();
            foreach (var l in down)
                Add("error", $"وصلة «{l.Name}» ساقطة ({l.LinkRole})");

            foreach (var l in links.Where(l => l.Status == "Degraded"))
                Add("warning", $"وصلة «{l.Name}» متدهورة — تحقق من المحاورة والاتجاه");

            if (links.Count > 0 && links.All(l => l.Status == "Unknown"))
                Add("info", "قياسات وصلات PTP غير مملوءة بعد — الحالات المعروضة ليست حيّة");

            // لا مسار بديل: وصلة رئيسية واحدة ولا شيء يوازيها احتياطياً
            if (links.Count > 0 && primary.Count == 1 && !links.Any(l => l.IsBackup))
                Add("warning", "هذا البرج على وصلة رئيسية واحدة بلا مسار بديل — عطلها يعزله");

            if (links.Any(l => l.IsExternalTower && !l.IsBackup))
                Add("info", "البرج يعتمد على وصلة إلى برج غير مملوك لك — قد لا تتحكم به وقت العطل");

            foreach (var p in pools)
            {
                if (!p.IsActive) continue;
                if (p.UsedPercent >= 90)
                    Add("warning", $"النطاق {p.Name} مستهلك {p.UsedPercent:0}% ({p.Assigned}/{p.AddressCount})");
                else if (p.UsedPercent >= 75)
                    Add("info", $"النطاق {p.Name} وصل {p.UsedPercent:0}%");
            }

            var expired = subs.Count(s => s.EndDate < now);
            if (expired > 0)
                Add("info", $"{expired} اشتراكاً من مشتركين هذا البرج منتهٍ");

            var urgent = tickets.Count(t => t.IsOpen && (t.Priority == "Urgent" || t.Priority == "High"));
            if (urgent > 0)
                Add("warning", $"{urgent} تذكرة عاجلة مفتوحة على مشتركين هذا البرج");

            return issues;
        }
    }

    /// <summary>
    /// ساعةُ البرجِ: البرجُ لا يُقاسُ بذاتِهِ، بل بأحدثِ ما قالَهُ أحدُ راوتراتِهِ.
    /// ثلاثُ حالاتٍ لا رابعةَ لها — حيٌّ أجابَ حديثاً، منقطعٌ سُئِلَ فأُغلِقَ البابُ،
    /// ولا أعرفَ لم يُسألْ أحدٌ أو لم يُجِبْ حديثاً بما يكفي ليُحكَمَ.
    /// </summary>
    internal static class TowerTelemetry
    {
        internal static TowerTelemetryDto Resolve(IEnumerable<TowerRouterStatus> readings, DateTime now)
        {
            var list = readings.ToList();
            var tele = new TowerTelemetryDto
            {
                RouterCount = list.Count,
                RoutersOnline = list.Count(r => r.Status == "Online"),
                LiveMetricRouters = list.Count(r => !r.IsStale)
            };
            if (list.Count == 0) return tele;

            // زمنُ المحاولةِ الفاشلةِ لا يملكُ هذا الخبرَ، فقد حُرِّسَ ذلكَ في القرارِ
            // نفسِهِ: ما في LastSeenAt وقتٌ رُئيَ فيهِ الجهازُ فعلاً أو لا شيءَ.
            var newest = list.Where(r => r.LastSeenAt != null)
                .OrderByDescending(r => r.LastSeenAt!.Value)
                .FirstOrDefault();
            tele.LastReadingAt = newest?.LastSeenAt;
            tele.Source = newest?.SeenSource ?? "None";
            if (newest?.LastSeenAt != null)
                tele.AgeMinutes = (int)Math.Max(0, Math.Round((now - newest.LastSeenAt!.Value).TotalMinutes));

            tele.State = tele.RoutersOnline > 0 ? "Online"
                : list.All(r => r.Status == "Disabled") ? "Disabled"
                : list.Any(r => r.Status == "Unreachable" && !r.ReachabilityIsStale) ? "Unreachable"
                : "Unknown";
            return tele;
        }
    }

    internal sealed class TowerRouterStatus
    {
        // تمييز نجاح API والقراءة الجزئية داخل عمود الحالة يمنع تجديد المقاييس بلا سبر كامل.
        internal const string ApiOnline = "ApiOnline";
        internal const string SnmpOnline = "SnmpOnline";
        private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(15);

        public string Status { get; private set; }
        public string Source { get; private set; } = "None";
        public DateTime? LastSeenAt { get; private set; }
        /// <summary>من أينَ جاءَ وقتُ آخرَ رؤيةٍ — لا من أينَ جاءَ الحكمُ: ساعةُ NASٍ لا تُنسَبُ لفحصِ APIٍ.</summary>
        public string SeenSource { get; private set; } = "None";
        public bool IsStale { get; private set; }
        public bool ReachabilityIsStale { get; private set; }
        public bool DeviceIsStale { get; private set; }
        public bool? DeviceOnline { get; private set; }
        public bool TelemetryEverRead { get; private set; }

        internal static bool IsFresh(DateTime? at, DateTime now)
            => at.HasValue && at.Value <= now && at.Value >= now - FreshFor;

        internal static TowerRouterStatus Resolve(string nasStatus, DateTime? nasSeen,
            bool? apiOnline, DateTime? apiChecked, bool? deviceEnabled, DateTime now, bool hasMetrics = true)
        {
            var nasFresh = IsFresh(nasSeen, now);
            var apiFresh = deviceEnabled != false && IsFresh(apiChecked, now);
            var nasUp = nasStatus == "Online" || nasStatus == SnmpOnline
                || (nasStatus == ApiOnline && !(apiOnline == false && apiChecked >= nasSeen));
            var result = new TowerRouterStatus
            {
                Status = "Unknown",
                LastSeenAt = nasSeen,
                SeenSource = nasSeen != null ? "NAS" : "None",
                IsStale = deviceEnabled == false || nasStatus != "Online" || !nasFresh || !hasMetrics,
                DeviceIsStale = !apiFresh,
                DeviceOnline = apiFresh ? apiOnline : null,
                TelemetryEverRead = (nasSeen != null && nasStatus != "Unknown") || apiChecked != null,
                ReachabilityIsStale = true
            };

            // وقت محاولة فاشلة ليس وقت رؤية الجهاز، ولو كان أحدث من كل القياسات.
            if (apiOnline == true && apiChecked.HasValue && apiChecked <= now
                && (result.LastSeenAt == null || apiChecked > result.LastSeenAt))
            {
                result.LastSeenAt = apiChecked;
                result.SeenSource = "API";
            }

            if (deviceEnabled == false)
            {
                result.Status = "Disabled";
                return result;
            }

            if (nasUp && nasFresh)
            {
                result.Status = "Online";
                result.Source = nasStatus == ApiOnline ? "API"
                    : nasStatus == SnmpOnline || hasMetrics ? "SNMP" : "NAS";
                result.ReachabilityIsStale = false;
            }
            if (apiOnline == true && apiFresh)
            {
                result.Status = "Online";
                if (!nasUp || !nasFresh || apiChecked >= nasSeen) result.Source = "API";
                result.ReachabilityIsStale = false;
            }
            if (result.Status == "Online") return result;

            if (apiOnline == false && apiFresh)
            {
                result.Status = "Unreachable";
                result.Source = "API";
                result.ReachabilityIsStale = false;
            }
            else if ((nasStatus == "Offline" || nasStatus == "Unreachable") && nasFresh)
            {
                result.Status = "Unreachable";
                result.Source = "NAS";
                result.ReachabilityIsStale = false;
            }
            return result;
        }
    }
}
