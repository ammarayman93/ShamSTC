using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    /// <summary>
    /// جرد الشبكة: الأبراج → راوترات NAS → نقاط وصول → أجهزة المشتركين.
    /// CRUD نظيف فقط؛ مؤشرات الحالة والقياسات يملؤها TowerTelemetryWorker (المرحلة 3).
    /// </summary>
    public class NetworkInventoryService
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;

        public NetworkInventoryService(AppDbContext context, AuditService audit,
            BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        // ---- الأبراج ----

        public async Task<List<TowerSite>> GetTowers()
        {
            return await _context.TowerSites
                .OrderBy(t => t.Region).ThenBy(t => t.Name)
                .ToListAsync();
        }

        public async Task<TowerSite> CreateTower(string name, string code, string region,
            string location, decimal? latitude, decimal? longitude, string notes)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم البرج مطلوب");

            code = code?.Trim();
            if (!string.IsNullOrEmpty(code) && await _context.TowerSites.AnyAsync(t => t.Code == code))
                throw new Exception("رمز البرج موجود مسبقاً");

            var tower = new TowerSite
            {
                Name = name.Trim(),
                Code = code,
                Region = region?.Trim(),
                Location = location?.Trim(),
                Latitude = latitude,
                Longitude = longitude,
                Notes = notes,
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _context.TowerSites.Add(tower);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateTower", "TowerSite", tower.Id, $"{tower.Name} ({tower.Code})");
            return tower;
        }

        public async Task<TowerSite> UpdateTower(int id, string name, string code, string region,
            string location, decimal? latitude, decimal? longitude, bool isActive, string notes)
        {
            var tower = await _context.TowerSites.FindAsync(id);
            if (tower == null) return null;

            code = code?.Trim();
            if (!string.IsNullOrEmpty(code)
                && await _context.TowerSites.AnyAsync(t => t.Code == code && t.Id != id))
                throw new Exception("رمز البرج موجود مسبقاً");

            tower.Name = name?.Trim() ?? tower.Name;
            tower.Code = code;
            tower.Region = region?.Trim();
            tower.Location = location?.Trim();
            tower.Latitude = latitude;
            tower.Longitude = longitude;
            tower.IsActive = isActive;
            tower.Notes = notes;
            await _context.SaveChangesAsync();
            await _audit.Log("UpdateTower", "TowerSite", tower.Id, tower.Name);
            return tower;
        }

        public async Task<bool> DeleteTower(int id)
        {
            var tower = await _context.TowerSites.FindAsync(id);
            if (tower == null) return false;

            if (await _context.NasRouters.AnyAsync(n => n.TowerSiteId == id))
                throw new Exception("لا يمكن حذف البرج: فيه راوترات — فصلها أولاً");
            if (await _context.AccessPoints.AnyAsync(a => a.TowerSiteId == id))
                throw new Exception("لا يمكن حذف البرج: فيه نقاط وصول — فصلها أو احذفها أولاً");
            // حذف SET NULL كان يترك وصلة PTP بلا طرف وتبدو سليمة في الجرد
            if (await _context.PtpLinks.AnyAsync(l => l.FromTowerSiteId == id || l.ToTowerSiteId == id))
                throw new Exception("لا يمكن حذف البرج: عليه وصلات PTP — احذف الوصلات أو أعد ربطها أولاً");

            _context.TowerSites.Remove(tower);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteTower", "TowerSite", id, tower.Name);
            return true;
        }

        // ---- راوترات NAS ----

        public async Task<List<NasRouter>> GetRouters(int? towerId = null)
        {
            var q = _context.NasRouters
                .Include(n => n.TowerSite)
                .Include(n => n.MikroTikDevice)
                .AsQueryable();
            if (towerId != null) q = q.Where(n => n.TowerSiteId == towerId);
            return await q.OrderBy(n => n.Name).ToListAsync();
        }

        public async Task<NasRouter> CreateRouter(string name, int? towerSiteId,
            int? mikrotikDeviceId, string nasIdentifier, string managementIp,
            string vpnIp, string notes)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم الراوتر مطلوب");
            if (towerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج غير موجود");
            if (mikrotikDeviceId != null && !await _context.MikroTikDevices.AnyAsync(d => d.Id == mikrotikDeviceId))
                throw new Exception("جهاز MikroTik غير موجود");

            nasIdentifier = nasIdentifier?.Trim();
            if (!string.IsNullOrEmpty(nasIdentifier) &&
                await _context.NasRouters.AnyAsync(n => n.NasIdentifier == nasIdentifier))
                throw new Exception("معرّف NAS مستخدم مسبقاً");

            vpnIp = vpnIp?.Trim();
            if (!string.IsNullOrEmpty(vpnIp) &&
                await _context.NasRouters.AnyAsync(n => n.VpnIp == vpnIp))
                throw new Exception("عنوان النفق مستخدم لراوتر آخر");

            var router = new NasRouter
            {
                Name = name.Trim(),
                TowerSiteId = towerSiteId,
                MikroTikDeviceId = mikrotikDeviceId,
                NasIdentifier = nasIdentifier,
                ManagementIp = managementIp?.Trim(),
                VpnIp = vpnIp,
                Status = "Unknown",
                Notes = notes,
                CreatedAt = DateTime.Now
            };

            _context.NasRouters.Add(router);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateRouter", "NasRouter", router.Id, router.Name);
            return router;
        }

        public async Task<NasRouter> UpdateRouter(int id, string name, int? towerSiteId,
            int? mikrotikDeviceId, string nasIdentifier, string managementIp,
            string vpnIp, string notes)
        {
            var router = await _context.NasRouters.FindAsync(id);
            if (router == null) return null;

            nasIdentifier = nasIdentifier?.Trim();
            if (!string.IsNullOrEmpty(nasIdentifier) &&
                await _context.NasRouters.AnyAsync(n => n.NasIdentifier == nasIdentifier && n.Id != id))
                throw new Exception("معرّف NAS مستخدم مسبقاً");

            vpnIp = vpnIp?.Trim();
            if (!string.IsNullOrEmpty(vpnIp) &&
                await _context.NasRouters.AnyAsync(n => n.VpnIp == vpnIp && n.Id != id))
                throw new Exception("عنوان النفق مستخدم لراوتر آخر");

            router.Name = name?.Trim() ?? router.Name;
            router.TowerSiteId = towerSiteId;
            router.MikroTikDeviceId = mikrotikDeviceId;
            router.NasIdentifier = nasIdentifier;
            router.ManagementIp = managementIp?.Trim();
            router.VpnIp = vpnIp;
            router.Notes = notes;
            await _context.SaveChangesAsync();
            await _audit.Log("UpdateRouter", "NasRouter", router.Id, router.Name);
            return router;
        }

        public async Task<bool> DeleteRouter(int id)
        {
            var router = await _context.NasRouters.FindAsync(id);
            if (router == null) return false;
            _context.NasRouters.Remove(router);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteRouter", "NasRouter", id, router.Name);
            return true;
        }

        // ---- نقاط الوصول ----

        public async Task<List<AccessPoint>> GetAccessPoints(int? towerId = null)
        {
            var q = _context.AccessPoints
                .Include(a => a.TowerSite)
                .AsQueryable();
            if (towerId != null) q = q.Where(a => a.TowerSiteId == towerId);
            return await q.OrderBy(a => a.Name).ToListAsync();
        }

        public async Task<AccessPoint> CreateAccessPoint(string name, int? towerSiteId,
            string model, string ssid, string managementIp, string notes)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم نقطة الوصول مطلوب");
            if (towerSiteId == null || !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج غير موجود");

            var ap = new AccessPoint
            {
                Name = name.Trim(),
                TowerSiteId = towerSiteId.Value,
                Model = model?.Trim(),
                Ssid = ssid?.Trim(),
                ManagementIp = managementIp?.Trim(),
                Status = "Unknown",
                Notes = notes,
                CreatedAt = DateTime.Now
            };

            _context.AccessPoints.Add(ap);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateAccessPoint", "AccessPoint", ap.Id, ap.Name);
            return ap;
        }

        public async Task<AccessPoint> UpdateAccessPoint(int id, string name, int? towerSiteId,
            string model, string ssid, string managementIp, string notes)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var ap = await _context.AccessPoints.FindAsync(id);
            if (ap == null) return null;

            if (towerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج غير موجود");

            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.AccessPointKind, ap.Id,
                ap.TowerSiteId, ap.MacAddress, ap.ManagementIp);
            ap.Name = name?.Trim() ?? ap.Name;
            if (towerSiteId != null) ap.TowerSiteId = towerSiteId.Value;
            ap.Model = model?.Trim();
            ap.Ssid = ssid?.Trim();
            ap.ManagementIp = managementIp?.Trim();
            ap.Notes = notes;
            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.AccessPointKind, ap.Id,
                ap.TowerSiteId, ap.MacAddress, ap.ManagementIp);
            await _context.SaveChangesAsync();
            await _audit.Log("UpdateAccessPoint", "AccessPoint", ap.Id, ap.Name);
            return ap;
        }

        public async Task<bool> DeleteAccessPoint(int id)
        {
            await using var gate = await DiscoveryInventory.EnterAsync(_context);
            var ap = await _context.AccessPoints.FindAsync(id);
            if (ap == null) return false;

            if (await _context.SubscriberCpes.AnyAsync(c => c.AccessPointId == id))
                throw new Exception("لا يمكن حذف نقطة الوصول: عليها أجهزة مشتركين — انقلهم أولاً");

            await DiscoveryInventory.MarkAsync(_context, DiscoveryInventory.AccessPointKind, ap.Id,
                ap.TowerSiteId, ap.MacAddress, ap.ManagementIp, deleted: true);
            _context.AccessPoints.Remove(ap);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteAccessPoint", "AccessPoint", id, ap.Name);
            return true;
        }

        // ---- نقاط التوزيع (العلب) ----

        public async Task<List<DistributionPoint>> GetDistributionPoints(string search = null,
            int? towerId = null)
        {
            var q = _context.DistributionPoints
                .Include(p => p.TowerSite)
                .AsQueryable();

            if (towerId != null) q = q.Where(p => p.TowerSiteId == towerId);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(p => p.Name.Contains(search)
                    || (p.Region != null && p.Region.Contains(search))
                    || (p.Notes != null && p.Notes.Contains(search)));
            }

            return await q.OrderBy(p => p.Name).ToListAsync();
        }

        /// <summary>كم مشتركاً يُذكر باسم هذه النقطة؟ للحذف أولاً: البطاقة تبقى وتدل على لا شيء.</summary>
        public async Task<Dictionary<int, int>> CountClientsByPoint()
        {
            return await _context.Clients
                .Where(c => c.DistributionPointId != null)
                .GroupBy(c => c.DistributionPointId.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
        }

        public async Task<DistributionPoint> CreateDistributionPoint(string name, int? towerSiteId,
            string region, int boxCount, bool isActive, string notes)
        {
            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم النقطة مطلوب");

            // الاسم هو ما يُكتب على البطاقة ويُلفظ في الهاتف: تكرارُه يجعل «نقطة 3»
            // سؤالاً له جوابان، فيُصلح الفني بيتاً غير بيت المشتكي.
            if (await _context.DistributionPoints.AnyAsync(p => p.Name == name))
                throw new Exception("نقطة بهذا الاسم موجودة مسبقاً");

            if (towerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج غير موجود");

            var point = new DistributionPoint
            {
                Name = name,
                TowerSiteId = towerSiteId,
                Region = region?.Trim(),
                BoxCount = Math.Max(0, boxCount),
                IsActive = isActive,
                Notes = notes,
                CreatedAt = DateTime.Now
            };

            _context.DistributionPoints.Add(point);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateDistributionPoint", "DistributionPoint", point.Id, point.Name);
            return point;
        }

        public async Task<DistributionPoint> UpdateDistributionPoint(int id, string name, int? towerSiteId,
            string region, int boxCount, bool isActive, string notes)
        {
            var point = await _context.DistributionPoints.FindAsync(id);
            if (point == null) return null;

            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new Exception("اسم النقطة مطلوب");
            if (await _context.DistributionPoints.AnyAsync(p => p.Name == name && p.Id != id))
                throw new Exception("نقطة بهذا الاسم موجودة مسبقاً");

            if (towerSiteId != null && !await _context.TowerSites.AnyAsync(t => t.Id == towerSiteId))
                throw new Exception("البرج غير موجود");

            point.Name = name;
            point.TowerSiteId = towerSiteId;
            point.Region = region?.Trim();
            point.BoxCount = Math.Max(0, boxCount);
            point.IsActive = isActive;
            point.Notes = notes;
            await _context.SaveChangesAsync();
            await _audit.Log("UpdateDistributionPoint", "DistributionPoint", point.Id, point.Name);
            return point;
        }

        public async Task<bool> DeleteDistributionPoint(int id)
        {
            var point = await _context.DistributionPoints.FindAsync(id);
            if (point == null) return false;

            // المفتاح SET NULL: حذفٌ صامتٌ كان يُسقط نقطة الاستقبال من بطاقاتٍ حيّة
            // ويعيد أصحابها إلى «غير محدد» بلا أثرٍ في سجل.
            var used = await _context.Clients.CountAsync(c => c.DistributionPointId == id);
            if (used > 0)
                throw new Exception($"لا يمكن حذف النقطة: عليها {used} من المشتركين — انقلهم إلى نقطة أخرى أو فصلهم أولاً");

            _context.DistributionPoints.Remove(point);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteDistributionPoint", "DistributionPoint", id, point.Name);
            return true;
        }

        // ---- أجهزة المشتركين CPE ----

        public async Task<List<SubscriberCpe>> GetCpes(int? clientId = null,
            int? towerId = null, int? accessPointId = null, string search = null,
            int page = 1, int pageSize = 100)
        {
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 100);

            // الأبراجُ والنقاطُ بنيةُ شركةٍ كلها، أما جهازُ المشترك فهو بطاقةٌ باسمه
            // وعنوانُ إدارةٍ ورقمٌ تسلسلي — فتصفيته على مركز صاحبِه لا على مركز البرج.
            var q = _branches.FilterByClient(
                _context.SubscriberCpes
                    .Include(c => c.Client)
                    .Include(c => c.AccessPoint).ThenInclude(a => a.TowerSite)
                    .AsQueryable(),
                await _branches.CurrentAsync(), c => c.ClientId);

            if (clientId != null) q = q.Where(c => c.ClientId == clientId);
            if (accessPointId != null) q = q.Where(c => c.AccessPointId == accessPointId);
            if (towerId != null) q = q.Where(c => c.AccessPoint != null && c.AccessPoint.TowerSiteId == towerId);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                q = q.Where(c => c.SerialNumber.Contains(search)
                    || c.MacAddress.Contains(search)
                    || c.Client.Username.Contains(search)
                    || (c.Client.FullName != null && c.Client.FullName.Contains(search)));
            }

            return await q
                .OrderByDescending(c => c.CreatedAt)
                .ThenByDescending(c => c.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<SubscriberCpe> CreateCpe(int clientId, int? accessPointId,
            string model, string serialNumber, string macAddress, string managementIp,
            DateTime? installedAt, string notes)
        {
            if (!await _context.Clients.AnyAsync(c => c.Id == clientId))
                throw new Exception("العميل غير موجود");
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId, "جهاز المشترك");
            if (accessPointId != null && !await _context.AccessPoints.AnyAsync(a => a.Id == accessPointId))
                throw new Exception("نقطة الوصول غير موجودة");

            serialNumber = serialNumber?.Trim();
            if (!string.IsNullOrEmpty(serialNumber) &&
                await _context.SubscriberCpes.AnyAsync(c => c.SerialNumber == serialNumber))
                throw new Exception("الرقم التسلسلي مسجل مسبقاً");

            var cpe = new SubscriberCpe
            {
                ClientId = clientId,
                AccessPointId = accessPointId,
                Model = model?.Trim(),
                SerialNumber = serialNumber,
                MacAddress = macAddress?.Trim(),
                ManagementIp = managementIp?.Trim(),
                InstalledAt = installedAt ?? DateTime.Now,
                Notes = notes,
                CreatedAt = DateTime.Now
            };

            _context.SubscriberCpes.Add(cpe);
            await _context.SaveChangesAsync();
            await _audit.Log("CreateCpe", "SubscriberCpe", cpe.Id, $"client {cpe.ClientId} / {cpe.SerialNumber}");
            return cpe;
        }

        public async Task<SubscriberCpe> UpdateCpe(int id, int? accessPointId,
            string model, string serialNumber, string macAddress, string managementIp,
            string notes)
        {
            var cpe = await _context.SubscriberCpes.FindAsync(id);
            if (cpe == null) return null;
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), cpe.ClientId, "جهاز المشترك");

            if (accessPointId != null && !await _context.AccessPoints.AnyAsync(a => a.Id == accessPointId))
                throw new Exception("نقطة الوصول غير موجودة");

            serialNumber = serialNumber?.Trim();
            if (!string.IsNullOrEmpty(serialNumber) &&
                await _context.SubscriberCpes.AnyAsync(c => c.SerialNumber == serialNumber && c.Id != id))
                throw new Exception("الرقم التسلسلي مسجل مسبقاً");

            if (accessPointId != null) cpe.AccessPointId = accessPointId;
            cpe.Model = model?.Trim();
            cpe.SerialNumber = serialNumber;
            cpe.MacAddress = macAddress?.Trim();
            cpe.ManagementIp = managementIp?.Trim();
            cpe.Notes = notes;
            await _context.SaveChangesAsync();
            await _audit.Log("UpdateCpe", "SubscriberCpe", cpe.Id, $"{cpe.ClientId} / {cpe.SerialNumber}");
            return cpe;
        }

        public async Task<bool> DeleteCpe(int id)
        {
            var cpe = await _context.SubscriberCpes.FindAsync(id);
            if (cpe == null) return false;
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), cpe.ClientId, "جهاز المشترك");
            _context.SubscriberCpes.Remove(cpe);
            await _context.SaveChangesAsync();
            await _audit.Log("DeleteCpe", "SubscriberCpe", id, $"client {cpe.ClientId} / {cpe.SerialNumber}");
            return true;
        }
    }
}
