using System;
using System.IO;
using System.Security.Claims;
using System.Threading.Tasks;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// منفذُ المطابقةِ التاريخيةِ: قراءةُ الفروقاتِ، وسؤالُ «من أينَ جاءَ هذا الرفُّ؟» لسطرٍ
    /// واحدٍ، ثمَّ إغلاقُ السطرِ بيدٍ تسمّي ورقَتَها. لا منفذَ هنا يقولُ «اعتمدِ الكلَّ»:
    /// التسويةُ قرارٌ على رفٍّ بعينِهِ، ومن أرادَ إغلاقَ مئتي سطرٍ فلينوَّ مئتي مرةٍ.
    /// </summary>
    [ApiController]
    [Route("api/stock/settlement")]
    [Authorize(Policy = "Staff")]
    public class StockSettlementController : ControllerBase
    {
        /// <summary>ورقةُ عدٍّ بمئةِ مادةٍ بضعةُ كيلوبايتاتٍ؛ ما كَبُرَ عن خمسةِ ميغابايتٍ
        /// فليسَ ورقةَ جردٍ بل إساءةُ استخدامٍ تُرفَضُ قبلَ أن تُقرَأَ كلَّها في الذاكرةِ.</summary>
        private const long MaxSheetBytes = 5L * 1024 * 1024;

        private readonly StockSettlementService _settlement;
        private readonly StockCountService _counts;
        private readonly AuditService _audit;

        public StockSettlementController(StockSettlementService settlement, StockCountService counts,
            AuditService audit)
        {
            _settlement = settlement;
            _counts = counts;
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

        /// <summary>الفروقاتُ مادةً بمادةٍ ورفًّا برفٍّ، لا تُصلِحُ شيئاً ولا تُعتمِدُ شيئاً.</summary>
        [HttpGet("differences")]
        [HasPermission("stock.view")]
        public async Task<IActionResult> GetDifferences([FromQuery] DateTime? asOf = null)
        {
            var board = await _settlement.GetDifferencesAsync(asOf);
            return Ok(ApiResponse<StockSettlementDto>.Ok(board, "قراءةٌ لا تكتبُ"));
        }

        /// <summary>سؤالُ التكليفِ لسطرٍ واحدٍ: رصيدُ مساءِ العدِّ، ثمَّ ما بعدَهُ يومًا بيومٍ.</summary>
        [HttpGet("trail")]
        [HasPermission("stock.view")]
        public async Task<IActionResult> GetTrail([FromQuery] int productId, [FromQuery] int warehouseId,
            [FromQuery] DateTime asOf, [FromQuery] DateTime? to = null)
        {
            if (productId <= 0 || warehouseId <= 0)
                return BadRequest(ApiResponse<string>.Fail("لم تُحدَّدِ المادةُ والمستودعُ"));

            var trail = await _counts.GetBalanceTrailAsync(productId, warehouseId, asOf, to);
            return Ok(ApiResponse<StockBalanceTrailDto>.Ok(trail));
        }

        /// <summary>رفٌّ بثمنٍ لم يُسألْ عنهُ أحدٌ: قائمةُ العملِ المتبقّيةِ لا عيبٌ في الميزانِ.</summary>
        [HttpGet("cost-gaps")]
        [HasPermission("stock.view")]
        public async Task<IActionResult> GetCostGaps()
        {
            var gaps = await _counts.GetCostGapsAsync();
            return Ok(ApiResponse<System.Collections.Generic.List<StockCostGapDto>>.Ok(gaps));
        }

        /// <summary>
        /// إغلاقُ سطرٍ واحدٍ بحركةٍ موثَّقةٍ. السببُ مطلوبٌ قبلَ أيِّ قراءةٍ للقاعدةِ:
        /// فروقةٌ تُغلَقُ بلا ورقةٍ تسمّيها تسوِّي السؤالَ لا الرقمَ.
        /// </summary>
        [HttpPost("settle")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> Settle([FromBody] StockSettleRequestDto dto)
        {
            try
            {
                var done = await _settlement.SettleAsync(dto, CurrentUserId);
                return Ok(ApiResponse<StockSettleResultDto>.Ok(done, done.Message));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>ورقةُ الأساسِ التاريخيَّةِ: قراءةٌ تُجرَّدُ ولا تكتبُ — النسبةُ قرارٌ لاحقٌ.</summary>
        [HttpGet("baseline/draft")]
        [HasPermission("stock.view")]
        public async Task<IActionResult> DraftBaseline([FromQuery] DateTime countDate,
            [FromQuery] string sourceReference)
        {
            if (countDate == default)
                return BadRequest(ApiResponse<string>.Fail("لا ورقةَ أساسٍ بلا يومِ عدٍّ"));
            if (string.IsNullOrWhiteSpace(sourceReference))
                return BadRequest(ApiResponse<string>.Fail("لا رصيدٌ افتتاحيٌّ بلا مصدرٍ يُسمَّى"));

            var draft = await _counts.AnalyzeBaselineAsync(countDate, sourceReference.Trim());
            return Ok(ApiResponse<StockCountDraftDto>.Ok(draft, "قراءةٌ لا تكتبُ"));
        }

        /// <summary>
        /// ورقةُ العدِّ تأتي ملفًّا: تُقرَأُ وتُعايَنُ على الدفترِ ولا تكتبُ شيئًا. الرقمُ من
        /// الورقةِ والشهادةُ من السجلِّ، وما لا رفَّ لهُ حركةُ استيرادٍ يُعلَنُ سطرًا مرفوضًا
        /// باسمِهِ بدلَ أنْ يُختلَعَ لهُ رصيدٌ. التوقيعُ بعدَها بابٌ آخرُ بيدٍ تملكُ stock.adjust.
        /// </summary>
        [HttpPost("baseline/sheet")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> UploadBaselineSheet(IFormFile file,
            [FromQuery] DateTime countDate, [FromQuery] string sourceReference)
        {
            if (countDate == default)
                return BadRequest(ApiResponse<string>.Fail("لا ورقةَ أساسٍ بلا يومِ عدٍّ"));
            if (string.IsNullOrWhiteSpace(sourceReference))
                return BadRequest(ApiResponse<string>.Fail("لا رصيدٌ افتتاحيٌّ بلا مصدرٍ يُسمَّى"));
            if (file == null || file.Length == 0)
                return BadRequest(ApiResponse<string>.Fail("لا ملفَّ مرفوعًا: ورقةُ العدِّ فارغةٌ أو لم تصلْ"));
            if (file.Length > MaxSheetBytes)
                return BadRequest(ApiResponse<string>.Fail("ورقةُ العدِّ أكبرُ من خمسةِ ميغابايتٍ؛ قسِّمِ الملفاتَ"));

            try
            {
                byte[] bytes;
                using (var stream = new MemoryStream((int)file.Length))
                {
                    await file.CopyToAsync(stream);
                    bytes = stream.ToArray();
                }

                var sheet = StockCountSheetParser.Parse(file.FileName, bytes);
                var draft = await _counts.ApplySheetAsync(countDate, sourceReference.Trim(), sheet);
                return Ok(ApiResponse<StockCountDraftDto>.Ok(draft, "قراءةٌ لا تكتبُ"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// النسبةُ بيدٍ تسمعُ الرفضَ: سطرٌ واحدٌ بلا مصدرٍ مُفسَّرٍ يُرجِعُ الطلبَ كلَّهُ،
        /// فلا تدخلُ نصفُ تسويةٍ الميزانَ وتبقى نصفُها سؤالاً.
        /// </summary>
        [HttpPost("baseline/approve")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> ApproveBaseline([FromBody] StockCountDraftDto draft)
        {
            try
            {
                var id = await _counts.ApproveBaselineAsync(draft, CurrentUserId);
                return Ok(ApiResponse<int>.Ok(id, "اُعتمدتِ الورقةُ ونُسبتْ حركاتُها"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>فكُّ النسبةِ لا محوُ الحركةِ: العمودانِ يعودانِ فارغينِ والسجلُّ يبقى شاهدَهُ.</summary>
        [HttpPost("baseline/{id:int}/unattribute")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> Unattribute(int id)
        {
            try
            {
                var freed = await _counts.UnattributeAsync(id);
                await _audit.Log("StockCountUnattributedBy", "StockCountDocument", id,
                    $"رُجِعَتْ نسبةُ {freed} حركةً عن ورقةِ الجردِ {id} بطلبٍ من الشاشةِ");
                return Ok(ApiResponse<int>.Ok(freed, "فُكَّتِ النسبةُ والحركاتُ باقيةٌ"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
