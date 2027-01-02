using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// جرد الشبكة: الأبراج → راوترات NAS → نقاط وصول → أجهزة المشتركين.
    /// القياسات الحية (CPU/حالة/إشارة) تُعرض كما هي الآن وتمتلئ لاحقاً من التلمترية.
    /// البنيةُ (برجٌ وراوترٌ ونقطةُ وصول) ملكُ الشركة كلِّها حتى تُقسم بين المراكز،
    /// وأما جهازُ المشترك فبطاقةٌ باسمه وعنوانِ إدارة — فيُحاسَب على مركز صاحبه.
    /// </summary>
    [ApiController]
    [Route("api/network")]
    [Authorize(Policy = "Staff")]
    // بابٌ واحدٌ باثنينِ وعشرينَ غرفةً: الأبراجُ والراوتراتُ ونقاطُ الوصولِ ومجمّعاتُ التوزيعِ
    // وأجهزةُ المشتركين — قراءةً وكتابةً وحذفاً. لم يُفرَّقْ بينَ القراءةِ والكتابةِ هنا لأنَّ
    // النصَّ القديمَ كانَ «Admin,Technician» وحدهُ يقرَعُهُما معاً، فتقسيمُ الرمزِ كانَ يمنحُ
    // الشاشةَ خانةً لا تُغيّرُ شيئاً. صاحبُ الرمزِ اليومَ هو صاحبُ القائمةِ القديمةِ:
    // القالبُ التقنيُّ وحدَهُ (والإدارةُ تتجاوزُ)، ولا قالبٍ ثانٍ يملِكُهُ.
    [HasPermission("network.inventory.manage")]
    public class NetworkInventoryController : ControllerBase
    {
        private readonly NetworkInventoryService _service;
        private readonly TowerReportService _report;

        public NetworkInventoryController(NetworkInventoryService service, TowerReportService report)
        {
            _service = service;
            _report = report;
        }

        // ---- لوحة الأبراج وتقرير «برج 360» ----

        [HttpGet("towers/board")]
        public async Task<IActionResult> GetTowerBoard()
        {
            var rows = await _report.GetBoard();
            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpGet("towers/{id}/report")]
        public async Task<IActionResult> GetTowerReport(int id)
        {
            var report = await _report.GetReport(id);
            if (report == null) return NotFound(ApiResponse<string>.Fail("البرج غير موجود"));
            return Ok(ApiResponse<object>.Ok(report));
        }

        // ---- الأبراج ----

        [HttpGet("towers")]
        public async Task<IActionResult> GetTowers()
        {
            var towers = await _service.GetTowers();
            return Ok(ApiResponse<object>.Ok(towers.Select(t => new
            {
                t.Id, t.Name, t.Code, t.Region, t.Location,
                t.Latitude, t.Longitude, t.IsActive, t.Notes, t.CreatedAt
            })));
        }

        [HttpPost("towers")]
        public async Task<IActionResult> CreateTower([FromBody] TowerRequest req)
        {
            try
            {
                var tower = await _service.CreateTower(req.Name, req.Code, req.Region,
                    req.Location, req.Latitude, req.Longitude, req.Notes);
                return Ok(ApiResponse<object>.Ok(new { tower.Id }, "تم إنشاء البرج"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("towers/{id}")]
        public async Task<IActionResult> UpdateTower(int id, [FromBody] TowerRequest req)
        {
            try
            {
                var tower = await _service.UpdateTower(id, req.Name, req.Code, req.Region,
                    req.Location, req.Latitude, req.Longitude, req.IsActive, req.Notes);
                if (tower == null)
                    return NotFound(ApiResponse<string>.Fail("البرج غير موجود"));
                return Ok(ApiResponse<object>.Ok(new { tower.Id }, "تم تحديث البرج"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("towers/{id}")]
        public async Task<IActionResult> DeleteTower(int id)
        {
            try
            {
                var ok = await _service.DeleteTower(id);
                return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف البرج"))
                          : NotFound(ApiResponse<string>.Fail("البرج غير موجود"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ---- راوترات NAS ----

        [HttpGet("routers")]
        public async Task<IActionResult> GetRouters([FromQuery] int? towerId)
        {
            var routers = await _service.GetRouters(towerId);
            var now = DateTime.Now;
            return Ok(ApiResponse<object>.Ok(routers.Select(r =>
            {
                var reading = TowerRouterStatus.Resolve(r.Status, r.LastSeenAt, r.MikroTikDevice?.IsOnline,
                    r.MikroTikDevice?.LastCheckedAt, r.MikroTikDevice?.IsEnabled, now,
                    r.CpuLoadPercent != null && r.MemoryUsedPercent != null && r.UptimeSeconds != null);
                return new
                {
                    r.Id, r.Name,
                    towerId = r.TowerSiteId,
                    towerName = r.TowerSite?.Name,
                    mikrotikDeviceId = r.MikroTikDeviceId,
                    deviceName = r.MikroTikDevice?.Name,
                    r.NasIdentifier, r.ManagementIp, r.VpnIp, r.RouterOsVersion,
                    reading.Status, reading.LastSeenAt, r.CpuLoadPercent, r.MemoryUsedPercent,
                    r.UptimeSeconds, r.ActiveSessions, r.Notes
                };
            })));
        }

        [HttpPost("routers")]
        public async Task<IActionResult> CreateRouter([FromBody] RouterRequest req)
        {
            try
            {
                var router = await _service.CreateRouter(req.Name, req.TowerSiteId,
                    req.MikroTikDeviceId, req.NasIdentifier, req.ManagementIp,
                    req.VpnIp, req.Notes);
                return Ok(ApiResponse<object>.Ok(new { router.Id }, "تم إضافة الراوتر"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("routers/{id}")]
        public async Task<IActionResult> UpdateRouter(int id, [FromBody] RouterRequest req)
        {
            try
            {
                var router = await _service.UpdateRouter(id, req.Name, req.TowerSiteId,
                    req.MikroTikDeviceId, req.NasIdentifier, req.ManagementIp,
                    req.VpnIp, req.Notes);
                if (router == null)
                    return NotFound(ApiResponse<string>.Fail("الراوتر غير موجود"));
                return Ok(ApiResponse<object>.Ok(new { router.Id }, "تم تحديث الراوتر"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("routers/{id}")]
        public async Task<IActionResult> DeleteRouter(int id)
        {
            var ok = await _service.DeleteRouter(id);
            return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف الراوتر"))
                      : NotFound(ApiResponse<string>.Fail("الراوتر غير موجود"));
        }

        // ---- نقاط الوصول ----

        [HttpGet("access-points")]
        public async Task<IActionResult> GetAccessPoints([FromQuery] int? towerId)
        {
            var aps = await _service.GetAccessPoints(towerId);
            return Ok(ApiResponse<object>.Ok(aps.Select(a => new
            {
                a.Id, a.Name,
                towerId = a.TowerSiteId,
                towerName = a.TowerSite?.Name,
                a.Model, a.Ssid, a.ManagementIp,
                a.Status, a.LastSeenAt, a.Notes
            })));
        }

        [HttpPost("access-points")]
        public async Task<IActionResult> CreateAccessPoint([FromBody] AccessPointRequest req)
        {
            try
            {
                var ap = await _service.CreateAccessPoint(req.Name, req.TowerSiteId,
                    req.Model, req.Ssid, req.ManagementIp, req.Notes);
                return Ok(ApiResponse<object>.Ok(new { ap.Id }, "تم إضافة نقطة الوصول"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("access-points/{id}")]
        public async Task<IActionResult> UpdateAccessPoint(int id, [FromBody] AccessPointRequest req)
        {
            try
            {
                var ap = await _service.UpdateAccessPoint(id, req.Name, req.TowerSiteId,
                    req.Model, req.Ssid, req.ManagementIp, req.Notes);
                if (ap == null)
                    return NotFound(ApiResponse<string>.Fail("نقطة الوصول غير موجودة"));
                return Ok(ApiResponse<object>.Ok(new { ap.Id }, "تم تحديث نقطة الوصول"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("access-points/{id}")]
        public async Task<IActionResult> DeleteAccessPoint(int id)
        {
            try
            {
                var ok = await _service.DeleteAccessPoint(id);
                return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف نقطة الوصول"))
                          : NotFound(ApiResponse<string>.Fail("نقطة الوصول غير موجودة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ---- نقاط التوزيع (العلب) ----

        [HttpGet("distribution-points")]
        public async Task<IActionResult> GetDistributionPoints([FromQuery] string search,
            [FromQuery] int? towerId)
        {
            var points = await _service.GetDistributionPoints(search, towerId);
            var counts = await _service.CountClientsByPoint();
            return Ok(ApiResponse<object>.Ok(points.Select(p => new
            {
                p.Id, p.Name, p.Region, p.BoxCount, p.IsActive, p.Notes, p.CreatedAt,
                towerSiteId = p.TowerSiteId,
                towerName = p.TowerSite?.Name,
                clientCount = counts.TryGetValue(p.Id, out var n) ? n : 0
            })));
        }

        [HttpPost("distribution-points")]
        public async Task<IActionResult> CreateDistributionPoint([FromBody] DistributionPointRequest req)
        {
            try
            {
                var point = await _service.CreateDistributionPoint(req.Name, req.TowerSiteId,
                    req.Region, req.BoxCount, req.IsActive, req.Notes);
                return Ok(ApiResponse<object>.Ok(new { point.Id }, "تمت إضافة نقطة التوزيع"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("distribution-points/{id}")]
        public async Task<IActionResult> UpdateDistributionPoint(int id, [FromBody] DistributionPointRequest req)
        {
            try
            {
                var point = await _service.UpdateDistributionPoint(id, req.Name, req.TowerSiteId,
                    req.Region, req.BoxCount, req.IsActive, req.Notes);
                if (point == null)
                    return NotFound(ApiResponse<string>.Fail("نقطة التوزيع غير موجودة"));
                return Ok(ApiResponse<object>.Ok(new { point.Id }, "تم تحديث نقطة التوزيع"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("distribution-points/{id}")]
        public async Task<IActionResult> DeleteDistributionPoint(int id)
        {
            try
            {
                var ok = await _service.DeleteDistributionPoint(id);
                return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف نقطة التوزيع"))
                          : NotFound(ApiResponse<string>.Fail("نقطة التوزيع غير موجودة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ---- أجهزة المشتركين ----

        [HttpGet("cpes")]
        public async Task<IActionResult> GetCpes([FromQuery] int? clientId, [FromQuery] int? towerId,
            [FromQuery] int? accessPointId, [FromQuery] string search,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 100)
        {
            var cpes = await _service.GetCpes(clientId, towerId, accessPointId, search, page, pageSize);
            return Ok(ApiResponse<object>.Ok(cpes.Select(c => new
            {
                c.Id,
                clientId = c.ClientId,
                clientUsername = c.Client?.Username,
                clientName = c.Client?.FullName,
                accessPointId = c.AccessPointId,
                accessPointName = c.AccessPoint?.Name,
                towerName = c.AccessPoint?.TowerSite?.Name,
                c.Model, c.SerialNumber, c.MacAddress, c.ManagementIp,
                c.Status, c.LastSeenAt, c.SignalLevel, c.InstalledAt, c.Notes
            })));
        }

        [HttpPost("cpes")]
        public async Task<IActionResult> CreateCpe([FromBody] CpeRequest req)
        {
            try
            {
                var cpe = await _service.CreateCpe(req.ClientId, req.AccessPointId,
                    req.Model, req.SerialNumber, req.MacAddress, req.ManagementIp,
                    req.InstalledAt, req.Notes);
                return Ok(ApiResponse<object>.Ok(new { cpe.Id }, "تم تسجيل جهاز المشترك"));
            }
            // بطاقةٌ في مركزٍ جارٍ: رفضُ نطاقٍ لا خطأُ إدخال — 400 تقرأها النافذة
            // «أنقصُ اسماً»، والحقيقةُ أن هذا المشترك ليس في يده.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("cpes/{id}")]
        public async Task<IActionResult> UpdateCpe(int id, [FromBody] CpeRequest req)
        {
            try
            {
                var cpe = await _service.UpdateCpe(id, req.AccessPointId, req.Model,
                    req.SerialNumber, req.MacAddress, req.ManagementIp, req.Notes);
                if (cpe == null)
                    return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
                return Ok(ApiResponse<object>.Ok(new { cpe.Id }, "تم تحديث الجهاز"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("cpes/{id}")]
        public async Task<IActionResult> DeleteCpe(int id)
        {
            var ok = await _service.DeleteCpe(id);
            return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف الجهاز"))
                      : NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
        }
    }

    public class TowerRequest
    {
        public string Name { get; set; }
        public string Code { get; set; }
        public string Region { get; set; }
        public string Location { get; set; }
        public decimal? Latitude { get; set; }
        public decimal? Longitude { get; set; }
        public bool IsActive { get; set; } = true;
        public string Notes { get; set; }
    }

    public class RouterRequest
    {
        public string Name { get; set; }
        public int? TowerSiteId { get; set; }
        public int? MikroTikDeviceId { get; set; }
        public string NasIdentifier { get; set; }
        public string ManagementIp { get; set; }
        public string VpnIp { get; set; }
        public string Notes { get; set; }
    }

    public class AccessPointRequest
    {
        public string Name { get; set; }
        public int? TowerSiteId { get; set; }
        public string Model { get; set; }
        public string Ssid { get; set; }
        public string ManagementIp { get; set; }
        public string Notes { get; set; }
    }

    public class DistributionPointRequest
    {
        public string Name { get; set; }
        public int? TowerSiteId { get; set; }
        public string Region { get; set; }
        public int BoxCount { get; set; }
        public bool IsActive { get; set; } = true;
        public string Notes { get; set; }
    }

    public class CpeRequest
    {
        public int ClientId { get; set; }
        public int? AccessPointId { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string MacAddress { get; set; }
        public string ManagementIp { get; set; }
        public DateTime? InstalledAt { get; set; }
        public string Notes { get; set; }
    }
}
