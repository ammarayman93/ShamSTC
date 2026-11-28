using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.backend.Controllers
{
    /// <summary>
    /// جرسُ الموظّف: ما كُتب له هو، لا ما استنتجته الشاشة من أرقامٍ عامة.
    ///
    /// القراءةُ بلا رمز صلاحية — فقط سياسة الموظفين. الإشعارُ سطرٌ في سجلّ صاحبه،
    /// ومَن يملك السطر يقرؤه؛ حصرُه بصلاحيةٍ كان يجعل انقطاعَ برجٍ يصل إلى جرسٍ
    /// لا يُفتح. الكتابةُ هنا لا تنشئ حدثاً: الأسطرَ تكتبها دورةُ التلمترية، وهذه
    /// النقاطُ تقرأها وتُعلّمها مقروءةً وتُبيّن من حُدِّد لها.
    ///
    /// تحديدُ المستلمين صلاحيةُ إعدادٍ لا صلاحيةُ شبكة: «مَن يُنبَّه» قرارٌ في سياسة
    /// الدوام، لا فعلٌ على الجهاز، لذلك هو تحت settings.manage وحدها.
    /// </summary>
    [ApiController]
    [Route("api/alerts")]
    [Authorize(Policy = "Staff")]
    public class AlertsController : ControllerBase
    {
        private readonly AlertService _alerts;
        private readonly AuditService _audit;

        public AlertsController(AlertService alerts, AuditService audit)
        {
            _alerts = alerts;
            _audit = audit;
        }

        private int UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : 0;
            }
        }

        /// <summary>سجلّ تنبيهاتي — المقروء منها وغيره، والأحدث أولاً.</summary>
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool unreadOnly, [FromQuery] int take = 50)
        {
            if (UserId == 0) return Unauthorized(ApiResponse<string>.Fail("جلسة غير صالحة"));
            var rows = await _alerts.ListAsync(UserId, unreadOnly, take);
            return Ok(ApiResponse<AlertListDto>.Ok(rows));
        }

        [HttpPost("{id:int}/read")]
        public async Task<IActionResult> MarkRead(int id)
        {
            var found = await _alerts.MarkReadAsync(id, UserId);
            if (!found) return NotFound(ApiResponse<string>.Fail("التنبيه غير موجود"));
            return Ok(ApiResponse<string>.Ok("تم"));
        }

        /// <summary>«اقرأ الكل»: إعادةُ الضبط بيد المستخدم، لا بصمتٍ عند فتح الجرس.</summary>
        [HttpPost("read-all")]
        public async Task<IActionResult> MarkAllRead()
        {
            if (UserId == 0) return Unauthorized(ApiResponse<string>.Fail("جلسة غير صالحة"));
            var count = await _alerts.MarkAllReadAsync(UserId);
            return Ok(ApiResponse<object>.Ok(new { count }));
        }

        /// <summary>مَن حُدِّد لهذا الحدث؟ القائمةُ الكاملة بعلاماتها، لا المحدَّدون وحدهم.</summary>
        [HttpGet("recipients")]
        [HasPermission("settings.manage")]
        public async Task<IActionResult> Recipients([FromQuery] string eventType, [FromQuery] int towerSiteId)
        {
            var rows = await _alerts.RecipientsAsync(eventType, towerSiteId);
            return Ok(ApiResponse<List<AlertRecipientDto>>.Ok(rows));
        }

        [HttpPut("recipients")]
        [HasPermission("settings.manage")]
        public async Task<IActionResult> SetRecipients([FromBody] SetAlertRecipientsDto dto)
        {
            try
            {
                if (dto == null) return BadRequest(ApiResponse<string>.Fail("لا بيانات"));

                var normalized = AlertService.NormalizeEvent(dto.EventType);
                var ids = dto.UserIds ?? new List<int>();

                await _alerts.SetRecipientsAsync(normalized, dto.TowerSiteId, ids);

                await _audit.Log("AlertRecipients", "AlertSubscription", dto.TowerSiteId,
                    $"{normalized} — " + (dto.TowerSiteId > AlertService.AnyTower
                        ? $"برج #{dto.TowerSiteId}"
                        : "كل الأبراج") + $" → {ids.Count} مستخدماً");

                return Ok(ApiResponse<string>.Ok("تم الحفظ"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
