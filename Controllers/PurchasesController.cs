using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.Services;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/purchases")]
    [Authorize(Policy = "Staff")]
    public class PurchasesController : ControllerBase
    {
        private readonly PurchaseService _service;

        public PurchasesController(PurchaseService service)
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
        // كانَ البابُ مفتوحاً لكلِّ توكنِ موظفٍ، وقائمةُ «المشترياتِ» في الشاشةِ تُسمّي
        // هذينِ الرمزينِ تماماً: من لا يري الصفحةَ لا يسألُ دفترَها.
        [HasPermission("purchases.view", "purchases.manage")]
        public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            if (page <= 0) page = 1;
            if (pageSize <= 0) pageSize = 20;

            var result = await _service.GetAll(page, pageSize);
            return Ok(ApiResponse<object>.Ok(result));
        }

        [HttpPost]
        // الشراءُ من النافذةِ غيرُ إدارةِ دفترِ المشترياتِ: قائمةُ هذا البابِ كانتْ
        // «Admin,Accountant,Employee» وقائمةُ البابِ التاليِ «Admin,Accountant»، فلو
        // قرأَ البابانِ اسمًا واحدًا لانفتحَ الدفترُ ليدٍ لم تسمِّها قائمةُهُ.
        [HasPermission("purchases.create")]
        public async Task<IActionResult> Create([FromBody] CreatePurchaseDto dto)
        {
            try
            {
                var purchase = await _service.Create(dto, UserId);
                return Ok(ApiResponse<object>.Ok(purchase, "تم تسجيل عملية الشراء بنجاح"));
            }
            // رفٌّ خارج مراكز الموظّف: 403 لا 400 — لا شيء كُتب ولا بضاعة دخلت.
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("purchases.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var result = await _service.Delete(id, UserId);
                if (!result)
                    return NotFound(ApiResponse<string>.Fail("عملية الشراء غير موجودة"));

                return Ok(ApiResponse<string>.Ok("تم حذف عملية الشراء وتعديل المخزون بنجاح"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
