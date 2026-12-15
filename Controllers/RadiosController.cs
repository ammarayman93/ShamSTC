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

        public RadiosController(RadioControlService service)
        {
            _service = service;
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

        private IActionResult Fail(Exception ex)
            => BadRequest(ApiResponse<string>.Fail(ex.Message));
    }
}
