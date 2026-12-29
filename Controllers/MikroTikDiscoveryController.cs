using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// تبويبة «المايكروتيك الجديد»: من ظهر على الشبكة ولم تُفتح له بطاقة بعد.
    ///
    /// القراءةُ لكل الموظفين لأن الفنيّ في البرج يحتاج أن يرى جهازه قبل أن يسمّيه،
    /// والكتابةُ للإدارة وحدها لأن تسجيلَ بطاقةٍ يفتح وصلةَ API دائمة على راوتر.
    /// لا يخرج من هنا سرٌّ إطلاقاً: كلمة المرور تمرّ في الطلب وتُرمى معه.
    /// </summary>
    [ApiController]
    [Route("api/mikrotik-discovery")]
    [Authorize(Policy = "Staff")]
    public class MikroTikDiscoveryController : ControllerBase
    {
        private readonly MikroTikDiscoveryService _discovery;
        private readonly IConfiguration _config;

        public MikroTikDiscoveryController(MikroTikDiscoveryService discovery, IConfiguration config)
        {
            _discovery = discovery;
            _config = config;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string status)
        {
            var rows = await _discovery.ListAsync(status);
            return Ok(ApiResponse<object>.Ok(rows));
        }

        /// <summary>
        /// حالة المكتشف قبل أي زرّ: هل الحلقةُ الخلفيةُ تعمل، وهل اللمسُ أصلاً مسموح.
        /// شاشةٌ لا تعرف أن MikroTik:Enabled مطفأ تعرض «لم يظهر أحد» بينما الحقيقة
        /// أن أحداً لم يُسأل.
        /// </summary>
        [HttpGet("status")]
        public IActionResult Status()
        {
            var workerEnabled = _config.GetValue<bool?>("MikroTikDiscovery:Enabled") ?? false;
            return Ok(ApiResponse<object>.Ok(new
            {
                apiEnabled = _config.GetValue<bool?>("MikroTik:Enabled") ?? false,
                autoSweep = workerEnabled,
                intervalMinutes = Math.Max(1, _config.GetValue<int?>("MikroTikDiscovery:IntervalMinutes") ?? 5),
                freshWindowMinutes = (int)DiscoveredDeviceResponse.FreshWindow.TotalMinutes
            }));
        }

        [HttpPost("sweep")]
        [HasPermission("mikrotik.discovery.sweep")]
        public async Task<IActionResult> Sweep()
        {
            try
            {
                var result = await _discovery.SweepAsync("شاشة", 3);
                var message = result.RoutersAnswered == 0
                    ? "لم يجب أيُّ راوتر — راجع صفحة السيرفرات"
                    : $"{result.Seen} جاراً من {result.RoutersAnswered} راوتراً، {result.Fresh} ظهر حديثاً";
                return Ok(ApiResponse<object>.Ok(result, message));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>فحصُ عنوانٍ قبل التسجيل: هويةٌ وإصدارٌ، وسطرٌ في القائمة إن نجح.</summary>
        [HttpPost("probe")]
        [HasPermission("mikrotik.discovery.probe")]
        public async Task<IActionResult> Probe([FromBody] ProbeAddressRequest dto)
        {
            try
            {
                var probe = await _discovery.ProbeAsync(dto);
                return Ok(ApiResponse<object>.Ok(new
                {
                    probe.Identity,
                    probe.Version,
                    probe.BoardName,
                    probe.Uptime,
                    probe.RadiusWarnings
                }, $"متصل بـ {probe.Identity ?? "الجهاز"}"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("manual")]
        [HasPermission("mikrotik.discovery.manual.add")]
        public async Task<IActionResult> AddManual([FromBody] ManualDeviceRequest dto)
        {
            try
            {
                var row = await _discovery.AddManualAsync(dto?.Address, dto?.Port ?? 8728, dto?.Notes);
                return Ok(ApiResponse<object>.Ok(row.Id, "أُضيف السطر"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/ignore")]
        [HasPermission("mikrotik.discovery.ignore")]
        public async Task<IActionResult> Ignore(int id, [FromBody] IgnoreDeviceRequest dto)
        {
            try
            {
                await _discovery.SetStatusAsync(id, "Ignored", dto?.Notes);
                return Ok(ApiResponse<string>.Ok(null, "تجاهُلنا هذا الجهاز — يبقى في السجل"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/restore")]
        [HasPermission("mikrotik.discovery.restore")]
        public async Task<IActionResult> Restore(int id)
        {
            try
            {
                await _discovery.SetStatusAsync(id, "New", null);
                return Ok(ApiResponse<string>.Ok(null, "عاد إلى قائمة الجديد"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// بطاقةٌ من سطرٍ مكتشَف، مع تطبيق القالب إن طُلب. الردُّ نتائج سطراً سطراً:
        /// «تم» بعد عشرة أوامر لا تخبر الفنيّ أيَّها فشل ولماذا.
        /// </summary>
        [HttpPost("{id}/register")]
        [HasPermission("mikrotik.discovery.register")]
        public async Task<IActionResult> Register(int id, [FromBody] RegisterDiscoveredDeviceRequest dto)
        {
            try
            {
                var (device, apply, applyError) = await _discovery.RegisterAsync(id, dto);
                var message = applyError != null
                    ? $"سُجِّل الجهاز «{device.Name}» لكن تعذّر تطبيق القالب: {applyError}"
                    : apply == null
                        ? "تم تسجيل الجهاز"
                        : $"سُجِّل الجهاز وطُبّق القالب ({apply.Count(o => o.Ok)}/{apply.Count} أمراً)";
                // السطرُ هو ما يقرؤهُ الفنيُّ في تلكَ اللحظة: إبراجُ السيرفرِ وجيرانُهُ
                // عملٌ تمَّ عليهِ، فلو لم يُذكَرْ ظَنَّ البطاقةَ وُضِعَت وحدها في الصفحة.
                if (device.TowerAdoption != null)
                    message = $"{message} — {device.TowerAdoption.Sentence}";
                return Ok(ApiResponse<object>.Ok(new
                {
                    device = MikroTikDeviceResponse.From(device),
                    apply = apply == null ? null : ApplyProvisionResponse.From(apply),
                    applyError
                }, message));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
