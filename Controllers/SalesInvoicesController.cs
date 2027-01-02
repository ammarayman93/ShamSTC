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
    [Route("api/sales-invoices")]
    [Authorize(Policy = "Staff")]
    public class SalesInvoicesController : ControllerBase
    {
        private readonly SalesInvoiceService _service;

        public SalesInvoicesController(SalesInvoiceService service)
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
        // م٦ من #422: فاتورةُ المبيعاتِ كانَ نصُّها «Admin,Accountant,Employee» يسمّي
        // النافذةَ، و«sales.manage» على بابِ ما بعدَها لا يسمّيهما معًا بالوساعةِ نفسِها؛
        // اسمٌ لكلِّ بابٍ هو ما يُبقي اليدَ اليومَ يدَ بالأمسِ.
        [HasPermission("sales.invoice.create")]
        public async Task<IActionResult> Create([FromBody] CreateSalesInvoiceDto dto)
        {
            try
            {
                var inv = await _service.Create(dto, UserId,
                    await HttpContext.MayOverrideCustodyAsync(UserId));
                return Ok(ApiResponse<object>.Ok(inv, "تم حفظ فاتورة المبيعات"));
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
        [HasPermission("sales.manage")]
        // السببُ يسافرُ في السؤالِ لا في الجسمِ: البابُ لا يمحُو ما خلَّفتْهُ الفاتورةُ في
        // الدفترِ إلا بيدٍ سمَّتْ سببَها، والخدمةُ تفرِّقُ بينَ مسودَةٍ بلا أثرٍ ونقضٍ ذو شاهدٍ.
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
                // والنقضُ الذي يرفضُهُ جيبُ العهدةِ 403 لا 400: إعادةُ الإرسالِ لن تفتحَ
                // عهدَةَ زميلٍ، والمالُ بقيَ حيثُ كانَ بلا أثرٍ جزئيٍّ.
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
