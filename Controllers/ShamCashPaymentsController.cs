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
    /// شاشة الموظّف لوعود شام كاش. القبولُ هنا هو زرُّ القبض: يكتب الفاتورة أو التجديد
    /// ويُقيِّم المحفظة في الدفتر، فلزمَ من يراه صلاحيتَين — معالجةُ طلبات العملاء
    /// وحرّكَةُ المال — لا واحدة. الرفضُ والتراجعُ لا يمسّان مالاً فيكفيهما طلبُ العملاء.
    /// </summary>
    [ApiController]
    [Route("api/shamcash-payments")]
    [Authorize(Policy = "Staff")]
    public class ShamCashPaymentsController : ControllerBase
    {
        private const int MaxPageSize = 100;

        private readonly ShamCashPaymentService _shamCash;

        public ShamCashPaymentsController(ShamCashPaymentService shamCash)
        {
            _shamCash = shamCash;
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
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetAll([FromQuery] string status,
            [FromQuery] string search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 20;

                var result = await _shamCash.ListForStaffAsync(status, search, page, pageSize);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("{id:int}")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetOne(int id)
        {
            try
            {
                var row = await _shamCash.DetailForStaffAsync(id);
                if (row == null) return NotFound(ApiResponse<string>.Fail("طلب السداد غير موجود"));
                return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// تأكيدُ رؤية الإيصال في التطبيق. لا يُقبل الطلبُ بلا رقمٍ مطابق ولا مبلغٍ
        /// ناقص: السطرُ وحده لا يُفعِّل خدمة، والوفاءُ بوعدٍ تغيّر مستحقّه فرقٌ في الدفتر.
        /// </summary>
        [HttpPost("{id:int}/confirm")]
        [HasPermission("requests.manage")]
        [HasPermission("payments.create", "sales.manage")]
        public async Task<IActionResult> Confirm(int id, [FromBody] HandleShamCashPaymentDto dto)
        {
            try
            {
                var row = await _shamCash.ConfirmAsync(id, dto, UserId);
                if (row == null) return NotFound(ApiResponse<string>.Fail("طلب السداد غير موجود"));

                return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row,
                    $"أُكِّد السداد {row.Number} — {(string.IsNullOrWhiteSpace(row.InvoiceNumber) ? "جُدِّدت الخدمة" : $"الفاتورة {row.InvoiceNumber}")}"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id:int}/reject")]
        [HasPermission("requests.manage")]
        public async Task<IActionResult> Reject(int id, [FromBody] HandleShamCashPaymentDto dto)
        {
            try
            {
                var row = await _shamCash.RejectAsync(id, dto, UserId);
                if (row == null) return NotFound(ApiResponse<string>.Fail("طلب السداد غير موجود"));

                return Ok(ApiResponse<ShamCashPaymentDetailDto>.Ok(row, "رُفض طلب السداد وظهر سببه للمشترك"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
