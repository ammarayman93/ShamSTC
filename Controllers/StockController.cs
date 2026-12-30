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
    /// الأرصدة وسجل الحركة والتحويلات. لا منافذ كتابة للأرقام هنا عدا الموصوف:
    /// الرصيد نتيجةٌ للسجل لا حقلٌ يُعدَّل، فمن عدّل الرفّ من هذه الشاشة اضطرّ
    /// أن يعدّل البطاقة معه، وهناك شاشةٌ ثانية تفعل ذلك وحدها.
    /// </summary>
    [ApiController]
    [Route("api/stock")]
    [Authorize(Policy = "Staff")]
    public class StockController : ControllerBase
    {
        private readonly StockService _stock;
        private readonly AuditService _audit;

        public StockController(StockService stock, AuditService audit)
        {
            _stock = stock;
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

        private string CurrentUserName
        {
            get
            {
                var full = User.FindFirstValue("FullName");
                return string.IsNullOrWhiteSpace(full) ? User.FindFirstValue(ClaimTypes.Name) : full;
            }
        }

        /// <summary>لوحة الأرصدة: سطرٌ لكل مادة مع عمودٍ لكل مستودع.</summary>
        [HttpGet]
        // كانَ مفتوحاً لكلِّ توكنِ موظفٍ، و«stock.view» هو ما تُسمّيهِ الشاشةُ في
        // لوحةِ المخزونِ وحدَها: لا صفحةَ تطلبُ اللوحةَ بغيرِ مفتاحِها.
        [HasPermission("stock.view")]
        public async Task<IActionResult> GetStock(
            [FromQuery] int? warehouseId = null,
            [FromQuery] string search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 25,
            [FromQuery] bool lowOnly = false)
        {
            var board = await _stock.GetStockAsync(warehouseId, search, page, pageSize, lowOnly);
            return Ok(ApiResponse<object>.Ok(board));
        }

        /// <summary>موادُّ تحت حدّ الطلب — نفس اللوحة مفلترة، للشاشة الصغيرة لا للتقرير.</summary>
        [HttpGet("low")]
        // لوحةُ الأرصدةِ نفسُها بمفلَّترٍ، فحاجزُها حاجزُها: لا شاشةَ تطلبُهُ اليومَ،
        // ولا معنى أن يبقى مفتوحاً ما دمَتِ اللوحةُ مُغلَقةً.
        [HasPermission("stock.view")]
        public async Task<IActionResult> GetLowStock([FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var board = await _stock.GetStockAsync(null, null, page, pageSize, lowOnly: true);
            return Ok(ApiResponse<object>.Ok(board));
        }

        [HttpGet("movements")]
        // دفترُ الحركةِ هو ما تقرأُهُ صفحةُ «الحركاتِ» ومِنها شاشةُ التحويلِ، فالرمزَانِ
        // هما مفتاحا الصفحةِ في قائمةِ التنقّلِ بحرفيهِما.
        [HasPermission("stock.movements", "stock.transfer")]
        public async Task<IActionResult> GetMovements(
            [FromQuery] int? productId = null,
            [FromQuery] int? warehouseId = null,
            [FromQuery] string direction = null,
            [FromQuery] string referenceType = null,
            [FromQuery] int? referenceId = null,
            [FromQuery] DateTime? from = null,
            [FromQuery] DateTime? to = null,
            [FromQuery] string search = null,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50)
        {
            var list = await _stock.GetMovementsAsync(productId, warehouseId, direction, referenceType,
                from, to, search, page, pageSize, referenceId);

            // العدد بنفس الفلاتر: ترقيمٌ يحسب كل السجل ويعرض مفلتراً يجعل آخر
            // صفحةٍ تبدو فارغةً وكأن البيانات نُقصَت.
            var total = await _stock.CountMovementsAsync(productId, warehouseId, direction, referenceType,
                from, to, search, referenceId);

            return Ok(ApiResponse<object>.Ok(new { data = list, total, page, pageSize }));
        }

        /// <summary>حركة يدوية وارد/صادر — للجرّة التالفة والعهد والهدية، لا للفواتير.</summary>
        [HttpPost("movement")]
        // الحركةُ بلا سببٍ من فاتورةٍ أو تحويلٍ تُخرِجُ الرصيدَ عمّا يفسّرُهُ، فهي بيدِ
        // الدفترِ وحدَهُ لا بيدِ النافذةِ التي تُصدرُ التحويلَ بـ«stock.transfer».
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> ManualMovement([FromBody] ManualStockDto dto)
        {
            try
            {
                var mv = await _stock.ManualMovementAsync(dto, CurrentUserId);
                await _audit.Log("StockMovement", "Product", mv.ProductId,
                    $"{(mv.Direction == "In" ? "وارد" : "صادر")} {mv.Quantity} من «{mv.ProductName}» في «{mv.WarehouseName}»");
                return Ok(ApiResponse<MovementDto>.Ok(mv, "تمت الحركة"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpPost("transfer")]
        [HasPermission("stock.transfer")]
        public async Task<IActionResult> Transfer([FromBody] TransferStockDto dto)
        {
            try
            {
                var tr = await _stock.TransferAsync(dto, CurrentUserId);
                await _audit.Log("StockTransfer", "MaterialTransfer", tr.Id,
                    $"تحويل {tr.TotalUnits} وحدة ({tr.LineCount} سطر) من «{tr.FromWarehouseName}» إلى «{tr.ToWarehouseName}»");
                return Ok(ApiResponse<TransferDto>.Ok(tr, "تم التحويل"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        [HttpGet("transfers")]
        public async Task<IActionResult> GetTransfers(
            [FromQuery] int? warehouseId = null,
            [FromQuery] string status = null,
            [FromQuery] int take = 50)
        {
            var list = await _stock.GetTransfersAsync(warehouseId, status, take);
            return Ok(ApiResponse<object>.Ok(list));
        }

        [HttpGet("transfers/{id}")]
        public async Task<IActionResult> GetTransfer(int id)
        {
            var tr = await _stock.GetTransferAsync(id);
            if (tr == null)
                return NotFound(ApiResponse<string>.Fail("تذكرة التحويل غير موجودة"));
            return Ok(ApiResponse<object>.Ok(tr));
        }

        /// <summary>
        /// التراجع بحركاتٍ معاكسة لا بمحو الأصل، فالسجل يُقرأ بعد التراجع ويُفهم.
        /// </summary>
        [HttpPost("transfers/{id}/undo")]
        [HasPermission("stock.adjust")]
        public async Task<IActionResult> UndoTransfer(int id)
        {
            try
            {
                var tr = await _stock.UndoTransferAsync(id, CurrentUserName);
                await _audit.Log("StockTransferUndo", "MaterialTransfer", id,
                    $"تراجع عن التحويل بين «{tr.FromWarehouseName}» و«{tr.ToWarehouseName}»");
                return Ok(ApiResponse<TransferDto>.Ok(tr, "تم التراجع عن التحويل"));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }

        /// <summary>
        /// ميزان الأرصدة: بطاقة المادة مقابل مجموع رفوفها مقابل صافي سجلها.
        /// قراءةٌ فقط افتراضياً — لا يُردَم مخزونٌ بطلبٍ عابر، والفحص نفسه هو المطلوب.
        /// </summary>
        [HttpPost("reconcile")]
        [HasPermission("stock.reconcile")]
        public async Task<IActionResult> Reconcile([FromQuery] bool apply = false, [FromQuery] int take = 500)
        {
            try
            {
                var report = await _stock.ReconcileAsync(apply, take, CurrentUserId);
                if (apply && report.Repaired > 0)
                {
                    await _audit.Log("StockReconcile", "Product", 0,
                        $"ترميم {report.Repaired} مادة بعد فحص {report.Scanned} — الانحراف {report.Drifted}");
                }
                return Ok(ApiResponse<ReconcileReport>.Ok(report,
                    apply ? (report.Repaired > 0 ? $"تم ترميم {report.Repaired} مادة" : "لا انحراف ليُرمَّم")
                          : (report.Drifted > 0 ? $"{report.Drifted} مادة منحرفة" : "الأرصدة متساوية")));
            }
            catch (BranchScopeException) { throw; }
            catch (Exception ex)
            {
                return BadRequest(ApiResponse<string>.Fail(ex.Message));
            }
        }
    }
}
