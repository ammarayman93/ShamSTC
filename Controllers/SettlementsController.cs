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
    /// <summary>
    /// تصفية عُهد المراكز والموظفين إلى الصندوق الرئيسي. حاملُ العهدة يصفّي عهدتَه
    /// بصلاحية cashboxes.settle، والمشرف (إدارةٌ ومحاسبة) يصفّي عهدةَ غيره؛ والتراجع
    /// للمشرف وحده لأنها إغلاقُ مسؤوليةٍ عن نقد. والقراءة محصورةٌ بالنطاق — كشفُ
    /// مركزٍ ماليّتُه، لا ماليةَ من يفتح الصفحة.
    /// </summary>
    [ApiController]
    [Route("api/settlements")]
    [Authorize(Policy = "Staff")]
    public class SettlementsController : ControllerBase
    {
        private readonly SettlementService _service;
        private readonly AuditService _audit;

        public SettlementsController(SettlementService service, AuditService audit)
        {
            _service = service;
            _audit = audit;
        }

        private int? CurrentUserId
        {
            get
            {
                var v = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(v, out var n) ? n : null;
            }
        }

        private string CurrentUserName => User.FindFirstValue(ClaimTypes.Name);

        /// <summary>
        /// المشرفُ يصفّي عهدةَ غيره: إدارةً ومحاسبةً، وهو من يملك التراجع أصلاً.
        /// أما حاملُ العهدة فيمرّ من بوّابة الصلاحية لا من هنا.
        /// </summary>
        private bool IsSupervisor => User.IsInRole("Admin") || User.IsInRole("Accountant");

        [HttpGet]
        public async Task<IActionResult> GetAll([FromQuery] int? branchId, [FromQuery] int? custodianUserId,
            [FromQuery] string status, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            var data = await _service.ListAsync(branchId, custodianUserId, status, from, to, page, pageSize);
            return Ok(ApiResponse<object>.Ok(data));
        }

        /// <summary>ما الذي يُصفّى وإلى أين — يقرأ الصندوقَ لا الطلب.</summary>
        [HttpGet("options")]
        public async Task<IActionResult> Options()
        {
            var data = await _service.OptionsAsync();
            return Ok(ApiResponse<object>.Ok(data));
        }

        [HttpGet("statement/{branchId}")]
        public async Task<IActionResult> Statement(int branchId, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            var data = await _service.StatementAsync(branchId, from, to);
            return Ok(ApiResponse<object>.Ok(data));
        }

        [HttpPost]
        [HasPermission("cashboxes.settle", "cashboxes.manage")]
        public async Task<IActionResult> Settle([FromBody] SettleDto dto)
        {
            try
            {
                var s = await _service.SettleAsync(dto, CurrentUserId, IsSupervisor);
                await _audit.Log("SettleCustody", "BranchSettlement", s.Id,
                    $"تصفية {s.Number}: {s.Amount:N2} من {s.FromCashBoxName} إلى {s.ToCashBoxName}" +
                    (string.IsNullOrWhiteSpace(s.Notes) ? "" : $" — {s.Notes}"));
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تمت التصفية"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("request")]
        [HasPermission("cashboxes.settle", "cashboxes.manage")]
        public async Task<IActionResult> RequestHandover([FromBody] HandoverRequestDto dto)
        {
            try
            {
                var s = await _service.RequestHandoverAsync(dto, CurrentUserId, IsSupervisor);
                await _audit.Log("RequestHandover", "BranchSettlement", s.Id,
                    $"طلب تفريغ عهدة {s.Number}: {s.FromCashBoxName} — الرصيد الدفتري {s.BalanceBefore:N2}");
                return Ok(ApiResponse<SettlementDto>.Ok(s,
                    "تم إرسال طلب تفريغ العهدة — بانتظار مراجعة المحاسب وعدّه واعتماده"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/approve")]
        [Authorize(Roles = "Admin,Accountant")]
        public async Task<IActionResult> ApproveHandover(int id, [FromBody] ApproveHandoverDto dto)
        {
            try
            {
                var s = await _service.ApproveHandoverAsync(id, dto, CurrentUserId, IsSupervisor);
                if (s == null) return NotFound(ApiResponse<string>.Fail("سند التفريغ غير موجود"));
                await _audit.Log("ApproveHandover", "BranchSettlement", s.Id,
                    $"اعتماد استلام عهدة {s.Number}: معدود {s.CountedAmount:N2} من كتابي {s.BalanceBefore:N2}" +
                    (s.ShortageAmount > 0 ? $" — عجز {s.ShortageAmount:N2} ذمة على الموظف" : "") +
                    (s.SurplusAmount > 0 ? $" — زيادة {s.SurplusAmount:N2}" : ""));
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تم اعتماد استلام العهدة وتفريغ الصندوق"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/reject")]
        [Authorize(Roles = "Admin,Accountant")]
        public async Task<IActionResult> RejectHandover(int id, [FromBody] RejectHandoverDto dto)
        {
            try
            {
                var s = await _service.RejectHandoverAsync(id, dto?.Reason, CurrentUserId, CurrentUserName, IsSupervisor);
                if (s == null) return NotFound(ApiResponse<string>.Fail("سند التفريغ غير موجود"));
                await _audit.Log("RejectHandover", "BranchSettlement", s.Id,
                    $"رفض طلب تفريغ عهدة {s.Number} — {dto?.Reason}");
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تم رفض طلب تفريغ العهدة"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("advance")]
        [Authorize(Roles = "Admin,Accountant")]
        public async Task<IActionResult> CustodyAdvance([FromBody] CustodyAdvanceDto dto)
        {
            try
            {
                var r = await _service.RecordCustodyAdvanceAsync(dto, CurrentUserId, IsSupervisor);
                await _audit.Log("CustodyAdvance", "CashBox", r.CashBoxId,
                    $"سلفة/عهدة إضافية {r.Amount:N2} {r.Currency} — الرصيد بعدها {r.BalanceAfter:N2} — {dto?.Notes}");
                return Ok(ApiResponse<CustodyAdvanceResultDto>.Ok(r, "سُجّلت السلفة/العهدة الإضافية حركةً واردةً مقابل ذمة الموظف"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("{id}/undo")]
        [Authorize(Roles = "Admin,Accountant")]
        public async Task<IActionResult> Undo(int id, [FromBody] UndoSettlementDto dto)
        {
            try
            {
                var s = await _service.UndoAsync(id, dto?.Reason, CurrentUserId, CurrentUserName);
                if (s == null) return NotFound(ApiResponse<string>.Fail("التصفية غير موجودة"));
                await _audit.Log("UndoSettlement", "BranchSettlement", s.Id,
                    $"تراجع عن {s.Number} ({s.Amount:N2}) — {dto?.Reason}");
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تم التراجع عن التصفية"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
