using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/mikrotik-devices")]
    [Authorize(Policy = "Staff")]
    public class MikroTikDevicesController : ControllerBase
    {
        private readonly MikroTikDeviceService _service;

        public MikroTikDevicesController(MikroTikDeviceService service)
        {
            _service = service;
        }

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var devices = await _service.GetAll();
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.FromMany(devices)));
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
            var device = await _service.GetById(id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(device)));
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Create([FromBody] UpsertMikroTikDeviceRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return BadRequest(ApiResponse<string>.Fail("الاسم مطلوب"));
            if (string.IsNullOrWhiteSpace(request.IpAddress) && string.IsNullOrWhiteSpace(request.VpnIp))
                return BadRequest(ApiResponse<string>.Fail("عنوان IP أو VpnIp مطلوب"));
            if (string.IsNullOrWhiteSpace(request.Password))
                return BadRequest(ApiResponse<string>.Fail("كلمة مرور الجهاز مطلوبة عند الإضافة"));

            var result = await _service.Create(request.ToEntity());
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(result), "تم إضافة السيرفر بنجاح"));
        }

        [HttpPut("{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Update(int id, [FromBody] UpsertMikroTikDeviceRequest request)
        {
            var result = await _service.Update(id, request.ToEntity());
            if (result == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.From(result), "تم التحديث"));
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var result = await _service.Delete(id);
                if (!result)
                    return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "تم الحذف بنجاح"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/check")]
        public async Task<IActionResult> CheckConnection(int id)
        {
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
                device.LastCheckedAt,
                device.LastError
            }));
        }

        [HttpPost("check-all")]
        public async Task<IActionResult> CheckAll()
        {
            var devices = await _service.CheckAllConnections();
            return Ok(ApiResponse<object>.Ok(MikroTikDeviceResponse.FromMany(devices)));
        }

        /// <summary>
        /// إعادة تسجيل كل السيرفرات في جدول nas بقاعدة RADIUS. لا يلمس أي راوتر:
        /// يكتب في القاعدة فقط، ويُرجع سطراً لكل جهاز حتى لا يُلقّى الفشل بصمت.
        /// </summary>
        [HttpPost("sync-nas")]
        [Authorize(Roles = "Admin")]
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
    }
}
