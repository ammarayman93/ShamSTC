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
    [ApiController]
    [Route("api/payments")]
    [Authorize(Policy = "Staff")]
    public class PaymentsController : ControllerBase
    {
        private readonly PaymentService _service;

        public PaymentsController(PaymentService service)
        {
            _service = service;
        }

        private int? UserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        /// <summary>تسجيل دفعة / تحصيل اشتراك → الصندوق المختار (+ فاتورة مرتبطة)</summary>
        [HttpPost]
        [Authorize(Roles = "Admin,Accountant,Employee,Support")]
        [HasPermission("payments.create")]
        public async Task<IActionResult> Pay([FromBody] CreatePaymentDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات الدفع المرسلة غير صالحة"));

            try
            {
                if (dto.ClientId <= 0)
                    return BadRequest(ApiResponse<string>.Fail("يجب تحديد ClientId"));

                var payment = await _service.Pay(
                    dto.ClientId,
                    dto.Amount,
                    dto.CashBoxId,
                    dto.Notes,
                    UserId,
                    dto.InvoiceId,
                    extendSubscription: true,
                    paymentMethod: dto.PaymentMethod,
                    referenceNumber: dto.ReferenceNumber,
                    settlementCurrency: dto.SettlementCurrency,
                    settlementRate: dto.SettlementRate,
                    actorIsSupervisor: await HttpContext.MayOverrideCustodyAsync(UserId));

                return Ok(ApiResponse<object>.Ok(payment, ReceiptMessage(payment)));
            }
            // رفض النطاق 403 لا خطأ إدخال 400: «العميل ليس في مراكزك» قرار صلاحية،
            // واللوحة تعرضه كحجبٍ لا كحقلٍ أحمر. وكذلك عهدَةُ الزميلِ وسعرُ لا سجلَّ له.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// الإيصالُ يقول أين نزل المال: «صندوقُ التفعيلات» كذبٌ على قبضٍ دخل صندوق
        /// الدولار، والدولارُ بلا عددِه لا يطمئنّ إليه المحاسب.
        /// </summary>
        internal static string ReceiptMessage(PaymentReceipt payment)
        {
            var box = string.IsNullOrWhiteSpace(payment.CashBoxName) ? "الصندوق" : payment.CashBoxName;
            var cur = InvoiceCurrency.Normalize(payment.SettlementCurrency);
            var msg = InvoiceCurrency.IsForeign(cur)
                ? $"تم تسجيل الدفعة في {box} — {payment.SettlementAmount:N2} {InvoiceCurrency.Label(cur)}"
                : $"تم تسجيل الدفعة في {box}";

            // المالُ نزلَ والشبكةُ لم تُعلَمْ: الإيصالُ الذي يكتفي بـ«تم» يُغلقُ الشاشةَ
            // على مشتركٍ يدفعُ ولا يتصل. الجملةُ تُقرأُ هنا لا في السجلِّ وحدَهُ.
            if (payment.RadiusWarnings != null && payment.RadiusWarnings.Count > 0)
                msg += " — المالُ قُبِضَ لكنَّ الشبكةَ لم تكتمل: " + string.Join("؛ ", payment.RadiusWarnings);

            return msg;
        }

        /// <summary>سجل التحصيل — لمراكز الطالب فقط؛ الفرع خارج نطاقه 403 لا قائمة فارغة.</summary>
        [HttpGet]
        // «Admin,Accountant» نصّاً، و«payments.view» ممنوحٌ للمحاسبِ وحدَهُ: لا لا لقطةَ
        // للواجهةِ على هذا المسارِ، والتحويلُ يحفظُ اليدَيْنِ ولا يفتحُ ثالثةً.
        [HasPermission("payments.view")]
        public async Task<IActionResult> GetAll([FromQuery] int? branchId = null)
        {
            var payments = await _service.GetAll(branchId);
            return Ok(ApiResponse<object>.Ok(payments));
        }
    }
}
