using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/purchase-invoices")]
    [Authorize(Policy = "Staff")]
    public class PurchaseInvoicesController : ControllerBase
    {
        private readonly PurchaseInvoiceService _service;

        public PurchaseInvoicesController(PurchaseInvoiceService service)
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

        [HttpGet]
        public async Task<IActionResult> GetAll([FromQuery] string search = null, [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20, [FromQuery] int? branchId = null)
        {
            var result = await _service.GetAll(search, page, pageSize, branchId);
            return Ok(ApiResponse<object>.Ok(result));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var inv = await _service.GetById(id);
            if (inv == null)
                return NotFound(ApiResponse<string>.Fail("الفاتورة غير موجودة"));
            return Ok(ApiResponse<object>.Ok(inv));
        }

        [HttpPost]
        // م٦ من #422: كانتِ القائمةُ تسمّي ثلاثَ أيدٍ «Admin,Accountant,Employee»، وهيَ
        // أيدٍ الفاتورةِ لا يدُ السطرِ وحدَهُ: «purchases.manage» على بابِ التعديلِ كانَ
        // أضيقَ منهُا، فاسمٌ مستقلٌّ يُبقي التوسيعَ عندَ الحدِّ الذي رسمَهُ النصُّ.
        [HasPermission("purchases.invoice.create")]
        public async Task<IActionResult> Create([FromBody] CreatePurchaseInvoiceDto dto)
        {
            try
            {
                var inv = await _service.Create(dto, UserId,
                    await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<object>.Ok(inv, "تم حفظ فاتورة المشتريات"));
            }
            // رفض النطاق 403 لا خطأ إدخال: إعادة رفعه تصل بالرسالة العربية وبالكود
            // الصحيح، ولفّها في 400 توحي للموظّف أن يقلّل الكمية لا أن يطلب تفويضاً.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        // الحذفُ يُسقطُ فاتورةَ شراءٍ من الدفترِ، فهو للمحاسبِ وحدهُ وإنْ شارَكَهُ الموظفُ
        // في الإنشاءِ: البابانِ رمزٌ واحدٌ لكلِّ يدٍ كانتْ تقرَعُهُما.
        [HasPermission("purchases.manage")]
        public async Task<IActionResult> Delete(int id, [FromQuery] string reason = null)
        {
            try
            {
                var ok = await _service.Delete(id, UserId, reason);
                if (!ok)
                    return NotFound(ApiResponse<string>.Fail("الفاتورة غير موجودة"));
                return Ok(ApiResponse<string>.Ok("تم الحذف"));
            }
            // رفض النطاق 403 لا خطأ إدخال: إعادة رفعه تصل بالرسالة العربية وبالكود
            // الصحيح، ولفّها في 400 توحي للموظّف أن يقلّل الكمية لا أن يطلب تفويضاً.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
