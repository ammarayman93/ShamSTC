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
    [Route("api/cash-boxes")]
    [Authorize(Policy = "Staff")]
    public class CashBoxesController : ControllerBase
    {
        private readonly CashBoxService _service;
        private readonly AuditService _audit;

        public CashBoxesController(CashBoxService service, AuditService audit)
        {
            _service = service;
            _audit = audit;
        }

        private int? CurrentUserId
        {
            get
            {
                var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
                return int.TryParse(id, out var n) ? n : null;
            }
        }

        // الحركةُ اليدوية والتحويل هنا مقفولان على من تحملُ يدُهُ الوكالةَ على العُهد:
        // رمزٌ في شاشةِ الأدوارِ لا اسمٌ في عمودِ الدورِ، فالوظيفَةُ لا تُحرّكُ جيبَ غيرِها.
        // والخدمةُ تسألُ الرمزَ نفسَهُ عندَ التنفيذِ، فلا يُفتحَ بابٌ ويُغلقَ درجٌ.
        private Task<bool> MayOverrideCustodyAsync() =>
            HttpContext.MayOverrideCustodyAsync(CurrentUserId);

        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var list = await _service.GetAll();
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var box = await _service.GetById(id);
            if (box == null)
                return NotFound(ApiResponse<string>.Fail("الصندوق غير موجود"));
            return Ok(ApiResponse<object>.Ok(box));
        }

        [HttpGet("{id}/transactions")]
        public async Task<IActionResult> GetTransactions(int id, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var list = await _service.GetTransactions(id, page, pageSize);
            return Ok(ApiResponse<object>.Ok(list));
        }

        /// <summary>
        /// كشف حركات الصندوق التي بلا قيد في دفتر القيد المزدوج، وردمها عند apply=true.
        /// افتراضياً قراءة فقط حتى لا يغيّر أحد الدفتر بطلب عابر.
        /// </summary>
        [HttpPost("reconcile-ledger")]
        [Authorize(Roles = "Admin")]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> ReconcileLedger([FromQuery] bool apply = false, [FromQuery] int take = 2000)
        {
            try
            {
                var result = await _service.ReconcileLedgerAsync(apply, take);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// قراءةُ أرصدةِ الصناديقِ من حركاتِها لا من تراكمِها. افتراضياً قراءةٌ فقط:
        /// تصحيحُ رصيدٍ كتابةٌ في المالِ، فلا يكونُ أثَرَ طلبٍ عابرٍ.
        /// </summary>
        [HttpPost("audit-balances")]
        [Authorize(Roles = "Admin")]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> AuditBalances([FromQuery] bool apply = false)
        {
            try
            {
                var result = await _service.AuditBalancesAsync(apply);
                return Ok(ApiResponse<object>.Ok(result));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> Create([FromBody] CreateCashBoxDto dto)
        {
            if (dto.IsMain && !User.IsInRole("Admin"))
                return StatusCode(403, ApiResponse<string>.Fail("تعيين الصندوق الرئيسي قرارُ إدارة"));
            try
            {
                var box = await _service.Create(dto);
                // إرجاع الكيان نفسه يُسقط الاستجابة في 500 عند وجود رصيد افتتاحي:
                // box.Transactions ← trx.CashBox دورة مرجعية، بينما الصندوق وحركته محفوظان فعلاً.
                return Ok(ApiResponse<object>.Ok(new
                {
                    box.Id,
                    box.Code,
                    box.Name,
                    box.Currency,
                    box.AccountId,
                    box.BranchId,
                    box.CustodianUserId,
                    box.IsMain,
                    box.Balance,
                    box.IsActive,
                    box.Notes,
                    box.CreatedAt
                }, "تم إنشاء الصندوق"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPut("{id}")]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateCashBoxDto dto)
        {
            if (dto.IsMain && !User.IsInRole("Admin"))
                return StatusCode(403, ApiResponse<string>.Fail("تعيين الصندوق الرئيسي قرارُ إدارة"));
            try
            {
                var before = await _service.GetById(id);
                if (before == null)
                    return NotFound(ApiResponse<string>.Fail("الصندوق غير موجود"));

                var box = await _service.Update(id, dto);
                if (box == null)
                    return NotFound(ApiResponse<string>.Fail("الصندوق غير موجود"));

                // وجهّةُ المال تنتقل بهذا الزر: منعيّنُ الرئيسي وحاملُ العهدة صفَّان
                // في السجل لا تعديلهما بلا شاهد.
                if (box.IsMain != before.IsMain || box.CustodianUserId != before.CustodianUserId)
                    await _audit.Log("UpdateCashBoxRoles", "CashBox", id,
                        $"رئيسي: {(before.IsMain ? "نعم" : "لا")} ← {(box.IsMain ? "نعم" : "لا")}" +
                        $" | عهدة: {(before.CustodianUserId?.ToString() ?? "—")} ← {(box.CustodianUserId?.ToString() ?? "—")}");

                return Ok(ApiResponse<object>.Ok(new
                {
                    box.Id,
                    box.Code,
                    box.Name,
                    box.Currency,
                    box.AccountId,
                    box.BranchId,
                    box.CustodianUserId,
                    box.IsMain,
                    box.Balance,
                    box.IsActive,
                    box.Notes,
                    box.CreatedAt
                }, "تم التحديث"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>حركة يدوية وارد/صادر</summary>
        [HttpPost("movement")]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> ManualMovement([FromBody] ManualCashMovementDto dto)
        {
            try
            {
                var trx = await _service.ManualMovement(dto, CurrentUserId,
                    await MayOverrideCustodyAsync());

                // trx.CashBox.Transactions يرجع لنفس الكائن — تسلسل الكيان هنا يُسقط
                // استجابة 500 بعد أن تكون الحركة قد حُفظت فعلياً في الصندوق.
                return Ok(ApiResponse<object>.Ok(new
                {
                    trx.Id,
                    trx.CashBoxId,
                    trx.Direction,
                    trx.Amount,
                    trx.Currency,
                    trx.SourceCurrency,
                    trx.SourceAmount,
                    trx.ExchangeRate,
                    trx.SettlementRate,
                    trx.BaseAmount,
                    trx.ReversesTransactionId,
                    trx.BalanceAfter,
                    trx.AccountId,
                    trx.ReferenceType,
                    trx.Date,
                    trx.Notes
                }, "تمت الحركة"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                // رفضُ العهدةِ 403 ورفضُ المركزِ 403 وسعرٌ بلا سجلٍّ 409: تسويتُها في 400
                // تجعلُ الموظفَ يُعيدُ المحاولةَ على قرارٍ صلاحيٍّ لن ينجحَ بالمحاولةِ.
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>تحويل بين صندوقين</summary>
        [HttpPost("transfer")]
        [HasPermission("cashboxes.manage")]
        public async Task<IActionResult> Transfer([FromBody] CashBoxTransferDto dto)
        {
            try
            {
                await _service.Transfer(dto, CurrentUserId, await MayOverrideCustodyAsync());
                return Ok(ApiResponse<string>.Ok("تم التحويل بنجاح"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return StatusCode(Rejection.StatusOf(ex) ?? 400, ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
