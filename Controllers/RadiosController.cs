#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// أجهزة الراديو: سجل العلَب المتصلة بالهواء، وقراءةُ إعداداتها وكتابتها.
    ///
    /// القراءات لا تُرجع أسراراً (hasPassword علمٌ فقط)، والكتابات كلها تمرّ ببوابة
    /// Radio:Control:Enabled ثم بتأكيدٍ صريح — لأن الفرق بين «حفظ البطاقة» و«إسكات
    /// هوائيٍّ على برج» لا يجب أن يكون نقرةً فائتة في نموذج.
    /// </summary>
    [ApiController]
    [Route("api/radios")]
    [Authorize(Policy = "Staff")]
    [HasPermission("radio.view")]
    public class RadiosController : ControllerBase
    {
        private readonly RadioControlService _service;
        private readonly RadioTelemetryService _telemetry;
        private readonly RadioAlertService _alerts;
        private readonly FirmwareCapabilityService _capabilities;
        private readonly RadioBlastRadiusService _impact;

        public RadiosController(RadioControlService service, RadioTelemetryService telemetry,
            RadioAlertService alerts, FirmwareCapabilityService capabilities, RadioBlastRadiusService impact)
        {
            _service = service;
            _telemetry = telemetry;
            _alerts = alerts;
            _capabilities = capabilities;
            _impact = impact;
        }

        // =========================================================
        // السجل
        // =========================================================

        [HttpGet]
        public async Task<IActionResult> GetDevices([FromQuery] int? towerId, [FromQuery] string vendor,
            [FromQuery] string status, [FromQuery] string search, [FromQuery] string model,
            [FromQuery] string ipRange, [FromQuery] string role, [FromQuery] string kind,
            [FromQuery] string lifecycle, [FromQuery] string category)
        {
            try
            {
                var devices = await _service.GetDevices(towerId, vendor, status, search,
                    model, ipRange, role, kind, lifecycle, category);
                return Ok(ApiResponse<object>.Ok(await _service.ShapeMany(devices)));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("meta")]
        public async Task<IActionResult> GetMeta()
            => Ok(ApiResponse<object>.Ok(await _service.GetMeta()));

        [HttpGet("{id:int}/detail")]
        public async Task<IActionResult> GetDetail(int id)
        {
            var detail = await _service.GetDetail(id);
            if (detail == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
            return Ok(ApiResponse<object>.Ok(detail));
        }

        /// <summary>
        /// حالة البوابة قبل أي زر: لا تعرض الشاشة «فصل الراديو» حيّاً بينما الكتابة
        /// مقفولة في الإعدادات، ولا تُخفي عنه بلا سببٍ يُقرأ.
        /// </summary>
        [HttpGet("gate")]
        public IActionResult GetGate() => Ok(ApiResponse<object>.Ok(_service.Gate()));

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetDevice(int id)
        {
            var device = await _service.GetDevice(id);
            if (device == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
            return Ok(ApiResponse<object>.Ok(await _service.Shape(device)));
        }

        [HttpPost]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Create([FromBody] RadioDeviceRequest request)
        {
            try
            {
                var device = await _service.Create(request.ToEntity());
                return Ok(ApiResponse<object>.Ok(await _service.Shape(device), "تم إضافة جهاز الراديو"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        [HttpPut("{id:int}")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] RadioDeviceRequest request)
        {
            try
            {
                var device = await _service.Update(id, request.ToEntity());
                if (device == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
                return Ok(ApiResponse<object>.Ok(await _service.Shape(device), "تم تحديث البطاقة"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        [HttpDelete("{id:int}")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                if (!await _service.Delete(id))
                    return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "حُذفت البطاقة — لم يُمسَّ الجهاز على الهواء"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        // =========================================================
        // القراءة الحيّة
        // =========================================================

        /// <summary>قراءةُ علبةٍ واحدة: تُحدّث الصورة والحالة وتُرجع ما يقوله الجهاز الآن.</summary>
        [HttpPost("{id:int}/read")]
        public async Task<IActionResult> Read(int id, CancellationToken ct)
        {
            try
            {
                var device = await _service.Read(id, ct);
                if (device.Status == "NeedsConfig")
                    return BadRequest(ApiResponse<object>.Fail(RadioControlService.ConfigurationMessage));
                return Ok(ApiResponse<object>.Ok(await _service.Shape(device), "قُرئت إعدادات الجهاز"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        /// <summary>
        /// تحديثٌ شامل. الفشلُ سطرٌ في الجدول لا استثناءٌ في الرد: برجٌ واحدٌ خارج
        /// التغطية يجب ألا يُسقط جولةً على بقية الشبكة.
        /// </summary>
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh([FromQuery] int? towerId, [FromQuery] string search, CancellationToken ct)
        {
            try
            {
                var rows = await _service.Refresh(towerId, search, ct);
                var ok = rows.Count(r => r.Ok);
                return Ok(ApiResponse<object>.Ok(rows, ok == rows.Count
                    ? $"تحديث {ok} جهاز"
                    : $"نجح {ok} وفشل {rows.Count - ok} — راجع الأعمدة"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        // =========================================================
        // المعاينة ثم التنفيذ
        // =========================================================

        [HttpPost("{id:int}/preview")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Preview(int id, [FromBody] RadioSettingsRequest request, CancellationToken ct)
        {
            try
            {
                var preview = await _service.Preview(id, (request ?? new RadioSettingsRequest()).ToSettings(), ct);
                return Ok(ApiResponse<object>.Ok(preview));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        /// <summary>
        /// تنفيذُ الكتابة. بلا confirm تُرفض: الشاشة تعرض الفرق أولاً ثم تُرسله مؤكَّداً،
        /// فلا يصل إلى الهواء ما لم يره المشغّل مكتوباً أمامه.
        /// </summary>
        [HttpPost("{id:int}/apply")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Apply(int id, [FromQuery] bool confirm,
            [FromBody] RadioSettingsRequest request, CancellationToken ct)
        {
            try
            {
                var device = await _service.Apply(id, (request ?? new RadioSettingsRequest()).ToSettings(), confirm, ct);
                return Ok(ApiResponse<object>.Ok(await _service.Shape(device),
                    "نُفِّذت الإعدادات — والقيم المعروضة ما قرأه البرنامج من الجهاز بعدها"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        /// <summary>وصلُ الراديو أو فصلُه بلا لمسٍ للتردد والقدرة.</summary>
        [HttpPost("{id:int}/power")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> Power(int id, [FromQuery] bool enabled,
            [FromQuery] bool confirm, CancellationToken ct)
        {
            try
            {
                var device = await _service.SetPower(id, enabled, confirm, ct);
                return Ok(ApiResponse<object>.Ok(await _service.Shape(device),
                    enabled ? "وُصل الراديو" : "فُصل الراديو"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        // =========================================================
        // قوالب الأوامر
        // =========================================================

        [HttpGet("templates")]
        public async Task<IActionResult> GetTemplates()
        {
            var templates = await _service.GetTemplates();
            var usage = await _service.TemplateUsage(templates.Select(t => t.Id).ToList());
            return Ok(ApiResponse<object>.Ok(templates
                .Select(t => RadioTemplateResponse.From(t,
                    usage.TryGetValue(t.Id, out var c) ? c : 0,
                    _service.TemplateWarnings(t)))
                .ToList()));
        }

        [HttpPost("templates")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> CreateTemplate([FromBody] RadioTemplateRequest request)
        {
            try
            {
                var tpl = await _service.SaveTemplate(null, request.ToEntity());
                return Ok(ApiResponse<object>.Ok(RadioTemplateResponse.From(tpl, 0, _service.TemplateWarnings(tpl)),
                    "تم حفظ القالب"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        [HttpPut("templates/{id:int}")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> UpdateTemplate(int id, [FromBody] RadioTemplateRequest request)
        {
            try
            {
                var tpl = await _service.SaveTemplate(id, request.ToEntity());
                if (tpl == null) return NotFound(ApiResponse<string>.Fail("القالب غير موجود"));
                return Ok(ApiResponse<object>.Ok(
                    RadioTemplateResponse.From(tpl, await UsageOf(tpl.Id), _service.TemplateWarnings(tpl)),
                    "تم تحديث القالب"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        [HttpDelete("templates/{id:int}")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> DeleteTemplate(int id)
        {
            try
            {
                if (!await _service.DeleteTemplate(id))
                    return NotFound(ApiResponse<string>.Fail("القالب غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "حُذف القالب"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        private async Task<int> UsageOf(int id)
        {
            var usage = await _service.TemplateUsage(new List<int> { id });
            return usage.TryGetValue(id, out var c) ? c : 0;
        }

        // =========================================================
        // تاريخُ القياساتِ والرسوم
        // =========================================================

        /// <summary>
        /// حالةُ الجامع كما هي في الإعداداتِ والقاعدة: بوابةٌ مغلقةٌ تُعرَضُ مغلقة، لأنَّ
        /// شاشةً تعرضُ منحنًى فارغاً بلا سببٍ تُرسِلُ صاحبَها يبحثُ عن عطلٍ في الشبكة.
        /// </summary>
        [HttpGet("telemetry/status")]
        public async Task<IActionResult> TelemetryStatus(CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _telemetry.StatusAsync(ct)));

        /// <summary>سلسلةُ بطاقةٍ على نافذة: 1h / 24h / 7d / 30d، بدلاءَ متساوينَ وفجواتٌ معلَنة.</summary>
        [HttpGet("{id:int}/series")]
        public async Task<IActionResult> GetSeries(int id, [FromQuery] string window, CancellationToken ct)
        {
            var series = await _telemetry.SeriesAsync(id, window, ct);
            if (series.DeviceName == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
            return Ok(ApiResponse<object>.Ok(series));
        }

        // =========================================================
        // التنبيهاتُ وقواعدُها
        // =========================================================

        /// <summary>الحيُّ أولٌ بالشدة، ثمَّ التاريخ: الشاشةُ تُري ما لم يُنظَر فيه بعد.</summary>
        [HttpGet("alerts")]
        public async Task<IActionResult> GetAlerts([FromQuery] string status, [FromQuery] int? deviceId,
            [FromQuery] int limit, CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _alerts.ListAsync(status, deviceId, limit, ct)));

        /// <summary>
        /// جولةُ تقييمٍ عند الطلب: للوحةٍ تريدُ الجوابَ الآن لا بعدَ الدورة. تقرأُ التاريخَ
        /// ولا تسألُ العلَبَ شيئاً، فلا الهواءَ تُلمَسُ هنا ولا البطاقةَ تُطرَق.
        /// </summary>
        [HttpPost("alerts/evaluate")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> EvaluateAlerts(CancellationToken ct)
        {
            try
            {
                var summary = await _alerts.EvaluateAsync(ct);
                return Ok(ApiResponse<object>.Ok(summary,
                    $"فُتِح {summary.Opened} وحُدِّث {summary.Updated} وأُغلِق {summary.Closed}"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        /// <summary>الاعترافُ إطفاءٌ باسمٍ وتاريخ: الجرسُ سكتَ والعطلُ باقٍ، والسجلُّ يقولُ من سكتَ لهُ.</summary>
        [HttpPost("alerts/{id:long}/acknowledge")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> AcknowledgeAlert(long id, CancellationToken ct)
        {
            var me = Me();
            if (me == null) return BadRequest(ApiResponse<string>.Fail("لا تُعرَفُ هويّتُك، والاعترافُ بلا اسمٍ لا يُنسَبُ لأحد"));
            if (!await _alerts.AcknowledgeAsync(id, me.Value, ct))
                return NotFound(ApiResponse<string>.Fail("التنبيه غير موجود أو مغلق"));
            return Ok(ApiResponse<string>.Ok(null, "اُعترف بالتنبيه"));
        }

        [HttpPost("alerts/{id:long}/close")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> CloseAlert(long id, CancellationToken ct)
        {
            var me = Me();
            if (me == null) return BadRequest(ApiResponse<string>.Fail("لا تُعرَفُ هويّتُك، والإغلاقُ قرارٌ يُنسَبُ لصاحبِه"));
            if (!await _alerts.CloseAsync(id, me.Value, ct))
                return NotFound(ApiResponse<string>.Fail("التنبيه غير موجود أو مغلق"));
            return Ok(ApiResponse<string>.Ok(null, "أُغلق التنبيه يدوياً — السطرُ باقٍ للشهادة"));
        }

        [HttpGet("alert-rules")]
        public async Task<IActionResult> GetAlertRules(CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _alerts.RulesAsync(ct)));

        [HttpPost("alert-rules")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> CreateAlertRule([FromBody] RadioAlertRuleInput input, CancellationToken ct)
        {
            try
            {
                var rule = await _alerts.SaveRuleAsync(null, input, ct);
                return Ok(ApiResponse<object>.Ok(new { rule.Id }, "أُضيفت القاعدة"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        [HttpPut("alert-rules/{id:int}")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> UpdateAlertRule(int id, [FromBody] RadioAlertRuleInput input,
            CancellationToken ct)
        {
            try
            {
                var rule = await _alerts.SaveRuleAsync(id, input, ct);
                return Ok(ApiResponse<object>.Ok(new { rule.Id }, "حُدّثت القاعدة"));
            }
            catch (RadioAlertService.RadioAlertRuleMissingException ex)
            {
                return NotFound(ApiResponse<string>.Fail(ex.Message));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        /// <summary>الحذفُ يُغلقُ الحيَّ ولا يمحو شاهداً: التنبيهاتُ القديمةُ تبقى للتاريخ.</summary>
        [HttpDelete("alert-rules/{id:int}")]
        [HasPermission("radio.alerts")]
        public async Task<IActionResult> DeleteAlertRule(int id, CancellationToken ct)
        {
            var me = Me();
            if (me == null) return BadRequest(ApiResponse<string>.Fail("لا تُعرَفُ هويّتُك، وحذفُ قاعدةٍ قرارٌ يُنسَب"));
            if (!await _alerts.DeleteRuleAsync(id, me.Value, ct))
                return NotFound(ApiResponse<string>.Fail("القاعدة غير موجودة"));
            return Ok(ApiResponse<string>.Ok(null, "حُذفت القاعدة وأُغلقت تنبيهاتها الحيّة"));
        }

        // =========================================================
        // Firmware ومصفوفةُ القدرات
        // =========================================================

        [HttpGet("firmware/fleet")]
        public async Task<IActionResult> GetFleet(CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _capabilities.FleetAsync(ct)));

        /// <summary>أين المجهولُ في الأسطول: سطرُ قدراتٍ ناقصٌ خبرٌ يُطلَبُ لا فراغٌ يُتجاهَل.</summary>
        [HttpGet("firmware/gaps")]
        public async Task<IActionResult> GetCapabilityGaps(CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _capabilities.GapsAsync(ct)));

        /// <summary>قدرةُ بطاقةٍ بعينِها من تركيبتِها: المشغّلُ والطرازُ والنسخة، بلا توسيعٍ تخمينيّ.</summary>
        [HttpGet("{id:int}/capabilities")]
        public async Task<IActionResult> GetCapabilities(int id, CancellationToken ct)
        {
            var device = await _service.GetDevice(id);
            if (device == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
            return Ok(ApiResponse<object>.Ok(await _capabilities.MatchAsync(device.Vendor, device.Model,
                device.Firmware, ct)));
        }

        /// <summary>سطرُ مصفوفةٍ يكتبُهُ إنسانٌ من وثيقة: لا يرفعُ برنامجاً ولا يأمُرُ علبة.</summary>
        [HttpPost("firmware/capabilities")]
        [HasPermission("radio.manage")]
        public async Task<IActionResult> UpsertCapability([FromBody] RadioFirmwareCapabilityInput input,
            CancellationToken ct)
        {
            var me = Me();
            if (me == null) return BadRequest(ApiResponse<string>.Fail("لا تُعرَفُ هويّتُك، ومصفوفةُ القدرات تُنسَبُ لقارئِها"));
            try
            {
                var row = await _capabilities.UpsertAsync(input, me.Value, ct);
                return Ok(ApiResponse<object>.Ok(new { row.Id }, "حُفظت المصفوفة"));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        // =========================================================
        // دائرةُ الأثر
        // =========================================================

        /// <summary>صحةُ رسمِ التغذية: كم ضلعاً مسجَّلاً وكم وصلةً لا اتجاهَ لها. الجوابُ يبدأ من هنا.</summary>
        [HttpGet("graph/health")]
        public async Task<IActionResult> GetGraphHealth(CancellationToken ct)
            => Ok(ApiResponse<object>.Ok(await _impact.HealthAsync(ct)));

        [HttpGet("{id:int}/impact")]
        public async Task<IActionResult> GetImpact(int id, CancellationToken ct)
        {
            var impact = await _impact.ForDeviceAsync(id, ct);
            if (impact == null) return NotFound(ApiResponse<string>.Fail("جهاز الراديو غير موجود"));
            return Ok(ApiResponse<object>.Ok(impact));
        }

        [HttpGet("sites/{siteId:int}/impact")]
        public async Task<IActionResult> GetSiteImpact(int siteId, CancellationToken ct)
        {
            var impact = await _impact.ForSiteAsync(siteId, ct);
            if (impact == null) return NotFound(ApiResponse<string>.Fail("الموقع غير موجود"));
            return Ok(ApiResponse<object>.Ok(impact));
        }

        /// <summary>«ماذا لو» ببطاقاتٍ معدودة: الأثرُ مجموعةٌ واحدة، لأنَّ الطريقَ الثاني قد يسقطُ هو الآخر.</summary>
        [HttpPost("impact/simulate")]
        public async Task<IActionResult> SimulateImpact([FromBody] RadioImpactSimulateRequest request,
            CancellationToken ct)
        {
            try
            {
                var impact = await _impact.SimulateAsync(request?.DeviceIds, ct);
                if (impact == null) return NotFound(ApiResponse<string>.Fail("لا بطاقةً من الطلبِ في السجل"));
                return Ok(ApiResponse<object>.Ok(impact));
            }
            catch (Exception ex)
            {
                return Fail(ex);
            }
        }

        private int? Me()
            => int.TryParse(User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id)
                ? id
                : (int?)null;

        private IActionResult Fail(Exception ex)
            => BadRequest(ApiResponse<string>.Fail(ex.Message));
    }
}
