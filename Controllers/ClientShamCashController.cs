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
    /// سداد شام كاش من بوابة العميل. لا معرّف عميل في المسار ولا في الجسم: المالُ
    /// يُنسب إلى صاحب التوكن وحده، وإلا صار «clientId» في الرابط وسيلةً ليُحمّل أ
    /// دينَه على ب. المبلغُ لا يُؤخذ من العميل أيضاً — تُحسبه الخدمة من باقته أو
    /// طلبه وترفض ما خالفه، فالسطرُ هنا وعدٌ ينتظر موظّفاً يرى الإيصال.
    /// </summary>
    [ApiController]
    [Route("api/client-portal/shamcash")]
    [Authorize]
    public class ClientShamCashController : ControllerBase
    {
        private readonly ShamCashPaymentService _shamCash;

        public ClientShamCashController(ShamCashPaymentService shamCash)
        {
            _shamCash = shamCash;
        }

        private int? ClientAccountId
        {
            get
            {
                if (!string.Equals(User.FindFirstValue("Type"), "client", StringComparison.OrdinalIgnoreCase))
                    return null;
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        /// <summary>كم يساوي هذا الهدف اليوم، بالليرة وبعملة المحفظة المختارة.</summary>
        [HttpGet("quote")]
        public async Task<IActionResult> Quote([FromQuery] string targetType,
            [FromQuery] int? targetId, [FromQuery] int? planId, [FromQuery] string currency)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var quote = await _shamCash.QuoteAsync(clientId.Value, targetType, targetId, planId, currency);
                return Ok(ApiResponse<ShamCashQuoteDto>.Ok(quote));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet]
        public async Task<IActionResult> MyPayments()
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var rows = await _shamCash.ListForClientAsync(clientId.Value);
            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> MyPayment(int id)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var row = await _shamCash.DetailForClientAsync(id, clientId.Value);
            // 404 لا 403: وجودُ سدادٍ لغيرك ليس معلومةً تُمنح لصاحب المعرّف.
            if (row == null) return NotFound(ApiResponse<string>.Fail("طلب السداد غير موجود"));

            return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row));
        }

        /// <summary>إقرارٌ بالدفع لا دفعةٌ تنفيذية: السطر يُعلَّق حتى يؤكد موظّفٌ الإيصال.</summary>
        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateShamCashPaymentDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var row = await _shamCash.CreateByClientAsync(clientId.Value, dto);
                return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row,
                    $"أُرسل طلب السداد {row.Number} — يُفعَّل بعد أن تتحقّق الإدارة من الإيصال"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id:int}/cancel")]
        public async Task<IActionResult> Cancel(int id, [FromBody] CancelShamCashPaymentDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var row = await _shamCash.CancelByClientAsync(id, clientId.Value, dto?.Reason);
                if (row == null) return NotFound(ApiResponse<string>.Fail("طلب السداد غير موجود"));

                return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row, "تم إلغاء طلب السداد"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
