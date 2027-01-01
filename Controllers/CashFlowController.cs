using System;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Helpers;
using ISPSystem.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Controllers
{
    /// <summary>
    /// ملخص حركة الصناديق والتقارير السريعة
    /// </summary>
    [ApiController]
    [Route("api/cash-flow")]
    [Authorize(Policy = "Staff")]
    // حركةُ الصناديقِ هي دفترُ النقدةِ نفسُه: قائمةُ الواجهةِ مشروطةٌ بـ cashboxes.view،
    // فالبوابةُ هنا هي ذاتُها لا إخفاءُ زرٍّ فوقَ مسارٍ مفتوحٍ يقرأُهُ من لا يراه.
    [HasPermission("cashboxes.view")]
    public class CashFlowController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly BranchScopeService _branches;

        public CashFlowController(AppDbContext context, BranchScopeService branches)
        {
            _context = context;
            _branches = branches;
        }

        /// <summary>أرصدة كل الصناديق + مجموع لكل عملة</summary>
        [HttpGet("summary")]
        public async Task<IActionResult> Summary()
        {
            var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());
            var query = _context.CashBoxes.Where(c => c.IsActive);
            if (visible != null) query = query.Where(c => visible.Contains(c.Id));

            var rows = await query
                .OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.Code, c.Name, c.Balance, c.Currency })
                .ToListAsync();

            // رصيدُ الصندوقِ بعملةِ الصندوقِ لا بعملةِ الدفترِ: بلا هذا الحقلِ
            // يُجمَعُ دولارُ جيبٍ مع ليراتِ جيبٍ في رقمٍ واحدٍ يُقرأُ ليرةً وهو
            // ليسَ كذلك، وهوَ الخطأُ الذي لا يشرحُهُ أحدٌ عندَ تسويةِ النهارِ.
            var boxes = rows.Select(c => new
            {
                c.Id, c.Code, c.Name, c.Balance,
                currency = string.IsNullOrEmpty(c.Currency) ? InvoiceCurrency.Base : c.Currency
            }).ToList();

            // الإجمالي من الصفوف المعروضة: رقمٌ خلفه صناديقُ لا يراها صاحبُ الشاشة
            // كسرٌ لا ميزان — يوازيه ما في الأعلى حرفياً. والجمعُ لا يعبرُ العملاتِ:
            // خمسةُ آلافِ دولارٍ وخمسةُ ملايينِ ليرةٍ لا تصيرُ خمسةَ ملايينٍ وخمسةِ
            // آلافِ شيء، فتُعرَضُ قائمةُ رقمٍ لكلِّ عملةٍ بدلَ رقمٍ واحدٍ مُسمَّرٍ بليرة.
            return Ok(ApiResponse<object>.Ok(new
            {
                boxes,
                byCurrency = boxes
                    .GroupBy(b => b.currency)
                    .Select(g => new { currency = g.Key, total = g.Sum(b => b.Balance) })
                    .OrderBy(x => x.currency)
                    .ToList()
            }));
        }

        /// <summary>حركة يوم محدد أو آخر 7 أيام</summary>
        [HttpGet("daily")]
        public async Task<IActionResult> Daily([FromQuery] DateTime? date = null)
        {
            var day = BusinessDates.Local(date ?? DateTime.Today).Date;
            var next = day.AddDays(1);
            var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());

            var q = _context.CashBoxTransactions
                .Include(t => t.CashBox)
                .Where(t => t.Date >= day && t.Date < next);
            if (visible != null) q = q.Where(t => visible.Contains(t.CashBoxId));

            var rows = await q
                .OrderByDescending(t => t.Date)
                .Select(t => new
                {
                    t.Id,
                    t.Direction,
                    t.Amount,
                    t.Currency,
                    t.ReferenceType,
                    t.ReferenceId,
                    t.Notes,
                    t.Date,
                    CashBoxName = t.CashBox.Name,
                    CashBoxCode = t.CashBox.Code
                })
                .ToListAsync();

            // الحركةُ بعملةِ الصندوقِ لا بعملةِ الشاشة: يومٌ فيه دولارٌ وليرةٌ لا يُجمَعُ
            // في رقمٍ واحدٍ يُسمَّى ليرة، فلا يُعرَضُ واردٌ وصادرٌ وصافيٌ إلا مسوَّسينِ.
            // السطرُ القديمُ الذي لا عملةَ لهُ ليرِيٌّ: الليرةُ عملةُ الدفاترِ لا تخمينٌ.
            var txs = rows.Select(t => new
            {
                t.Id, t.Direction, t.Amount, t.ReferenceType, t.ReferenceId, t.Notes, t.Date,
                t.CashBoxName, t.CashBoxCode,
                currency = string.IsNullOrEmpty(t.Currency) ? InvoiceCurrency.Base : t.Currency
            }).ToList();

            var sumByCurrency = (string direction) => txs
                .Where(t => t.Direction == direction)
                .GroupBy(t => t.currency)
                .Select(g => new { currency = g.Key, total = g.Sum(t => t.Amount) })
                .OrderBy(x => x.currency)
                .ToList();

            var net = txs
                .GroupBy(t => t.currency)
                .Select(g => new
                {
                    currency = g.Key,
                    net = g.Sum(t => t.Direction == "In" ? t.Amount : -t.Amount)
                })
                .OrderBy(x => x.currency)
                .ToList();

            return Ok(ApiResponse<object>.Ok(new
            {
                date = day,
                incomingByCurrency = sumByCurrency("In"),
                outgoingByCurrency = sumByCurrency("Out"),
                netByCurrency = net,
                transactions = txs
            }));
        }

        /// <summary>آخر الحركات على صناديقه</summary>
        [HttpGet("recent")]
        public async Task<IActionResult> Recent([FromQuery] int take = 30)
        {
            take = Paging.Take(take, 30, 100);
            var visible = await _branches.VisibleCashBoxIdsAsync(await _branches.CurrentAsync());
            var q = _context.CashBoxTransactions.Include(t => t.CashBox).AsQueryable();
            if (visible != null) q = q.Where(t => visible.Contains(t.CashBoxId));

            var txs = await q
                .OrderByDescending(t => t.Date)
                .Take(take)
                .Select(t => new
                {
                    t.Id,
                    t.Direction,
                    t.Amount,
                    t.Currency,
                    t.ReferenceType,
                    t.Notes,
                    t.Date,
                    CashBoxName = t.CashBox.Name
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(txs.Select(t => new
            {
                t.Id, t.Direction, t.Amount, t.ReferenceType, t.Notes, t.Date, t.CashBoxName,
                currency = string.IsNullOrEmpty(t.Currency) ? InvoiceCurrency.Base : t.Currency
            })));
        }
    }
}
