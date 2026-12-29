using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/mikrotik-devices")]
    [Authorize(Policy = "Staff")]
    public class MikroTikDevicesController : ControllerBase
    {
        private readonly MikroTikDeviceService _service;
        private readonly TowerAdoptionService _tower;
        private readonly ILogger<MikroTikDevicesController> _logger;

        public MikroTikDevicesController(MikroTikDeviceService service,
            TowerAdoptionService tower, ILogger<MikroTikDevicesController> logger)
        {
            _service = service;
            _tower = tower;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var devices = await _service.GetAll();
            var counts = await _service.CountClientsByServerAsync();
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.FromMany(devices, counts)));
        }

        /// <summary>لوحة الفروع: تجميع حسب Region</summary>
        [HttpGet("by-region")]
        public async Task<IActionResult> GetByRegion()
        {
            var data = await _service.GetGroupedByRegion();
            return Ok(ApiResponse<object>.Ok(data));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));
            var device = await _service.GetById(id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(device)));
        }

        [HttpPost]
        [HasPermission("mikrotik.device.create")]
        public async Task<IActionResult> Create([FromBody] UpsertMikroTikDeviceRequest request)
        {
            var validation = ValidateRequest(request, true);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var result = await _service.Create(request.ToEntity());
                return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(result),
                    result.TowerAdoption?.Sentence ?? "تم إضافة السيرفر بنجاح"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Create MikroTik device failed");
                return StatusCode(502, ApiResponse<string>.Fail("تعذّر حفظ جهاز MikroTik — راجع اتصال قاعدة البيانات وسجل الخادم"));
            }
        }

        [HttpPut("{id}")]
        [HasPermission("mikrotik.device.update")]
        public async Task<IActionResult> Update(int id, [FromBody] UpsertMikroTikDeviceRequest request)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));
            var validation = ValidateRequest(request, false);
            if (validation != null) return BadRequest(ApiResponse<string>.Fail(validation));

            try
            {
                var result = await _service.Update(id, request);
                if (result == null)
                    return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
                return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(result), "تم التحديث"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Update MikroTik device {DeviceId} failed", id);
                return StatusCode(502, ApiResponse<string>.Fail("تعذّر تحديث جهاز MikroTik — راجع اتصال قاعدة البيانات وسجل الخادم"));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("mikrotik.device.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));
            try
            {
                var result = await _service.Delete(id);
                if (!result)
                    return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "تم الحذف بنجاح"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Delete MikroTik device {DeviceId} failed", id);
                return BadRequest(ApiResponse<string>.Fail(
                    "تعذّر حذف الجهاز — تأكد من عدم وجود عملاء مرتبطين به ثم حاول مرة أخرى"));
            }
        }

        [HttpGet("{id}/configuration")]
        [HasPermission("mikrotik.device.config.view")]
        public async Task<IActionResult> Configuration(int id, [FromServices] MikroTikService mikroTik)
        {
            Response.Headers["Cache-Control"] = "no-store";
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));
            var device = await _service.GetById(id);
            if (device == null) return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
            if (!device.IsEnabled) return BadRequest(ApiResponse<string>.Fail("السيرفر معطّل في اللوحة"));
            try
            {
                var configuration = await mikroTik.GetConfigurationAsync(device, HttpContext.RequestAborted);
                return Ok(ApiResponse<RouterConfiguration>.Ok(configuration));
            }
            catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                _logger.LogWarning("تعذّرت قراءة إعدادات السيرفر {DeviceId}: {ErrorType}", id, ex.GetType().Name);
                return StatusCode(502, ApiResponse<string>.Fail("تعذّرت قراءة إعدادات السيرفر؛ تحقق من اتصال النفق وصلاحية القراءة"));
            }
        }

        [HttpPost("{id}/check")]
        public async Task<IActionResult> CheckConnection(int id)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));
            var device = await _service.CheckConnection(id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            return Ok(ApiResponse<object>.Ok(new
            {
                device.Id,
                device.Name,
                device.Region,
                device.IsOnline,
                device.Status,
                device.RouterIdentity,
                device.RouterOsVersion,
                device.RadiusWarnings,
                device.LastCheckedAt,
                device.LastError
            }));
        }

        /// <summary>
        /// إعادةُ إبراجٍ وقراءةِ ما على السيرفر: للراوترِ الذي لم يُجبْ وقتَ الإضافةِ —
        /// أُضيفَ والنفقُ لم يُرفَع، أو رُفِعَ النفقُ بعدَها. لا يمسُّ اتصالاً ولا يقطعُ
        /// جلسةً؛ يقرأُ جدولَ الجيرانِ ويُدْمِجُ ما فيهِ في جردِ البرج.
        /// </summary>
        [HttpPost("{id}/scan-tower")]
        [HasPermission("mikrotik.device.tower.adopt")]
        public async Task<IActionResult> ScanTower(int id)
        {
            if (id <= 0) return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز غير صالح"));

            TowerAdoptionReport report;
            try
            {
                report = await _tower.AdoptAsync(id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scan tower for device {DeviceId} failed", id);
                return BadRequest(ApiResponse<string>.Fail("تعذّر إبراجُ السيرفر أو قراءةُ تجهيزاتِه — راجع سجلَّ الخادم"));
            }

            if (report == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            return Ok(ApiResponse<object>.Ok(report, report.Sentence));
        }

        [HttpPost("check-all")]
        public async Task<IActionResult> CheckAll()
        {
            try
            {
                var devices = await _service.CheckAllConnections();
                var counts = await _service.CountClientsByServerAsync();
                return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.FromMany(devices, counts)));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Check all MikroTik devices failed");
                return StatusCode(502, ApiResponse<string>.Fail("تعذّر فحص أجهزة MikroTik — راجع سجل الخادم"));
            }
        }

        /// <summary>
        /// جدول nas كما هو في قاعدة RADIUS، مع البطاقة التي يشير إليها كل سطر.
        /// قراءةٌ فقط ولا قيمة لأي سرّ: الطولُ والمصدرُ «عام/جهاز» وحسب.
        /// </summary>
        [HttpGet("nas")]
        public async Task<IActionResult> GetNasBoard()
        {
            var board = await _service.ListNasAsync();
            return Ok(ApiResponse<object>.Ok(board));
        }

        /// <summary>
        /// إعادة تسجيل كل السيرفرات في جدول nas بقاعدة RADIUS. لا يلمس أي راوتر:
        /// يكتب في القاعدة فقط، ويُرجع سطراً لكل جهاز حتى لا يُلقّى الفشل بصمت.
        /// </summary>
        [HttpPost("sync-nas")]
        [HasPermission("mikrotik.nas.sync")]
        public async Task<IActionResult> SyncNas()
        {
            var rows = await _service.SyncNasAll();
            var ok = rows.Count(r => r.Ok);
            return Ok(ApiResponse<object>.Ok(new
            {
                total = rows.Count,
                registered = ok,
                failed = rows.Count - ok,
                rows
            }, ok == rows.Count
                ? $"تم تسجيل {ok} من الراوترات في جدول nas"
                : $"سُجِّل {ok} وفشل {rows.Count - ok} — راجع الرسائل في التفصيل"));
        }

        private static string? ValidateRequest(UpsertMikroTikDeviceRequest request, bool creating)
        {
            if (request == null) return "بيانات جهاز MikroTik غير صالحة";

            var validation = NetworkInputValidation.Text(request.Name, "اسم الجهاز", 128, required: true)
                ?? NetworkInputValidation.Text(request.Region, "المنطقة", 128)
                ?? NetworkInputValidation.IpAddress(request.IpAddress, "عنوان IP")
                ?? NetworkInputValidation.IpAddress(request.VpnIp, "عنوان VPN")
                ?? NetworkInputValidation.IpAddress(request.PublicIp, "عنوان IP العام")
                ?? NetworkInputValidation.Identifier(request.Username, "اسم مستخدم API", required: false)
                ?? NetworkInputValidation.Text(request.Location, "الموقع", 200)
                ?? NetworkInputValidation.Text(request.Notes, "ملاحظات الجهاز", 2000);
            if (validation != null) return validation;

            if (string.IsNullOrWhiteSpace(request.IpAddress) && string.IsNullOrWhiteSpace(request.VpnIp))
                return "عنوان IP أو VpnIp مطلوب";

            var connectionType = (request.ConnectionType ?? string.Empty).Trim();
            if (connectionType.Length > 0 &&
                !new[] { "L2TP", "WireGuard", "Direct" }.Contains(connectionType, StringComparer.OrdinalIgnoreCase))
                return "نوع الاتصال يجب أن يكون L2TP أو WireGuard أو Direct";

            // نمطُ الخدمةِ يقرّرُ أين تُقرأُ الجلساتُ: قيمةٌ حرّةٌ هنا تعني راوترَ HotSpotٍ
            // يُقاسُ بأسطرِ PPP الفارغةِ فيُعلَنُ «لا أحدَ متصلٍ» على شبكةٍ مليئةٍ بالمشتركين.
            var serverMode = (request.ServerMode ?? string.Empty).Trim();
            if (serverMode.Length > 0 &&
                !new[] { "PPPoE", "HotSpot" }.Contains(serverMode, StringComparer.OrdinalIgnoreCase))
                return "نمط الخدمة يجب أن يكون PPPoE أو HotSpot";

            if (request.ApiPort is < 1 or > 65535)
                return "منفذ API يجب أن يكون بين 1 و65535";

            if (creating)
            {
                validation = NetworkInputValidation.Secret(request.Password, "كلمة مرور الجهاز");
                if (validation != null) return validation;
            }
            else if (!string.IsNullOrWhiteSpace(request.Password))
            {
                validation = NetworkInputValidation.Secret(request.Password, "كلمة مرور الجهاز");
                if (validation != null) return validation;
            }

            if (!string.IsNullOrWhiteSpace(request.RadiusSecret))
            {
                validation = NetworkInputValidation.Secret(request.RadiusSecret, "سر RADIUS", 60);
                if (validation != null) return validation;
            }

            request.Name = request.Name.Trim();
            request.IpAddress = (request.IpAddress ?? string.Empty).Trim();
            if (request.Region != null) request.Region = request.Region.Trim();
            if (request.VpnIp != null) request.VpnIp = request.VpnIp.Trim();
            if (request.PublicIp != null) request.PublicIp = request.PublicIp.Trim();
            if (request.Username != null) request.Username = request.Username.Trim();
            if (request.Location != null) request.Location = request.Location.Trim();
            if (request.Notes != null) request.Notes = request.Notes.Trim();
            if (connectionType.Length > 0)
                request.ConnectionType = new[] { "L2TP", "WireGuard", "Direct" }
                    .First(t => string.Equals(t, connectionType, StringComparison.OrdinalIgnoreCase));
            return null;
        }
    }
}
