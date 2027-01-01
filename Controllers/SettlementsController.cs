using System;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// تصفية عُهد المراكز والموظفين إلى الصندوق الرئيسي. حاملُ العهدة يصفّي عهدتَه
    /// بصلاحية cashboxes.settle، ومن تحملُ يدُهُ رمزَ «cashboxes.custody.override» يصفّي
    /// عهدةَ غيرِهِ — لا لأنَّهُ سُمِّيَ محاسباً أو إدارةً في عمودِ الدورِ؛ والتراجعُ كذلكَ
    /// بيدِ الرمزِ لأنَّهُ إغلاقُ مسؤوليةٍ عن نقد. والقراءة محصورةٌ بالنطاق — كشفُ
    /// مركزٍ ماليّتُه، لا ماليةَ من يفتح الصفحة.
    /// </summary>
    [ApiController]
    [Route("api/settlements")]
    [Authorize(Policy = "Staff")]
    public class SettlementsController : ControllerBase
    {
        private readonly SettlementService _service;
        private readonly AuditService _audit;
        private readonly ILogger<SettlementsController> _logger;

        public SettlementsController(SettlementService service, AuditService audit,
            ILogger<SettlementsController> logger)
        {
            _service = service;
            _audit = audit;
            _logger = logger;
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
        /// المشرفُ يصفّي عهدةَ غيره: لا لأنَّ اسمَهُ في العمودِ «Admin» أو «Accountant»، بل
        /// لأنَّ يدَهُ تحملُ رمزَ «cashboxes.custody.override» الذي تسمّيهِ شاشةُ الصلاحياتِ.
        /// أما حاملُ العهدة فيمرّ من بوّابة الصلاحية لا من هنا.
        /// </summary>
        private Task<bool> MayOverrideCustodyAsync() => _service.MayOverrideCustodyAsync(CurrentUserId);

        /// <summary>
        /// رفضُ محاولةٍ برمزِه وأثرِهِ في السجلِّ.
        ///
        /// الرمزُ لا يُختَرعُ هنا: خدمةُ العهدةِ ترفعه معَ جملتِها، فـ«ليسَ مركزَك» 403
        /// و«السندُ معتمدٌ أصلاً» 409 و«المبلغُ لا يطابقُ العدَّ» 400 — والموظفُ الذي
        /// يسمعُ 400 لكلِّها يظنُّ أنَّهُ أخطأَ في الكتابةِ فيعيدُ المحاولةَ ألفاً.
        /// الاستثناءُ غيرُ الموسومِ والغيرُ مكتوبٍ بيدِ الخدمةِ عطلٌ لا قرارٌ: لا يُرمى
        /// نصُّ القاعدةِ أمامَهُ، ويُبلَّغُ بمكانِهِ من السجلِّ.
        /// </summary>
        private async Task<IActionResult> RefusedAsync(string attempt, string entity, int entityId, Exception ex)
        {
            var status = Rejection.StatusOf(ex);
            if (status == null && ex.GetType() != typeof(Exception))
            {
                _logger.LogError(ex, "عطلٌ في {Attempt} على {Entity}#{EntityId}", attempt, entity, entityId);
                await _audit.LogRejection($"{attempt}/Faulted", entity, entityId, ex.Message, "Failed");
                return StatusCode(500, ApiResponse<string>.Fail(
                    $"تعذّرَ {attempt} — السببُ في سجلِّ النظامِ، فلا تُعِدِ المحاولةَ قبلَ مراجعتِهِ."));
            }

            var code = status ?? 400;
            await _audit.LogRejection($"{attempt}/Refused", entity, entityId, ex.Message,
                code == 403 ? "Denied" : "Failed");
            return StatusCode(code, ApiResponse<string>.Fail(ex.Message));
        }

        /// <summary>النطاقُ رفضٌ صلاحيٌّ لا عطلٌ: يُترَكُ للموسِطةِ رمزُ 403، ويُشہَدُ عليهِ هنا.</summary>
        private Task ScopeDeniedAsync(string attempt, Exception ex) =>
            _audit.LogRejection($"{attempt}/Refused", "BranchScope", 0, ex.Message, "Denied");

        [HttpGet]
        [HasPermission("settlements.view")]
        public async Task<IActionResult> GetAll([FromQuery] int? branchId, [FromQuery] int? custodianUserId,
            [FromQuery] string status, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
            [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
        {
            var data = await _service.ListAsync(branchId, custodianUserId, status, from, to, page, pageSize);
            return Ok(ApiResponse<object>.Ok(data));
        }

        /// <summary>ما الذي يُصفّى وإلى أين — يقرأ الصندوقَ لا الطلب.</summary>
        [HttpGet("options")]
        [HasPermission("settlements.view")]
        public async Task<IActionResult> Options()
        {
            var data = await _service.OptionsAsync();
            return Ok(ApiResponse<object>.Ok(data));
        }

        [HttpGet("statement/{branchId}")]
        [HasPermission("settlements.view")]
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
                var s = await _service.SettleAsync(dto, CurrentUserId, await MayOverrideCustodyAsync());
                await _audit.Log("SettleCustody", "BranchSettlement", s.Id,
                    $"تصفية {s.Number}: {s.Amount:N2} من {s.FromCashBoxName} إلى {s.ToCashBoxName}" +
                    (string.IsNullOrWhiteSpace(s.Notes) ? "" : $" — {s.Notes}"));
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تمت التصفية"));
            }
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("SettleCustody", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("SettleCustody", "CashBox", dto?.FromCashBoxId ?? 0, ex);
            }
        }

        [HttpPost("request")]
        [HasPermission("cashboxes.settle", "cashboxes.manage")]
        public async Task<IActionResult> RequestHandover([FromBody] HandoverRequestDto dto)
        {
            try
            {
                var s = await _service.RequestHandoverAsync(dto, CurrentUserId, await MayOverrideCustodyAsync());
                await _audit.Log("RequestHandover", "BranchSettlement", s.Id,
                    $"طلب تفريغ عهدة {s.Number}: {s.FromCashBoxName} — الرصيد الدفتري {s.BalanceBefore:N2}" +
                    (s.Amount > 0m ? $" — المطلوب {s.Amount:N2}" : " — كلُّ الرصيد"));
                return Ok(ApiResponse<SettlementDto>.Ok(s,
                    "تم إرسال طلب تفريغ العهدة — بانتظار مراجعة المحاسب وعدّه واعتماده"));
            }
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("RequestHandover", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("RequestHandover", "CashBox", dto?.CashBoxId ?? 0, ex);
            }
        }

        [HttpPost("{id}/approve")]
        [HasPermission("settlements.manage")]
        public async Task<IActionResult> ApproveHandover(int id, [FromBody] ApproveHandoverDto dto)
        {
            try
            {
                var s = await _service.ApproveHandoverAsync(id, dto, CurrentUserId, await MayOverrideCustodyAsync());
                if (s == null) return NotFound(ApiResponse<string>.Fail("سند التفريغ غير موجود"));
                await _audit.Log("ApproveHandover", "BranchSettlement", s.Id,
                    $"اعتماد استلام عهدة {s.Number}: معدود {s.CountedAmount:N2} من كتابي {s.BalanceBefore:N2}" +
                    (s.BalanceAfter > 0 ? $" — بقي في العهدة {s.BalanceAfter:N2}" : "") +
                    (s.ShortageAmount > 0 ? $" — عجز {s.ShortageAmount:N2} ذمة على الموظف" : "") +
                    (s.SurplusAmount > 0 ? $" — زيادة {s.SurplusAmount:N2}" : ""));
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تم اعتماد استلام العهدة وتفريغ الصندوق"));
            }
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("ApproveHandover", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("ApproveHandover", "BranchSettlement", id, ex);
            }
        }

        [HttpPost("{id}/reject")]
        [HasPermission("settlements.manage")]
        public async Task<IActionResult> RejectHandover(int id, [FromBody] RejectHandoverDto dto)
        {
            try
            {
                var s = await _service.RejectHandoverAsync(id, dto?.Reason, CurrentUserId, CurrentUserName,
                    await MayOverrideCustodyAsync());
                if (s == null) return NotFound(ApiResponse<string>.Fail("سند التفريغ غير موجود"));
                await _audit.Log("RejectHandover", "BranchSettlement", s.Id,
                    $"رفض طلب تفريغ عهدة {s.Number} — {dto?.Reason}");
                return Ok(ApiResponse<SettlementDto>.Ok(s, "تم رفض طلب تفريغ العهدة"));
            }
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("RejectHandover", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("RejectHandover", "BranchSettlement", id, ex);
            }
        }

        [HttpPost("advance")]
        [HasPermission("settlements.manage")]
        public async Task<IActionResult> CustodyAdvance([FromBody] CustodyAdvanceDto dto)
        {
            try
            {
                var r = await _service.RecordCustodyAdvanceAsync(dto, CurrentUserId, await MayOverrideCustodyAsync());
                await _audit.Log("CustodyAdvance", "CashBox", r.CashBoxId,
                    $"سلفة/عهدة إضافية {r.Amount:N2} {r.Currency} — الرصيد بعدها {r.BalanceAfter:N2} — {dto?.Notes}");
                return Ok(ApiResponse<CustodyAdvanceResultDto>.Ok(r, "سُجّلت السلفة/العهدة الإضافية حركةً واردةً مقابل ذمة الموظف"));
            }
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("CustodyAdvance", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("CustodyAdvance", "CashBox", dto?.CashBoxId ?? 0, ex);
            }
        }

        [HttpPost("{id}/undo")]
        [HasPermission("settlements.manage")]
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
            catch (BranchScopeException ex)
            {
                await ScopeDeniedAsync("UndoSettlement", ex);
                throw;
            }
            catch (Exception ex)
            {
                return await RefusedAsync("UndoSettlement", "BranchSettlement", id, ex);
            }
        }
    }
}
