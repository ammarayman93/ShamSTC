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
    [Route("api/quotations")]
    [Authorize(Policy = "Staff")]
    public class QuotationsController : ControllerBase
    {
        private readonly QuotationService _service;
        private readonly SalesInvoiceService _invoices;

        public QuotationsController(QuotationService service, SalesInvoiceService invoices)
        {
            _service = service;
            _invoices = invoices;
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
        [HasPermission("quotations.view")]
        public async Task<IActionResult> GetAll(
            [FromQuery] string status = null,
            [FromQuery] string search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            [FromQuery] int? branchId = null)
        {
            var result = await _service.List(status, search, page, Math.Min(pageSize, 100), branchId);
            return Ok(ApiResponse<object>.Ok(result));
        }

        [HttpGet("{id}")]
        [HasPermission("quotations.view")]
        public async Task<IActionResult> GetById(int id)
        {
            var item = await _service.Get(id);
            if (item == null)
                return NotFound(ApiResponse<string>.Fail("عرض السعر غير موجود"));
            return Ok(ApiResponse<object>.Ok(item));
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Accountant,Employee")]
        [HasPermission("quotations.manage")]
        public async Task<IActionResult> Create([FromBody] CreateQuotationDto dto)
        {
            try
            {
                var item = await _service.Create(dto, UserId);
                return Ok(ApiResponse<object>.Ok(item, "تم حفظ عرض السعر"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}/status")]
        [Authorize(Roles = "Admin,Accountant,Employee")]
        [HasPermission("quotations.manage")]
        public async Task<IActionResult> SetStatus(int id, [FromBody] UpdateQuotationStatusDto dto)
        {
            try
            {
                var item = await _service.SetStatus(id, dto);
                if (item == null)
                    return NotFound(ApiResponse<string>.Fail("عرض السعر غير موجود"));
                return Ok(ApiResponse<object>.Ok(item, "تم تحديث الحالة"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/convert")]
        [Authorize(Roles = "Admin,Accountant,Employee")]
        [HasPermission("quotations.manage")]
        public async Task<IActionResult> Convert(int id, [FromBody] ConvertQuotationDto dto)
        {
            try
            {
                var invoice = await _service.ConvertToInvoice(id, dto, UserId, _invoices,
                    User.IsInRole("Admin") || User.IsInRole("Accountant"));
                if (invoice == null)
                    return NotFound(ApiResponse<string>.Fail("عرض السعر غير موجود"));
                return Ok(ApiResponse<object>.Ok(invoice, $"أُنشئت فاتورة البيع {invoice.InvoiceNumber}"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Admin,Accountant")]
        [HasPermission("quotations.manage")]
        public async Task<IActionResult> Delete(int id)
        {
            try
            {
                var ok = await _service.Delete(id);
                if (!ok)
                    return NotFound(ApiResponse<string>.Fail("عرض السعر غير موجود"));
                return Ok(ApiResponse<string>.Ok(null, "تم حذف عرض السعر"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
