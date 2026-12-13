using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// بوابةُ الآلاتِ لأجهزةِ البصمة: عاملُ سحبٍ واحدٌ يسأل عن الأجهزةِ القابلةِ للسحب،
    /// يدفعُ بصماتِها، ويبلّغُ عن حالةِ كلِّ دورة. لا موظفَ هنا ولا توكنَ جلسة، فالبابُ
    /// مفتوحٌ عمداً ويحرسُهُ مفتاحٌ مشتركٌ من البيئة؛ وبلا مفتاحٍ مضبوطٍ يُغلقُ على نفسه
    /// (503) بدلَ أن يبقى مفتوحاً بمفتاحٍ فارغ. كلمةُ مرورِ الجهازِ لا تخرجُ من هنا أبداً —
    /// عاملُ السحب يُعطى مفتاحَ الاتصالِ من بيئتِه لا من القاعدة.
    /// </summary>
    [ApiController]
    [Route("api/hr/ingest")]
    [AllowAnonymous]
    public class HrIngestController : ControllerBase
    {
        private const int MaxPunchesPerBatch = 5000;

        private readonly AppDbContext _context;
        private readonly HrService _hr;
        private readonly IConfiguration _config;

        public HrIngestController(AppDbContext context, HrService hr, IConfiguration config)
        {
            _context = context;
            _hr = hr;
            _config = config;
        }

        private string ConfiguredKey => _config["HrIngest:Key"];

        private IActionResult DenyIfUnallowed()
        {
            if (!HrIngestAuth.IsConfigured(ConfiguredKey))
                return StatusCode(503, ApiResponse<string>.Fail(
                    "استقبال البصمات غير مفعّل على السيرفر: اضبط HR_INGEST_KEY (32 حرفاً على الأقل) ثم أعد تشغيل الخلفية"));

            Request.Headers.TryGetValue(HrIngestAuth.HeaderName, out var provided);
            if (!HrIngestAuth.Matches(ConfiguredKey, provided.ToString()))
                return Unauthorized(ApiResponse<string>.Fail("مفتاح استقبال البصمات غير صحيح"));

            return null;
        }

        /// <summary>الأجهزة التي يُتوقَّع من عامل السحب قرعُ بابها: مفعّلة، سحب، ولها عنوان.</summary>
        [HttpGet("devices")]
        public async Task<IActionResult> GetPullableDevices()
        {
            var denied = DenyIfUnallowed();
            if (denied != null) return denied;

            var devices = await _context.FingerprintDevices.AsNoTracking()
                .Where(d => d.IsActive && d.Protocol == "Pull")
                .OrderBy(d => d.Id)
                .Select(d => new
                {
                    d.Id,
                    d.Name,
                    d.IpAddress,
                    d.Port,
                    d.SerialNumber
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                items = devices.Select(d => new
                {
                    d.Id,
                    d.Name,
                    d.IpAddress,
                    d.Port,
                    d.SerialNumber,
                    pullable = !string.IsNullOrWhiteSpace(d.IpAddress)
                })
            }));
        }

        /// <summary>بلاغُ دورة: يحرّك «متصل» و«آخر ظهور»، ويُبقي سببَ آخر فشلٍ ظاهراً في الشاشة.</summary>
        [HttpPost("status")]
        public async Task<IActionResult> ReportStatus([FromBody] IngestDeviceStatusDto dto)
        {
            var denied = DenyIfUnallowed();
            if (denied != null) return denied;

            if (dto == null || dto.DeviceId <= 0)
                return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز مطلوب"));

            var device = await _context.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == dto.DeviceId);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));

            // «آخر ظهور» وقتُ آخر اتصالٍ ناجحٍ بالجهاز، لا وقتُ آخر بلاغٍ عنه
            device.IsOnline = dto.Ok;
            if (dto.Ok) device.LastSeenAt = DateTime.Now;
            device.LastError = dto.Ok || string.IsNullOrWhiteSpace(dto.Message)
                ? null
                : Truncate(dto.Message.Trim(), 300);

            await _context.SaveChangesAsync();
            return Ok(ApiResponse<object>.Ok(new { device.Id, device.IsOnline, device.LastSeenAt, device.LastError }));
        }

        /// <summary>
        /// بصماتٌ مدفوعةٌ من عامل السحب. التكرارُ يُردُّ بمعرّفِ السجلِ عند الجهاز
        /// (فهرسٌ فريدٌ على الجهاز + المعرّف)، والبصمةُ بلا موظفٍ مطابقٍ تُحفَظُ ولا تُرمى.
        /// </summary>
        [HttpPost("punches")]
        public async Task<IActionResult> IngestPunches([FromBody] SaveIngestPunchesDto dto)
        {
            var denied = DenyIfUnallowed();
            if (denied != null) return denied;

            if (dto?.Punches == null || dto.Punches.Count == 0)
                return BadRequest(ApiResponse<string>.Fail("أرسل قائمة البصمات"));
            if (dto.Punches.Count > MaxPunchesPerBatch)
                return BadRequest(ApiResponse<string>.Fail(
                    $"الدفعة الواحدة يجب ألا تتجاوز {MaxPunchesPerBatch} بصمة — قسّمها"));
            if (!dto.DeviceId.HasValue || dto.DeviceId.Value <= 0)
                return BadRequest(ApiResponse<string>.Fail("معرّف الجهاز مطلوب في استقبال الآلات"));

            // بلا معرّفِ سجلٍ لا تكرارَ يُمنَع: عامل السحب يعرف معرّفَه عند الجهاز
            if (dto.Punches.Any(p => p == null || string.IsNullOrWhiteSpace(p.ExternalId)))
                return BadRequest(ApiResponse<string>.Fail(
                    "كل بصمة تحتاج ExternalId — هو ما يمنع تسجيلها مرتين عند إعادة السحب"));

            var device = await _context.FingerprintDevices.FirstOrDefaultAsync(d => d.Id == dto.DeviceId.Value);
            if (device == null)
                return NotFound(ApiResponse<string>.Fail("الجهاز غير موجود"));
            if (!device.IsActive)
                return BadRequest(ApiResponse<string>.Fail("الجهاز معطّل — فعّله من شاشة أجهزة البصمة أولاً"));

            int saved, skipped, unmatched;
            try
            {
                (saved, skipped, unmatched) = await _hr.SavePunchesAsync(device.Id, dto.Punches);
            }
            catch (DbUpdateException)
            {
                // عاملانِ على القاعدة نفسِها في اللحظة نفسِها: الفهرسُ الفريدُ ردَّ الدفعةَ كلَّها.
                // إعادةُ الدورة القادمة تقرأ الموجودَ فتُسقط المكرَّرَ بدلَ أن تُعيدَ كتابتَه.
                return Conflict(ApiResponse<string>.Fail("تعارضُ حفظٍ متزامن — تُعاد الدفعة في الدورة القادمة"));
            }

            device.IsOnline = true;
            device.LastSeenAt = DateTime.Now;
            device.LastError = null;
            await _context.SaveChangesAsync();

            return Ok(ApiResponse<object>.Ok(new { saved, skipped, unmatched },
                $"حُفظت {saved} بصمة | {skipped} مكررة | {unmatched} بلا موظف مطابق"));
        }

        private static string Truncate(string value, int max) =>
            value.Length <= max ? value : value.Substring(0, max);
    }
}
