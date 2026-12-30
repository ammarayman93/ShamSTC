using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// وصلات PTP بين الأبراج. القراءات تُسقط كلمات المرور ومفاتيح الترخيص وتُظهر
    /// علماً فقط (hasFromPassword) — السر يُكتب ولا يُقرأ أبداً من هذه الواجهة.
    /// </summary>
    [ApiController]
    [Route("api/network/ptp-links")]
    // القائمةُ النصيةُ القديمةُ كانت «Admin,Technician» فوقَ رمزينِ يقرؤُهُما كلُّ بابٍ في
    // الملفِ نفسِهِ، وحملةُ «ptp.view» و«ptp.manage» في الكتالوجِ هما القالبُ التقنيُّ مع
    // الإدارةِ المتجاوزةِ — فالسِمتانِ تَحدّدانِ الأيديَ وحدَهما، والحاجزُ الصنفِيُّ بقِيَ
    // سياسةَ «Staff» لأنَّها وحدها التي تقطعُ توكنَ بوابةِ العميلِ قبلَ الكتالوجِ.
    [Authorize(Policy = "Staff")]
    public class PtpLinksController : ControllerBase
    {
        private readonly PtpLinkService _service;

        public PtpLinksController(PtpLinkService service)
        {
            _service = service;
        }

        [HttpGet]
        [HasPermission("ptp.view")]
        public async Task<IActionResult> GetLinks([FromQuery] int? towerId,
            [FromQuery] string status, [FromQuery] string search)
        {
            var links = await _service.GetLinks(towerId, status, search);
            return Ok(ApiResponse<object>.Ok(links.Select(Shape).ToList()));
        }

        [HttpGet("{id}")]
        [HasPermission("ptp.view")]
        public async Task<IActionResult> GetLink(int id)
        {
            var link = await _service.GetLink(id);
            if (link == null) return NotFound(ApiResponse<string>.Fail("الوصلة غير موجودة"));
            return Ok(ApiResponse<object>.Ok(Shape(link)));
        }

        /// <summary>
        /// بطاقاتُ الراديو التي هي أطرافُ PTP فعلاً — تُعرضُ قبلَ أن يدخلَ أحدٌ اسمَها، ولا
        /// تُنشِئُ وصلةً: الاقترانُ بين بطاقتينِ قرارُ مشغّلٍ لا استنتاجُ سيرفرٍ.
        /// </summary>
        [HttpGet("discover")]
        [HasPermission("ptp.view")]
        public async Task<IActionResult> Discover([FromQuery] int? towerId, [FromQuery] string search,
            [FromQuery] bool onlyUnlinked = false)
        {
            var devices = await _service.DiscoverAsync(towerId, search, onlyUnlinked);
            return Ok(ApiResponse<object>.Ok(new
            {
                devices,
                generatedAt = DateTime.Now,
                staleMinutes = PtpLinkService.StaleMinutes,
                summary = new
                {
                    total = devices.Count,
                    unlinked = devices.Count(d => !d.IsLinked),
                    linked = devices.Count(d => d.IsLinked),
                    stale = devices.Count(d => d.IsStale),
                    readFromBox = devices.Count(d => d.PtpRead)
                }
            }));
        }

        [HttpPost]
        [HasPermission("ptp.manage")]
        public async Task<IActionResult> CreateLink([FromBody] PtpLinkRequest req)
        {
            try
            {
                var link = await _service.CreateLink(req.ToInput());
                return Ok(ApiResponse<object>.Ok(new { link.Id }, "تم إضافة الوصلة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        [HasPermission("ptp.manage")]
        public async Task<IActionResult> UpdateLink(int id, [FromBody] PtpLinkRequest req)
        {
            try
            {
                var link = await _service.UpdateLink(id, req.ToInput());
                if (link == null) return NotFound(ApiResponse<string>.Fail("الوصلة غير موجودة"));
                return Ok(ApiResponse<object>.Ok(new { link.Id }, "تم تحديث الوصلة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("ptp.manage")]
        public async Task<IActionResult> DeleteLink(int id)
        {
            var ok = await _service.DeleteLink(id);
            return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف الوصلة"))
                      : NotFound(ApiResponse<string>.Fail("الوصلة غير موجودة"));
        }

        /// <summary>شكل الصف: كل الحقول عدا الأسرار، مع أعلام تخبر المشغّل إن كان السر محفوظاً.</summary>
        private static object Shape(ISPSystem.Models.PtpLink l)
        {
            var now = DateTime.Now;
            var from = l.FromDevice;
            var to = l.ToDevice;
            return new
            {
                l.Id, l.Name,
                fromTowerId = from?.TowerSiteId ?? l.FromTowerSiteId,
                fromTowerName = from?.TowerSite?.Name ?? l.FromTowerSite?.Name ?? l.FromEndpoint,
                toTowerId = to?.TowerSiteId ?? l.ToTowerSiteId,
                toTowerName = to?.TowerSite?.Name ?? l.ToTowerSite?.Name ?? l.ToEndpoint,
                l.IsExternalTower, l.IsBackup, l.LinkRole,
                fromDeviceId = l.FromDeviceId,
                fromDeviceName = from?.Name,
                fromDeviceRole = from?.Role,
                toDeviceId = l.ToDeviceId,
                toDeviceName = to?.Name,
                toDeviceRole = to?.Role,
                fromModel = from?.Model ?? l.FromModel,
                fromIp = from?.ManagementIp ?? l.FromIp,
                fromMac = from?.MacAddress ?? l.FromMac,
                fromSerial = from?.SerialNumber ?? l.FromSerial,
                l.FromPort,
                fromUsername = from?.Username ?? l.FromUsername,
                toModel = to?.Model ?? l.ToModel,
                toIp = to?.ManagementIp ?? l.ToIp,
                toMac = to?.MacAddress ?? l.ToMac,
                toSerial = to?.SerialNumber ?? l.ToSerial,
                l.ToPort,
                toUsername = to?.Username ?? l.ToUsername,
                hasFromPassword = !string.IsNullOrEmpty(from?.Password) || !string.IsNullOrEmpty(l.FromPassword),
                hasToPassword = !string.IsNullOrEmpty(to?.Password) || !string.IsNullOrEmpty(l.ToPassword),
                hasFromUnlockKey = !string.IsNullOrEmpty(l.FromUnlockKey),
                hasToUnlockKey = !string.IsNullOrEmpty(l.ToUnlockKey),
                fromLinked = l.FromDeviceId != null,
                toLinked = l.ToDeviceId != null,
                relationReview = l.FromDeviceId == null || l.ToDeviceId == null,
                l.Band, l.Frequency, l.ChannelWidth, l.Modulation,
                l.DistanceKm, l.CapacityMbps, l.Status, l.LastSeenAt,
                l.TxMbps, l.RxMbps, l.UtilizationPercent, l.SignalDbm, l.ErrorSeconds,
                l.LastUpAt, l.LastDownAt, l.Notes, l.CreatedAt, l.UpdatedAt,
                stale = l.LastSeenAt == null || l.LastSeenAt < now.AddMinutes(-15)
            };
        }

    }

    public class PtpLinkRequest
    {
        public string Name { get; set; }
        public int? FromTowerSiteId { get; set; }
        public int? ToTowerSiteId { get; set; }
        public int? FromDeviceId { get; set; }
        public int? ToDeviceId { get; set; }
        public string FromEndpoint { get; set; }
        public string ToEndpoint { get; set; }
        public bool IsExternalTower { get; set; }

        public string FromModel { get; set; }
        public string FromIp { get; set; }
        public string FromMac { get; set; }
        public string FromSerial { get; set; }
        public string FromPort { get; set; }
        public string FromUsername { get; set; }
        public string FromPassword { get; set; }
        public string FromUnlockKey { get; set; }

        public string ToModel { get; set; }
        public string ToIp { get; set; }
        public string ToMac { get; set; }
        public string ToSerial { get; set; }
        public string ToPort { get; set; }
        public string ToUsername { get; set; }
        public string ToPassword { get; set; }
        public string ToUnlockKey { get; set; }

        public string Band { get; set; }
        public string Frequency { get; set; }
        public string ChannelWidth { get; set; }
        public string Modulation { get; set; }
        public double? DistanceKm { get; set; }
        public int? CapacityMbps { get; set; }
        public string LinkRole { get; set; }
        public bool IsBackup { get; set; }
        public string Status { get; set; }
        public string Notes { get; set; }

        public PtpLinkInput ToInput() => new PtpLinkInput
        {
            Name = Name,
            FromTowerSiteId = FromTowerSiteId, ToTowerSiteId = ToTowerSiteId,
            FromDeviceId = FromDeviceId, ToDeviceId = ToDeviceId,
            FromEndpoint = FromEndpoint, ToEndpoint = ToEndpoint,
            IsExternalTower = IsExternalTower,
            FromModel = FromModel, FromIp = FromIp, FromMac = FromMac, FromSerial = FromSerial,
            FromPort = FromPort, FromUsername = FromUsername, FromPassword = FromPassword,
            FromUnlockKey = FromUnlockKey,
            ToModel = ToModel, ToIp = ToIp, ToMac = ToMac, ToSerial = ToSerial,
            ToPort = ToPort, ToUsername = ToUsername, ToPassword = ToPassword,
            ToUnlockKey = ToUnlockKey,
            Band = Band, Frequency = Frequency, ChannelWidth = ChannelWidth,
            Modulation = Modulation, DistanceKm = DistanceKm, CapacityMbps = CapacityMbps,
            LinkRole = LinkRole, IsBackup = IsBackup, Status = Status, Notes = Notes
        };
    }
}
