using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// أجهزة البصمة الموصولة على السيرفر — جهاز لكل مكان. كلمة مرور الجهاز تُحفظ
    /// مشفّرة ولا ترجع في أي رد، والفراغ عند التعديل يعني «أبقِ المحفوظ».
    /// </summary>
    [ApiController]
    [Route("api/hr/devices")]
    [Authorize(Policy = "Staff")]
    [HasPermission("hr.devices.view")]
    public class HrDevicesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public HrDevicesController(AppDbContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        private static object Shape(FingerprintDevice d, int punchCount, int unassignedCount) => new
        {
            d.Id,
            d.Name,
            d.Location,
            d.Model,
            d.Protocol,
            d.IpAddress,
            d.Port,
            d.ApiUsername,
            HasPassword = !string.IsNullOrEmpty(d.ApiPassword),
            d.SerialNumber,
            d.IsActive,
            d.IsOnline,
            d.LastSeenAt,
            d.LastError,
            d.CreatedAt,
            PunchCount = punchCount,
            UnassignedCount = unassignedCount
        };

        private async Task<Dictionary<int, (int Total, int Unassigned)>> PunchCountsAsync(IEnumerable<int> deviceIds)
        {
            var ids = deviceIds.ToList();
            if (ids.Count == 0) return new Dictionary<int, (int, int)>();

            // عدّ في قاعدة البيانات بدل تحميل البصمات في الذاكرة (قد تصل لمئات الآلاف)
            var rows = await _context.AttendanceLogs.AsNoTracking()
                .Where(l => l.DeviceId != null && ids.Contains(l.DeviceId.Value))
                .GroupBy(l => l.DeviceId.Value)
                .Select(g => new { DeviceId = g.Key, Total = g.Count(), Unassigned = g.Count(l => l.EmployeeId == null) })
                .ToListAsync();

            return rows.ToDictionary(r => r.DeviceId, r => (r.Total, r.Unassigned));
        }

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var devices = await _context.FingerprintDevices.AsNoTracking()
                .OrderBy(d => d.Name)
                .ToListAsync();

            var counts = await PunchCountsAsync(devices.Select(d => d.Id));

            return Ok(ApiResponse<object>.Ok(devices.Select(d =>
            {
                counts.TryGetValue(d.Id, out var c);
                return Shape(d, c.Total, c.Unassigned);
            })));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetOne(int id)
        {
            var device = await _context.FingerprintDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            var counts = await PunchCountsAsync(new[] { id });
            counts.TryGetValue(id, out var c);

            return Ok(ApiResponse<object>.Ok(Shape(device, c.Total, c.Unassigned)));
        }

        [HttpPost]
        [HasPermission("hr.devices.manage")]
        public async Task<IActionResult> Create([FromBody] SaveFingerprintDeviceDto dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الجهاز مطلوب"));

            if (!string.IsNullOrWhiteSpace(dto.SerialNumber) &&
                await _context.FingerprintDevices.AnyAsync(d => d.SerialNumber == dto.SerialNumber.Trim()))
                return BadRequest(ApiResponse<string>.Fail("هذا الرقم التسلسلي مسجّل لجهاز آخر"));

            var device = new FingerprintDevice
            {
                Name = dto.Name.Trim(),
                Location = Trim(dto.Location),
                Model = Trim(dto.Model),
                Protocol = string.IsNullOrWhiteSpace(dto.Protocol) ? "Push" : dto.Protocol.Trim(),
                IpAddress = Trim(dto.IpAddress),
                Port = dto.Port <= 0 ? 4370 : dto.Port,
                ApiUsername = Trim(dto.ApiUsername),
                ApiPassword = string.IsNullOrWhiteSpace(dto.ApiPassword) ? null : dto.ApiPassword,
                SerialNumber = Trim(dto.SerialNumber),
                IsActive = dto.IsActive,
                CreatedAt = DateTime.Now
            };

            _context.FingerprintDevices.Add(device);
            await _context.SaveChangesAsync();

            await _audit.Log("Create", "FingerprintDevice", device.Id, device.Name);
            return Ok(ApiResponse<object>.Ok(new { device.Id, device.Name }, "تم إضافة جهاز البصمة"));
        }

        [HttpPut("{id}")]
        [HasPermission("hr.devices.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] SaveFingerprintDeviceDto dto)
        {
            var device = await _context.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            if (dto == null || string.IsNullOrWhiteSpace(dto.Name))
                return BadRequest(ApiResponse<string>.Fail("اسم الجهاز مطلوب"));

            if (!string.IsNullOrWhiteSpace(dto.SerialNumber) &&
                await _context.FingerprintDevices.AnyAsync(d => d.SerialNumber == dto.SerialNumber.Trim() && d.Id != id))
                return BadRequest(ApiResponse<string>.Fail("هذا الرقم التسلسلي مسجّل لجهاز آخر"));

            device.Name = dto.Name.Trim();
            device.Location = Trim(dto.Location);
            device.Model = Trim(dto.Model);
            device.Protocol = string.IsNullOrWhiteSpace(dto.Protocol) ? device.Protocol : dto.Protocol.Trim();
            device.IpAddress = Trim(dto.IpAddress);
            device.Port = dto.Port <= 0 ? device.Port : dto.Port;
            device.ApiUsername = Trim(dto.ApiUsername);
            device.SerialNumber = Trim(dto.SerialNumber);
            device.IsActive = dto.IsActive;

            // كلمة مرور فارغة = إبقاء المحفوظة، لا مسحها
            if (!string.IsNullOrWhiteSpace(dto.ApiPassword))
                device.ApiPassword = dto.ApiPassword;

            await _context.SaveChangesAsync();

            await _audit.Log("Update", "FingerprintDevice", id, device.Name);
            return Ok(ApiResponse<string>.Ok(null, "تم تحديث الجهاز"));
        }

        [HttpDelete("{id}")]
        [HasPermission("hr.devices.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            var device = await _context.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == id);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            // حذف الجهاز يحذف بصمه الخام تبعاً للمفتاح الأجنبي (Cascade) — مرفوض بصمت
            var logs = await _context.AttendanceLogs.CountAsync(l => l.DeviceId == id);
            if (logs > 0)
                return BadRequest(ApiResponse<string>.Fail(
                    $"للجهاز {logs} بصمة خام محفوظة. احذف البصمات أولاً أو عطّل الجهاز بدل حذفه."));

            _context.FingerprintDevices.Remove(device);
            await _context.SaveChangesAsync();

            await _audit.Log("Delete", "FingerprintDevice", id, device.Name);
            return Ok(ApiResponse<string>.Ok(null, "تم حذف الجهاز"));
        }

        private static string Trim(string v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }
}
