using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    [ApiController]
    [Route("api/resellers")]
    // م٨ من #422: ثمانيةُ أبوابٍ تحتَ حاجزٍ واحدٍ نصُّهُ يسمّي المحاسبَ مع الإدارةِ.
    // الرمزُ واحدٌ لا قراءةٌ وكتابةٌ: تقسيمُهُ كانَ يمنحُ الشاشةَ خانةً لا تُغيّرُ
    // سلوكًا، والمنحُ في قالبِ المحاسبِ إقرارٌ بما كانَ لا بابٌ فُتِحَ لهُ جديدًا.
    [Authorize(Policy = "Staff")]
    [HasPermission("resellers.manage")]
    public class ResellersController : ControllerBase
    {
        private readonly ResellerService _service;

        public ResellersController(ResellerService service)
        {
            _service = service;
        }

        private int? CurrentUserId
        {
            get
            {
                var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(id, out var n) ? n : (int?)null;
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetAll([FromQuery] string search)
        {
            var list = await _service.GetAll(search);
            return Ok(ApiResponse<object>.Ok(list.Select(ResellerResponse.From)));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var reseller = await _service.GetById(id);
            if (reseller == null)
                return NotFound(ApiResponse<string>.Fail("الموزع غير موجود"));
            return Ok(ApiResponse<object>.Ok(ResellerResponse.From(reseller)));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] ResellerRequest req)
        {
            try
            {
                var reseller = await _service.Create(req.Name, req.CompanyName, req.Phone,
                    req.Email, req.CommissionPercent, req.Notes);
                return Ok(ApiResponse<object>.Ok(ResellerResponse.From(reseller), "تم إنشاء الموزع"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> Update(int id, [FromBody] ResellerRequest req)
        {
            try
            {
                var reseller = await _service.Update(id, req.Name, req.CompanyName,
                    req.Phone, req.Email, req.CommissionPercent, req.IsActive,
                    req.Notes, req.UserId);
                if (reseller == null)
                    return NotFound(ApiResponse<string>.Fail("الموزع غير موجود"));
                return Ok(ApiResponse<object>.Ok(ResellerResponse.From(reseller), "تم تحديث بيانات الموزع"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var ok = await _service.Delete(id);
                return ok ? Ok(ApiResponse<object>.Ok(null, "تم حذف الموزع"))
                          : NotFound(ApiResponse<string>.Fail("الموزع غير موجود"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>شحن رصيد المحفظة</summary>
        [HttpPost("{id}/topup")]
        public async Task<IActionResult> TopUp(int id, [FromBody] WalletMovementRequest req)
        {
            try
            {
                var trx = await _service.TopUp(id, req.Amount, req.Notes, CurrentUserId);
                return Ok(ApiResponse<object>.Ok(WalletTrxResponse.From(trx), "تم شحن المحفظة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>خصم من رصيد المحفظة</summary>
        [HttpPost("{id}/deduct")]
        public async Task<IActionResult> Deduct(int id, [FromBody] WalletMovementRequest req)
        {
            try
            {
                var trx = await _service.Deduct(id, req.Amount, req.Notes, CurrentUserId);
                return Ok(ApiResponse<object>.Ok(WalletTrxResponse.From(trx), "تم الخصم من المحفظة"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("{id}/wallet")]
        public async Task<IActionResult> GetWallet(int id, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var list = await _service.GetWallet(id, page, pageSize);
            return Ok(ApiResponse<object>.Ok(list.Select(WalletTrxResponse.From)));
        }
    }

    public class ResellerRequest
    {
        public string Name { get; set; }
        public string CompanyName { get; set; }
        public string Phone { get; set; }
        public string Email { get; set; }
        public decimal CommissionPercent { get; set; }
        public bool IsActive { get; set; } = true;
        public int? UserId { get; set; }
        public string Notes { get; set; }
    }

    public class WalletMovementRequest
    {
        public decimal Amount { get; set; }
        public string Notes { get; set; }
    }

    public static class ResellerResponse
    {
        public static object From(Models.Reseller r) => new
        {
            id = r.Id,
            name = r.Name,
            companyName = r.CompanyName,
            phone = r.Phone,
            email = r.Email,
            userId = r.UserId,
            commissionPercent = r.CommissionPercent,
            balance = r.Balance,
            isActive = r.IsActive,
            notes = r.Notes,
            createdAt = r.CreatedAt
        };
    }

    public static class WalletTrxResponse
    {
        public static object From(Models.WalletTransaction w) => new
        {
            id = w.Id,
            resellerId = w.ResellerId,
            type = w.Type,
            direction = w.Direction,
            amount = w.Amount,
            balanceAfter = w.BalanceAfter,
            referenceType = w.ReferenceType,
            referenceId = w.ReferenceId,
            notes = w.Notes,
            createdBy = w.CreatedBy,
            createdAt = w.CreatedAt
        };
    }
}
