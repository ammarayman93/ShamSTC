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
    [Route("api/sales")]
    [Authorize(Policy = "Staff")]
    public class SalesController : ControllerBase
    {
        private readonly SaleService _service;

        public SalesController(SaleService service)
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
        // كانَ البابُ مفتوحاً لكلِّ توكنِ موظفٍ، وقائمةُ «المبيعاتِ» في الشاشةِ تُسمّي
        // هذينِ الرمزينِ تماماً: من لا يرى الصفحةَ لا يسألُ دفترَها.
        [HasPermission("sales.view", "sales.manage")]
        public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            var result = await _service.GetAll(page, pageSize);
            return Ok(ApiResponse<object>.Ok(result));
        }

        [HttpPost("sell")]
        // البيعُ من النافذةِ أوسعُ من قراءةِ الدفترِ وأضيقُ من إدارتِهِ: كانَ نصُّهُ
        // «Admin,Accountant,SalesPerson,Employee» يسمّي موظفَ المبيعاتِ حيثُ لا تسمّيه
        // فاتورةُ المبيعاتِ، فاسمٌ مستقلٌّ ينقلُ اليدَ الأربعَ كما هي إلى الرموزِ.
        [HasPermission("sales.create")]
        public async Task<IActionResult> Sell([FromBody] CreateSaleDto dto)
        {
            if (dto == null)
                return BadRequest(ApiResponse<string>.Fail("بيانات طلب البيع غير صالحة"));

            try
            {
                var sale = await _service.Sell(dto, UserId);
                return Ok(ApiResponse<object>.Ok(sale, "تم تسجيل عملية البيع بنجاح"));
            }
            // رفضُ النطاق قرارُ صلاحية لا خطأ إدخال: 400 تقرأها النافذة «أكمل بياناتي».
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}