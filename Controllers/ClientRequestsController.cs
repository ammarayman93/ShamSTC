using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;

namespace ISPSystem.backend.Controllers
{
    /// <summary>
    /// شاشة الموظف لطلبات بوابة العميل: شراء + تركيب. نقاط مستقلة عن
    /// SalesInvoicesController لأن التحويل يمسك الطلب وفاتورته معاً، ولأن الأكواد
    /// هنا (requests.*) تُمنح للموظف والدعم دون أن يملك أحدهما مبيعات.
    /// </summary>
    [ApiController]
    [Route("api/client-requests")]
    [Authorize(Policy = "Staff")]
    public class ClientRequestsController : ControllerBase
    {
        private const int MaxPageSize = 100;

        private readonly ClientOrderService _orders;
        private readonly InstallationRequestService _installations;
        private readonly SalesInvoiceService _invoices;
        private readonly TaskBoardService _tasks;

        public ClientRequestsController(ClientOrderService orders,
            InstallationRequestService installations, SalesInvoiceService invoices, TaskBoardService tasks)
        {
            _orders = orders;
            _installations = installations;
            _invoices = invoices;
            _tasks = tasks;
        }

        private int? StaffId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var id) ? id : null;
            }
        }

        // ── طلبات الشراء ────────────────────────────────────────────────────────

        [HttpGet("orders")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetOrders([FromQuery] string status,
            [FromQuery] string search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 20;

                var result = await _orders.ListForStaff(status, search, page, pageSize);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("orders/{id:int}")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetOrder(int id)
        {
            try
            {
                var order = await _orders.GetForStaff(id);
                if (order == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<ClientOrderDetailDto>.Ok(order));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("orders/{id:int}/status")]
        [HasPermission("requests.manage")]
        public async Task<IActionResult> SetOrderStatus(int id, [FromBody] UpdateOrderStatusDto dto)
        {
            try
            {
                var order = await _orders.SetStatus(id, dto, StaffId);
                if (order == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<ClientOrderDetailDto>.Ok(order, "تم تحديث حالة الطلب"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// التحويل فاتورةً يمسّ المخزون والصندوق والدفتر العام، فلم يُكتفَ بـ
        /// requests.manage: attribute لكل كود، والخاصرة تُلزِم الجميع (OR داخل
        /// الخاصرة الواحدة، وAND بين الخواصر).
        /// </summary>
        [HttpPost("orders/{id:int}/convert")]
        [HasPermission("requests.manage")]
        [HasPermission("sales.manage")]
        public async Task<IActionResult> ConvertOrder(int id, [FromBody] ConvertOrderDto dto)
        {
            try
            {
                var invoice = await _orders.ConvertToInvoice(id, dto, StaffId, _invoices,
                    await HttpContext.MayOverrideCustodyAsync(StaffId));
                if (invoice == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<SalesInvoiceDetailDto>.Ok(invoice,
                    $"أُنشئت الفاتورة {invoice.InvoiceNumber}"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ── طلبات التركيب ───────────────────────────────────────────────────────

        [HttpGet("installations")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetInstallations([FromQuery] string status,
            [FromQuery] string search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            try
            {
                if (page < 1) page = 1;
                if (pageSize < 1 || pageSize > MaxPageSize) pageSize = 20;

                var result = await _installations.ListForStaff(status, search, page, pageSize);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("installations/{id:int}")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> GetInstallation(int id)
        {
            try
            {
                var req = await _installations.GetForStaff(id);
                if (req == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<InstallationDetailDto>.Ok(req));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// تركيبٌ يسجّله الطاقم عن عميلٍ (مكالمة/زيارة نافذة). البوابة لا تُنشئ منه إلا
        /// باسم صاحب الحساب، فبدون هذا المنفذ يبقى الطلب ورقياً في دفتر الفني.
        /// </summary>
        [HttpPost("installations")]
        [HasPermission("requests.manage")]
        public async Task<IActionResult> CreateInstallation([FromBody] StaffCreateInstallationDto dto)
        {
            try
            {
                var req = await _installations.CreateByStaff(dto?.ClientId ?? 0, dto, StaffId);
                return Ok(ApiResponse<InstallationDetailDto>.Ok(req, "سُجّل طلب التركيب"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>زحمة فنٍّ في يومٍ واحد — تحذيرٌ للمعالج لا منع: قد ينجز أكثر من موقع.</summary>
        [HttpGet("installations/conflicts")]
        [HasPermission("requests.view")]
        public async Task<IActionResult> InstallationConflicts([FromQuery] int techId,
            [FromQuery] DateTime date, [FromQuery] int? exceptId)
        {
            try
            {
                if (techId <= 0) return BadRequest(ApiResponse<string>.Fail("اختر فنّياً أولاً"));
                var data = await _tasks.CheckConflicts(techId, date, exceptId);
                return Ok(ApiResponse<InstallationConflictDto>.Ok(data));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("installations/{id:int}")]
        [HasPermission("requests.manage")]
        public async Task<IActionResult> UpdateInstallation(int id, [FromBody] UpdateInstallationDto dto)
        {
            try
            {
                var req = await _installations.Update(id, dto, StaffId);
                if (req == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<InstallationDetailDto>.Ok(req, "تم تحديث طلب التركيب"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
