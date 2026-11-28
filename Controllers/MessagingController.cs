using System;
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
    /// شاشة الموظّف للرسائل الخارجة: ترحيبُ مشتركٍ جديد، وتنبيهُ ما قبل الانتهاء،
    /// وإشعارُ التفعيل.
    ///
    /// لا نقطةَ هنا تُنشئ رسالةً من الصفر: الرسالةُ نتيجةُ حدثٍ واقعٍ في النظام — حسابٌ
    /// فُتح، أو دورةٌ قاربت، أو باقةٌ فُعِّلت. لو سُمح بنصٍّ حرٍّ من هذه الشاشة لصارت
    /// أداةَ إرسالٍ على طلبٍ من لا طلبَ له، وسقطَ ما يميّز السجلّ عن صندوق واردٍ عشوائي.
    ///
    /// قراءةُ الرسائل صلاحيةٌ مستقّلة عن قراءة العملاء: النصُّ المحفوظ يحمل رقمَ هاتفٍ
    /// وعنوانَ بوابة، ولا سبب لمن يبيع اشتراكاً أن يقرأ سجلّ مراسلة الجميع.
    /// </summary>
    [ApiController]
    [Route("api/messaging")]
    [Authorize(Policy = "Staff")]
    public class MessagingController : ControllerBase
    {
        private const int MaxPageSize = 200;

        private readonly MessagingService _messaging;

        public MessagingController(MessagingService messaging)
        {
            _messaging = messaging;
        }

        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        [HttpGet]
        [HasPermission("messaging.view")]
        public async Task<IActionResult> GetAll([FromQuery] string kind, [FromQuery] string status,
            [FromQuery] string search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 50;

                var rows = await _messaging.ListAsync(kind, status, search, page, pageSize);
                return Ok(ApiResponse<object>.Ok(rows));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>ماذا يقول الكتالوجُ والبيئةُ الآن — ليعرف الموظّف لماذا لا يظهر جديد.</summary>
        [HttpGet("state")]
        [HasPermission("messaging.view")]
        public async Task<IActionResult> State()
        {
            return Ok(ApiResponse<MessagingStateDto>.Ok(await _messaging.StateAsync()));
        }

        [HttpGet("{id:int}")]
        [HasPermission("messaging.view")]
        public async Task<IActionResult> GetOne(int id)
        {
            var row = await _messaging.DetailAsync(id);
            if (row == null) return NotFound(ApiResponse<string>.Fail("الرسالة غير موجودة"));
            return Ok(ApiResponse<OutboxMessageDto>.Ok(row));
        }

        /// <summary>
        /// «كيف ستبدو الرسالة؟» — لا تحفظ سطراً ولا تُرسل شيئاً. كلمةُ المرور لا تظهر
        /// في العاينة إطلاقاً: لم يعد يعرفها النظام بعد إنشاء الحساب.
        /// </summary>
        [HttpGet("preview")]
        [HasPermission("messaging.view")]
        public async Task<IActionResult> Preview([FromQuery] string kind, [FromQuery] int clientId)
        {
            try
            {
                if (clientId <= 0)
                    return BadRequest(ApiResponse<string>.Fail("اختر مشتركاً للعاينة"));

                var row = await _messaging.PreviewAsync(kind, clientId);
                if (row == null)
                    return NotFound(ApiResponse<string>.Fail("لا اشتراك لهذا المشترك تُركَّب عليه الرسالة"));
                return Ok(ApiResponse<MessagePreviewDto>.Ok(row));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>إقرارُ الموظّف أنه أرسلها من واتساب بيده — لا شيءَ في النظام يعرف التسليم.</summary>
        [HttpPost("{id:int}/mark-sent")]
        [HasPermission("messaging.manage")]
        public async Task<IActionResult> MarkSent(int id, [FromBody] MarkMessageSentDto dto)
        {
            try
            {
                var row = await _messaging.MarkSentAsync(id, UserId, dto?.Note);
                if (row == null) return NotFound(ApiResponse<string>.Fail("الرسالة غير موجودة"));
                return Ok(ApiResponse<OutboxMessageDto>.Ok(row));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>إعادةُ محاولةٍ لمزوّد HTTP. الرابطُ لا يُعاد: هو نفسه كل مرة.</summary>
        [HttpPost("{id:int}/retry")]
        [HasPermission("messaging.manage")]
        public async Task<IActionResult> Retry(int id)
        {
            try
            {
                var row = await _messaging.RetryAsync(id, UserId);
                if (row == null) return NotFound(ApiResponse<string>.Fail("الرسالة غير موجودة"));
                return Ok(ApiResponse<OutboxMessageDto>.Ok(row));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
