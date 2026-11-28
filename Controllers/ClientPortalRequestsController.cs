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
    /// طلبات الشراء وطلبات التركيب في بوابة العميل. كل نقطة تشتق صاحب الطلب من
    /// التوكن وحده: لا معرّف عميل في المسار ولا في الجسم، وإلا اطّلع أ على طلبات ب.
    /// الأسعار تُقرأ من المادة داخل الخدمة، ولا يصل سعر التكلفة أصلاً للإسقاط.
    /// </summary>
    [ApiController]
    [Route("api/client-portal")]
    [Authorize]
    public class ClientPortalRequestsController : ControllerBase
    {
        private readonly ClientOrderService _orders;
        private readonly InstallationRequestService _installations;

        public ClientPortalRequestsController(ClientOrderService orders,
            InstallationRequestService installations)
        {
            _orders = orders;
            _installations = installations;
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

        // ── طلبات الشراء ────────────────────────────────────────────────────────

        [HttpGet("orders")]
        public async Task<IActionResult> MyOrders()
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var rows = await _orders.ListForClient(clientId.Value);
            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpPost("orders")]
        public async Task<IActionResult> CreateOrder([FromBody] CreateClientOrderDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var order = await _orders.Create(clientId.Value, dto);
                return Ok(ApiResponse<ClientOrderDetailDto>.Ok(WithoutStock(order),
                    $"أُرسل الطلب {order.OrderNumber} — ستتابعه من هنا"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("orders/{id:int}")]
        public async Task<IActionResult> MyOrder(int id)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var order = await _orders.GetForClient(id, clientId.Value);
            // 404 لا 403: وجود طلب لغيرك ليس معلومة تُمنح لصاحب المعرّف.
            if (order == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

            return Ok(ApiResponse<ClientOrderDetailDto>.Ok(WithoutStock(order)));
        }

        [HttpPost("orders/{id:int}/cancel")]
        public async Task<IActionResult> CancelOrder(int id, [FromBody] CancelClientOrderDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var order = await _orders.CancelByClient(id, clientId.Value, dto?.Reason);
                if (order == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<ClientOrderDetailDto>.Ok(WithoutStock(order), "تم إلغاء الطلب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        // ── طلبات التركيب ───────────────────────────────────────────────────────

        [HttpGet("installations")]
        public async Task<IActionResult> MyInstallations()
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var rows = await _installations.ListForClient(clientId.Value);
            return Ok(ApiResponse<object>.Ok(rows));
        }

        [HttpPost("installations")]
        public async Task<IActionResult> CreateInstallation([FromBody] CreateInstallationDto dto)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var req = await _installations.Create(clientId.Value, dto);
                return Ok(ApiResponse<InstallationDetailDto>.Ok(req,
                    $"أُرسل طلب التركيب {req.RequestNumber} — ستتابع موعده من هنا"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("installations/{id:int}")]
        public async Task<IActionResult> MyInstallation(int id)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            var req = await _installations.GetForClient(id, clientId.Value);
            if (req == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

            return Ok(ApiResponse<InstallationDetailDto>.Ok(req));
        }

        [HttpPost("installations/{id:int}/cancel")]
        public async Task<IActionResult> CancelInstallation(int id)
        {
            var clientId = ClientAccountId;
            if (!clientId.HasValue) return Forbid();

            try
            {
                var req = await _installations.CancelByClient(id, clientId.Value);
                if (req == null) return NotFound(ApiResponse<string>.Fail("الطلب غير موجود"));

                return Ok(ApiResponse<InstallationDetailDto>.Ok(req, "تم إلغاء طلب التركيب"));
            }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// المتوفر في المخزون رقم تشغيلي داخلي، ولا شأن للعميل به: «متوفر/غير متوفر»
        /// يكفيه، وقد حصل عليها أصلاً في الكتالوج كعلامة فقط.
        /// </summary>
        private static ClientOrderDetailDto WithoutStock(ClientOrderDetailDto order)
        {
            if (order?.Items != null)
            {
                foreach (var line in order.Items) line.Available = null;
            }
            return order;
        }
    }
}
