using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// ورقةُ الجردِ التاريخيةِ: تُجيبُ عن «من أينَ جاءَ هذا الرفُّ؟» قبلَ أنْ تُجيبَ عن «كم فيهِ؟».
    /// لا تُمحِي حركةً ولا تُبدِّلُ كمّيَةً ولا تاريخاً: نسبتُها إلى السجلِّ كتابةٌ في عمودٍ
    /// فارغٍ (ReferenceId وSourceLineId) تدومُ آثارُها ما دامَ المصدرُ معروفاً، وتزولُ بزوالِها.
    /// </summary>
    public class StockCountService
    {
        private const string BaselineScope = "Baseline";
        private const string ImportReference = "Import";

        private readonly AppDbContext _context;
        private readonly AuditService _audit;

        public StockCountService(AppDbContext context, AuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        /// <summary>
        /// قراءةٌ لا تكتبُ شيئاً: ما عُدَّ من مصدرِ الاستيرادِ، وهل يوافقُهُ الرفُّ، وهل لهُ ثمنٌ.
        /// السطرُ غيرُ المُفسَّرِ يبقى مرفوضاً بسببً مسمّى، لأنَّ «رصيدٌ لا يُدرى من أينَ» خطرٌ
        /// لا يُزالُ باعتمادِهِ، ويُمسي رقماً في الميزانِ لا يجرؤُ أحدٌ على سؤالِهِ.
        /// </summary>
        public async Task<StockCountDraftDto> AnalyzeBaselineAsync(DateTime countDate, string sourceReference)
        {
            // قراءةٌ واحدةٌ للسجلِّ ثمَّ تجميعٌ في الذاكرةِ: سؤالُ كلِّ مجموعةٍ على حدةٍ كانَ
            // مئتي استعلامٍ في شاشةٍ تُفتَحُ للمراجعةِ لا للكتابةِ.
            var ledger = (await _context.MaterialMovements.AsNoTracking()
                .Select(m => new MovementRow(m.ProductId, m.WarehouseId, m.Direction, m.Quantity,
                    m.ReferenceType, m.ReferenceId, m.SourceLineId))
                .ToListAsync())
                .ToLookup(m => (m.ProductId, m.WarehouseId));

            var shelfRows = await _context.ProductStocks.AsNoTracking().ToListAsync();
            var products = await _context.Products.AsNoTracking()
                .ToDictionaryAsync(p => p.Id, p => p);
            var warehouses = await _context.Warehouses.AsNoTracking()
                .ToDictionaryAsync(w => w.Id, w => w.Name);

            var draft = new StockCountDraftDto
            {
                CountDate = countDate.Date,
                SourceReference = sourceReference,
            };

            foreach (var group in ledger.Select(g => (key: g.Key, rows: g.ToList()))
                .Where(x => x.rows.Any(m => m.ReferenceType == ImportReference))
                .OrderBy(x => x.key.ProductId))
            {
                if (!products.TryGetValue(group.key.ProductId, out var product)) continue;

                var origins = group.rows.Where(m => m.ReferenceType == ImportReference).ToList();
                var counted = SignedSum(origins.Select(m => (m.Direction, m.Quantity)));
                var shelf = shelfRows.FirstOrDefault(s => s.ProductId == group.key.ProductId
                    && s.WarehouseId == group.key.WarehouseId)?.Quantity ?? 0m;
                var ledgerBalance = SignedSum(group.rows.Select(m => (m.Direction, m.Quantity)));

                var reason = null as string;
                if (origins.Count != 1) reason = "حركاتُ استيرادٍ أكثرُ من واحدةٍ لا تُنسَبُ إلى سطرٍ واحدٍ";
                else if (counted <= 0m) reason = "لا كمّيَةَ استيرادٍ موجبةَ تُعَدُّ رصيداً";
                else if (ledgerBalance != shelf) reason = "سجلُّ الحركةِ لا يُنتِجُ رصيدَ الرفِّ";
                else if (origins.Any(m => m.ReferenceId != null || m.SourceLineId != null))
                    reason = "مصدرٌ مُعتمَدٌ من قبلُ — لا يُحسَبُ الرصيدُ مرّتينِ";

                var priced = product.CostPrice > 0m;
                draft.Lines.Add(new StockCountDraftLineDto
                {
                    ProductId = product.Id,
                    Code = product.Code,
                    Name = product.Name,
                    WarehouseId = group.key.WarehouseId,
                    WarehouseName = warehouses.GetValueOrDefault(group.key.WarehouseId),
                    CountedQuantity = counted,
                    ShelfQuantity = shelf,
                    MovementCount = origins.Count,
                    UnitCost = priced ? product.CostPrice : (decimal?)null,
                    CostSource = priced ? "Card" : "Unpriced",
                    SourceVerified = reason == null,
                    RejectionReason = reason,
                });
            }

            draft.VerifiedLines = draft.Lines.Count(l => l.SourceVerified);
            draft.UnverifiedLines = draft.Lines.Count - draft.VerifiedLines;
            draft.UnpricedLines = draft.Lines.Count(l => l.CostSource == "Unpriced");
            draft.TotalUnits = draft.Lines.Sum(l => l.CountedQuantity);
            return draft;
        }

        /// <summary>
        /// اعتمادُ الورقةِ: سطورٌ مُفسَّرةُ المصدرِ فقط، وربطٌ بحركةٍ لم يكن لها صاحبٌ.
        /// الرفضُ لا التجاهلُ: سطرٌ واحدٌ بلا شاهدٍ يمنعُ الورقةَ كلَّها، لأنَّ نصفَ تسويةٍ
        /// معتمدةٍ أخطرُ من تسويةٍ معلَّقةٍ — الأولُ يدخلُ الميزانَ والثانيةُ تدخلُ السؤالَ.
        /// </summary>
        public async Task<int> ApproveBaselineAsync(StockCountDraftDto draft, int? userId)
        {
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            if (draft.Lines.Count == 0)
                throw new Exception("لا سطرَ في ورقةِ الجردِ — لا رصيدٌ يُعتمَدُ بلا كمّيَةٍ.");
            if (draft.UnverifiedLines > 0)
                throw new Exception($"لا تُعتمَدُ ورقةٌ وفيها {draft.UnverifiedLines} سطراً بلا مصدرٍ مُفسَّرٍ.");

            var unpriced = draft.Lines.Count(l => l.CostSource != "Card");
            var document = new StockCountDocument
            {
                DocumentNumber = $"CNT-{draft.CountDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                CountDate = draft.CountDate.Date,
                EnteredAt = DateTime.Now,
                Scope = BaselineScope,
                SourceReference = draft.SourceReference,
                Status = "Approved",
                ApprovedBy = userId,
                ApprovedAt = DateTime.Now,
                Notes = $"سطورٌ: {draft.Lines.Count}، وحداتٌ: {draft.TotalUnits}، " +
                        $"بلا ثمنٍ مدوَّنٍ: {unpriced}",
            };
            _context.StockCountDocuments.Add(document);
            await _context.SaveChangesAsync();

            foreach (var line in draft.Lines)
            {
                _context.StockCountLines.Add(new StockCountLine
                {
                    StockCountDocumentId = document.Id,
                    ProductId = line.ProductId,
                    WarehouseId = line.WarehouseId,
                    Quantity = line.CountedQuantity,
                    UnitCost = line.UnitCost,
                    CostSource = line.CostSource,
                    SourceVerified = true,
                });
            }
            await _context.SaveChangesAsync();

            var linked = await AttributeMovementsAsync(document.Id, draft.Lines.Select(l => (l.ProductId, l.WarehouseId)).ToList());

            await _audit.Log("StockCountApproved", "StockCountDocument", document.Id,
                $"ورقةُ جردٍ {document.DocumentNumber} بتاريخِ عدٍّ {draft.CountDate:yyyy-MM-dd}: " +
                $"{draft.Lines.Count} سطراً و{linked} حركةً منسوبةً، مصدرُها {draft.SourceReference}.");

            return document.Id;
        }

        /// <summary>
        /// فكُّ النسبةِ لا حذفُ الحركةِ: العمودانِ يعودانِ فارغينِ كما كانا، والسجلُّ يبقى
        /// شاهدَهُ. من أرادَ أنْ يتراجعَ عن ورقةٍ فليُرجِعْ نسبتَها لا أنْ يُمحِيَ أثرَها.
        /// </summary>
        public async Task<int> UnattributeAsync(int documentId)
        {
            var document = await _context.StockCountDocuments
                .Include(d => d.Lines)
                .FirstOrDefaultAsync(d => d.Id == documentId);
            if (document == null) throw new Exception("لا ورقةَ جردٍ بهذا الرقمِ.");

            var lineIds = document.Lines.Select(l => l.Id).ToList();
            var movements = await _context.MaterialMovements
                .Where(m => m.ReferenceType == ImportReference && m.ReferenceId == documentId
                    && m.SourceLineId != null && lineIds.Contains(m.SourceLineId.Value))
                .ToListAsync();

            foreach (var movement in movements)
            {
                movement.ReferenceId = null;
                movement.SourceLineId = null;
            }
            document.Status = "Draft";
            await _context.SaveChangesAsync();

            await _audit.Log("StockCountUnattributed", "StockCountDocument", document.Id,
                $"فُكَّتْ نسبةُ {movements.Count} حركةً عن ورقةِ الجردِ {document.DocumentNumber} — " +
                "الحركاتُ باقيةٌ بكمّيَتِها وتاريخِها.");
            return movements.Count;
        }

        /// <summary>
        /// سؤالُ التكليفِ لكلِّ مادةٍ ومستودعٍ: كم كانَ عندَ مساءِ يومِ العدِّ، وما دخلَ وما خرجَ
        /// بعدَهُ، وكم بقيَ عندَ مساءِ كلِّ يومٍ. الأرقامُ من السجلِّ لا من البطاقةِ، فلو اختلفا
        /// ظهرَ الاختلافُ سطراً لا صِفراً.
        /// </summary>
        public async Task<StockBalanceTrailDto> GetBalanceTrailAsync(int productId, int warehouseId,
            DateTime asOfDate, DateTime? toDate = null)
        {
            var openingCut = asOfDate.Date.AddDays(1);
            var end = (toDate ?? DateTime.Today).Date.AddDays(1);

            // يومُ العدِّ داخلُ الرصيدِ الافتتاحيِّ لا داخلَ ما بعدَهُ: من عدَّ عشراً مساءَ
            // 18/11 ثمَّ عدَّها يوماً «دخولٌ» بنى الرفَّ مرّتينِ في صفحةٍ واحدةٍ.
            var rows = await _context.MaterialMovements.AsNoTracking()
                .Where(m => m.ProductId == productId && m.WarehouseId == warehouseId
                    && m.Date >= openingCut && m.Date < end)
                .OrderBy(m => m.Date).ThenBy(m => m.Id)
                .ToListAsync();

            var before = await _context.MaterialMovements.AsNoTracking()
                .Where(m => m.ProductId == productId && m.WarehouseId == warehouseId && m.Date < openingCut)
                .Select(m => new { m.Direction, m.Quantity })
                .ToListAsync();

            var code = await _context.Products.Where(p => p.Id == productId).Select(p => p.Code).FirstOrDefaultAsync();
            var baseline = await _context.StockCountLines.AsNoTracking()
                .Where(l => l.ProductId == productId && l.WarehouseId == warehouseId)
                .Join(_context.StockCountDocuments.AsNoTracking(),
                    l => l.StockCountDocumentId, d => d.Id,
                    (l, d) => new { d.Id, d.CountDate })
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync();

            var trail = new StockBalanceTrailDto
            {
                ProductId = productId,
                Code = code,
                WarehouseId = warehouseId,
                OpeningDate = asOfDate.Date,
                OpeningQuantity = SignedSum(before.Select(x => (x.Direction, x.Quantity))),
                OpeningSource = baseline == null
                    ? "بلا ورقةِ جردٍ"
                    : $"ورقةُ جردٍ {baseline.Id} بتاريخِ عدٍّ {baseline.CountDate:yyyy-MM-dd}",
            };

            var running = trail.OpeningQuantity;
            foreach (var day in rows.GroupBy(m => m.Date.Date).OrderBy(g => g.Key))
            {
                var inQty = day.Where(m => m.Direction == "In").Sum(m => m.Quantity);
                var outQty = day.Where(m => m.Direction == "Out").Sum(m => m.Quantity);
                running += inQty - outQty;
                trail.Days.Add(new StockBalanceDayDto
                {
                    Date = day.Key,
                    InQty = inQty,
                    OutQty = outQty,
                    Closing = running,
                });
            }
            trail.ClosingQuantity = running;
            return trail;
        }

        /// <summary>بابٌ مفتوحٌ لرصيدٍ لا يُدرى مصدرُهُ: رفٌّ فيه كمّيَةٌ وحولَهُ حركةٌ لا
        /// تُنتِجُها، أو بطاقةٌ بلا ثمنٍ. الورقةُ لا تُجيبُ عنهُ، والمسردُ يجمعُهُ.</summary>
        public async Task<List<StockCostGapDto>> GetCostGapsAsync()
        {
            var stocks = await _context.ProductStocks.AsNoTracking()
                .Where(s => s.Quantity != 0)
                .ToListAsync();
            var products = await _context.Products.AsNoTracking()
                .Where(p => p.CostPrice == 0m)
                .ToDictionaryAsync(p => p.Id, p => p);
            var warehouses = await _context.Warehouses.AsNoTracking()
                .ToDictionaryAsync(w => w.Id, w => w.Name);

            return stocks
                .Where(s => products.ContainsKey(s.ProductId))
                .Select(s => new StockCostGapDto
                {
                    ProductId = s.ProductId,
                    Code = products[s.ProductId].Code,
                    Name = products[s.ProductId].Name,
                    Quantity = s.Quantity,
                    WarehouseId = s.WarehouseId,
                    WarehouseName = warehouses.GetValueOrDefault(s.WarehouseId),
                })
                .OrderBy(g => g.Code)
                .ToList();
        }

        // النسبةُ كتابةٌ في عمودينِ فارغينِ فقط: حركةٌ لها صاحبٌ لا تُنتَزَعُ منها، وما كانَ
        // بلا صاحبٍ لم يُغيَّرْ منهُ رقمٌ ولا تاريخٌ ولا اتجاهٌ.
        private async Task<int> AttributeMovementsAsync(int documentId,
            IEnumerable<(int ProductId, int WarehouseId)> keys)
        {
            var pairs = keys.ToList();
            var movements = await _context.MaterialMovements
                .Where(m => m.ReferenceType == ImportReference && m.ReferenceId == null
                    && m.SourceLineId == null)
                .ToListAsync();

            var lines = await _context.StockCountLines
                .Where(l => l.StockCountDocumentId == documentId)
                .ToListAsync();

            var linked = 0;
            foreach (var movement in movements)
            {
                var line = lines.FirstOrDefault(l =>
                    l.ProductId == movement.ProductId && l.WarehouseId == movement.WarehouseId);
                if (line == null || !pairs.Any(k => k.ProductId == movement.ProductId
                        && k.WarehouseId == movement.WarehouseId))
                    continue;

                movement.ReferenceId = documentId;
                movement.SourceLineId = line.Id;
                linked++;
            }

            await _context.SaveChangesAsync();
            return linked;
        }

        private static decimal SignedSum(IEnumerable<(string Direction, decimal Quantity)> rows) =>
            rows.Sum(x => x.Direction == "Out" ? -x.Quantity : x.Quantity);

        private sealed record MovementRow(int ProductId, int WarehouseId, string Direction,
            decimal Quantity, string ReferenceType, int? ReferenceId, int? SourceLineId);
    }
}
