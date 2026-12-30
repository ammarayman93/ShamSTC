using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// شاشةُ المطابقةِ: تُجيبُ عن «أينَ اختلفتِ الثلاثةُ؟» ثمَّ تتركُ القرارَ ليدٍ تسمّي ورقَتَها.
    /// لا تُمحِي حركةً ولا تُبدِّلُ تاريخاً ولا تُصلِحُ الرفَّ بصمتٍ: ما يُغلَقُ سطرُهُ حركةٌ
    /// مُوَقَّعةٌ باسمِ صاحبِها وسببِهِ، تُقرَأُ في دفترِ الحركاتِ كما تُقرَأُ اليومَ.
    ///
    /// لا اعتمادَ جمليَّ هنا: رقمٌ واحدٌ صحيحٌ في «اعتمادُ الكلِّ» يخبّئُ تحتهُ مئةَ رفٍّ
    /// لم يسألْها أحدٌ، فيصيرُ الصدعُ سياسةً بعدَ نقرةٍ.
    /// </summary>
    public class StockSettlementService
    {
        private const string ApprovedStatus = "Approved";
        private const string AdjustReference = "Adjust";
        private const string ImportReference = "Import";

        /// <summary>المخزونُ أصلٌ (1201) وما يهبطُ منهُ بلا فاتورةٍ يذهبُ إلى فروقاتِ الجردِ
        /// (1501) لا إلى تكلفةِ البيعِ: تسويةٌ لا باعت ولا اشترت، بل صحَّحت ما بينَ الرفِّ
        /// والدفترِ، فخلطُها بالبيعِ يُربِحُ خسارةً أو يُخسِرُ ربحةً.</summary>
        private const string InventoryAccount = "1201";
        private const string CountDifferenceAccount = "1501";

        /// <summary>طولُ عمودِ بيانِ القيدِ في JournalEntries: الشاهدُ على سعرِ الصرفِ يسكنُ
        /// ذيلَ السطرِ، فالقطعُ من الذيلِ يُمحوهُ ويبقى الاسمُ الطويلُ — والعكسُ هوَ المطلوبُ.</summary>
        private const int LedgerDescriptionLimit = 300;

        /// <summary>استيرادٌ دُخِلَ بعدَ يومِ العدِّ ولم يُنسَبْ إلى ورقتهِ: المسألةُ سؤالُ
        /// مصدرٍ لا سؤالُ كمّيَةٍ، فلا تُلغى بحركةٍ ولا تُستَعمَلُ شاهداً قبلَ المطابقةِ.</summary>
        public const string UnattributedImportCause = "استيرادٌ بعدَ الورقةِ لم يُنسَبْ إليها";

        /// <summary>سقفُ العرضِ: لوحةٌ تقرأُ عشرينَ ألفَ سطرٍ شاشةٌ لا تُقرَأُ، والسقفُ يُعلَنُ.</summary>
        public const int RowCap = 800;

        private readonly AppDbContext _context;
        private readonly StockService _stock;
        private readonly BranchScopeService _branches;
        private readonly AuditService _audit;
        private readonly AccountingService _accounting;
        private readonly ILogger<StockSettlementService> _logger;

        public StockSettlementService(AppDbContext context, StockService stock,
            BranchScopeService branches, AuditService audit, AccountingService accounting,
            ILogger<StockSettlementService> logger)
        {
            _context = context;
            _stock = stock;
            _branches = branches;
            _audit = audit;
            _accounting = accounting;
            _logger = logger;
        }

        /// <summary>
        /// الفروقاتُ مادةً بمادةٍ ورفًّا برفٍّ، وكلُّها على ساعةٍ واحدةٍ هيَ مساءُ اليومِ
        /// المطلوبِ: السجلُّ من حركاتِ ما قبلَهُ، والرفُّ من صفِّهِ الحيِّ ناقصَ ما تحرَّكَ
        /// بعدَهُ، والورقةُ من آخرِ جردٍ معتمدٍ لا من رقمِ البطاقةِ. المصدرُ الثالثُ إنْ غابَ
        /// قيلَ «لا ورقةَ» — ولا يُمَّلُ لهُ صفرٌ لأنَّ الصفْرَ رصيدٌ والغيابَ سؤالٌ.
        ///
        /// الساعةُ الواحدةُ هيَ الحارسُ: من قارنَ رفَّ «الآنَ» بسجلِّ «يومَئذٍ» أنبَأَ بمئةِ
        /// فروقةٍ سببُها مبيعاتُ الأسابيعِ، فضاعَ فيها الصدعُ الحقيقيُّ. ولذا تُقارَنُ الورقةُ
        /// بدفترِ مساءِ هي لا بدفترِ اليومِ، ولا يُحسَبُ ما نُسِبَ إليها حركةً لاحقةً.
        /// </summary>
        public async Task<StockSettlementDto> GetDifferencesAsync(DateTime? asOf = null, int take = RowCap)
        {
            var day = (asOf ?? DateTime.Now).Date;
            var cut = day.AddDays(1);
            var isLiveClock = day == DateTime.Now.Date;
            var limit = take <= 0 ? RowCap : Math.Min(take, RowCap);

            var scope = await _branches.CurrentAsync();
            var visibleWarehouses = await _context.Warehouses.AsNoTracking().ToListAsync();
            var visible = new HashSet<int>(visibleWarehouses
                .Where(w => scope == null || scope.Unrestricted || scope.Sees(w.BranchId))
                .Select(w => w.Id));
            var warehouseNames = visibleWarehouses.ToDictionary(w => w.Id, w => w.Name);

            var ledgerRows = await _context.MaterialMovements.AsNoTracking()
                .Select(m => new MovementSlice(m.ProductId, m.WarehouseId, m.Direction, m.Quantity,
                    m.Date, m.ReferenceType, m.ReferenceId))
                .ToListAsync();

            var shelfRows = await _context.ProductStocks.AsNoTracking()
                .Where(s => visible.Contains(s.WarehouseId))
                .ToListAsync();

            var countedRows = await _context.StockCountLines.AsNoTracking()
                .Join(_context.StockCountDocuments.AsNoTracking()
                        .Where(d => d.Status == ApprovedStatus && d.CountDate < cut),
                    l => l.StockCountDocumentId, d => d.Id,
                    (l, d) => new CountedSlice(l.ProductId, l.WarehouseId, l.Quantity,
                        d.CountDate, d.DocumentNumber, d.Id))
                .ToListAsync();

            var beforeCut = ledgerRows.Where(m => m.Date < cut)
                .GroupBy(m => (m.ProductId, m.WarehouseId))
                .ToDictionary(g => g.Key, g => g.ToList());
            var afterCut = ledgerRows.Where(m => m.Date >= cut)
                .GroupBy(m => (m.ProductId, m.WarehouseId))
                .ToDictionary(g => g.Key, g => g.ToList());
            var afterProduct = afterCut
                .GroupBy(k => k.Key.ProductId)
                .ToDictionary(g => g.Key, g => g.Sum(x => SignedSum(x.Value)));

            var productIds = ledgerRows.Select(m => m.ProductId)
                .Concat(shelfRows.Where(s => s.Quantity != 0m).Select(s => s.ProductId))
                .Concat(countedRows.Select(c => c.ProductId))
                .Distinct().ToList();

            var products = await _context.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p);

            var countedByKey = countedRows
                .GroupBy(c => (c.ProductId, c.WarehouseId))
                .ToDictionary(g => g.Key,
                    g => g.OrderByDescending(c => c.CountDate).ThenByDescending(c => c.DocumentId).First());

            var keys = new HashSet<(int ProductId, int WarehouseId)>(beforeCut.Keys
                .Concat(afterCut.Keys)
                .Concat(shelfRows.Where(s => s.Quantity != 0m).Select(s => (s.ProductId, s.WarehouseId)))
                .Concat(countedByKey.Keys));

            var board = new StockSettlementDto { AsOf = day };

            foreach (var key in keys
                .Where(k => products.ContainsKey(k.ProductId) && visible.Contains(k.WarehouseId))
                .OrderBy(k => products[k.ProductId].Code).ThenBy(k => k.WarehouseId))
            {
                var product = products[key.ProductId];
                var ledgerSlice = beforeCut.GetValueOrDefault(key);
                var ledger = SignedSum(ledgerSlice);
                var later = SignedSum(afterCut.GetValueOrDefault(key));
                var shelf = (shelfRows.FirstOrDefault(s => s.ProductId == key.ProductId
                    && s.WarehouseId == key.WarehouseId)?.Quantity ?? 0m) - later;
                countedByKey.TryGetValue(key, out var counted);

                // الفروقةُ تُحسَبُ على ساعةِ الورقةِ لا على ساعةِ اليومِ: ما كانَ الدفترُ
                // يقرَأُهُ مساءَ العدِّ مقابلَ ما كُتِبَ على الورقةِ. ومن قارنَ ورقةَ 18/11
                // بسجلِّ اليومِ عدَّ مبيعاتِ الأسابيعِ فروقةً، ومن سَدَّها بحركةٍ ضاعَفَ
                // المخزونَ. حركاتُ ما بعدَ العدِّ لا تدخلُ الطرفينِ معاً إلَّا نسبةً
                // مُثبَتَةً (هيَ ورقَتُها نفسُها) أو تصحيحاً كُتِبَ لها (فذاكَ جوابٌ لا سؤالٌ).
                var sheetCut = counted?.CountDate.Date.AddDays(1) ?? DateTime.MaxValue;
                var atSheet = counted == null ? (decimal?)null
                    : SignedSum(ledgerSlice?.Where(m => m.Date < sheetCut))
                      + SignedSum(ledgerSlice?.Where(m => m.Date >= sheetCut
                          && m.ReferenceId == counted.DocumentId));
                var corrected = counted == null ? 0m
                    : SignedSum(ledgerSlice?.Where(m => m.Date >= sheetCut
                        && m.ReferenceId != counted.DocumentId && IsCorrection(m.ReferenceType)));
                var unownedImport = counted == null ? 0m
                    : SignedSum(ledgerSlice?.Where(m => m.Date >= sheetCut
                        && m.ReferenceType == ImportReference && m.ReferenceId != counted.DocumentId));

                var row = new StockSettlementLineDto
                {
                    ProductId = product.Id,
                    Code = product.Code,
                    Name = product.Name,
                    Unit = product.Unit,
                    WarehouseId = key.WarehouseId,
                    WarehouseName = warehouseNames.GetValueOrDefault(key.WarehouseId),
                    LedgerQuantity = ledger,
                    ShelfQuantity = shelf,
                    CardQuantity = product.Quantity
                        - afterProduct.GetValueOrDefault(product.Id, 0m),
                    CountedQuantity = counted?.Quantity,
                    CountDate = counted?.CountDate,
                    CountDocumentNumber = counted?.DocumentNumber,
                    LedgerAtSheetDate = atSheet,
                    ShelfLedgerGap = shelf - ledger,
                    SheetLedgerGap = atSheet.HasValue ? counted.Quantity - atSheet.Value - corrected : 0m,
                    UnattributedImport = unownedImport != 0m,
                    CostConfidence = CostConfidence.Read(product.CostConfidence),
                };

                var hasLedger = beforeCut.ContainsKey(key) || afterCut.ContainsKey(key);
                row.Cause = NameTheGap(hasLedger, row);

                // الفروقةُ التاريخيَّةُ تُقرَأُ ولا تُغلَقُ بيدٍ: الحركةُ تُكتَبُ بتاريخِ
                // اليومِ، فمَن سَدَّ بها فجوةَ 18/11 بدَّلَ ما مضى بلا ورقةٍ تحملُ تاريخَها.
                // والاستيرادُ اللاحقُ غيرُ المنسوبِ سؤالٌ عن مصدرٍ لا عن عدٍّ، فلا يُغلَقُ
                // بحركةٍ بل بنسبةٍ تُثبَتُ يدويًّا (المهمةُ ٨ والضابطُ ٦).
                row.Actionable = product.IsActive && counted != null && row.SheetLedgerGap != 0m
                    && !row.UnattributedImport && isLiveClock;

                board.Rows.Add(row);
                if (board.Rows.Count >= limit)
                {
                    board.CapReached = true;
                    break;
                }
            }

            board.GappedRows = board.Rows.Count(r => r.ShelfLedgerGap != 0m || r.SheetLedgerGap != 0m);
            board.UnexplainedRows = board.Rows.Count(r => r.ShelfLedgerGap != 0m);
            board.UnattributedRows = board.Rows.Count(r => r.UnattributedImport);
            board.CountedRows = board.Rows.Count(r => r.CountedQuantity != null);
            board.ShelfUnits = board.Rows.Sum(r => r.ShelfQuantity);
            board.LedgerUnits = board.Rows.Sum(r => r.LedgerQuantity);
            board.GapUnits = board.Rows.Sum(r => Math.Abs(r.SheetLedgerGap != 0m
                ? r.SheetLedgerGap : r.ShelfLedgerGap));
            return board;
        }

        /// <summary>
        /// إغلاقُ سطرٍ واحدٍ: الرفُّ يصيرُ ما قرّرَهُ الموظفُ، والفرقُ حركةٌ في السجلِّ لا
        /// تعديلٌ في صفٍّ. الرفضُ قبلَ الكتابةِ: بلا سببٍ مسمّى لا تُغلَقُ فروقةٌ، وبلا ورقةٍ
        /// لا رقمَ يُنسَبُ إلى عدٍّ، وعلى بطاقةٍ معطَّلةٍ لا عملَ للرفِّ.
        /// </summary>
        public async Task<StockSettleResultDto> SettleAsync(StockSettleRequestDto dto, int? userId)
        {
            if (dto == null || dto.ProductId <= 0 || dto.WarehouseId <= 0)
                throw new Exception("لم تُحدَّدِ المادةُ والمستودعُ");
            if (string.IsNullOrWhiteSpace(dto.Reason))
                throw new Exception("لا تُغلَقُ فروقةٌ بلا سببٍ مسمّى: رقمُ ورقةِ الجردِ أو المستندِ");
            // الفراغُ قرارٌ لا رقمٌ: لو قُرِئَتِ الخانةُ الخاليةُ صفرًا لخرجَ رفٌّ كاملٌ
            // من الدفترِ لأنَّ يدًا لم تكتبْ شيئًا، فالعددُ يُطلَبُ مسمّىً أو لا تُغلَقُ فروقةٌ.
            if (dto.CountedQuantity == null)
                throw new Exception("لا تُغلَقُ فروقةٌ بلا كمّيَةٍ مكتوبةٍ: صفرٌ تقصدُهُ غيرُ خانةٍ فارغةٍ");
            if (dto.CountedQuantity < 0m)
                throw new Exception("لا يُعَدُّ رفٌّ بكمّيَةٍ سالبةٍ");

            await _stock.EnsureWarehouseFilterAsync(dto.WarehouseId);

            var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == dto.ProductId);
            if (product == null) throw new Exception("المادةُ غيرُ موجودةٍ");
            if (!product.IsActive)
                throw new Exception($"البطاقةُ «{product.Name}» معطَّلةٌ — لا تُغلَقُ فروقةٌ على بطاقةٍ مغلقةٍ");

            var warehouse = await _context.Warehouses.AsNoTracking()
                .FirstOrDefaultAsync(w => w.Id == dto.WarehouseId);
            var row = await _context.ProductStocks.FirstOrDefaultAsync(s =>
                s.ProductId == product.Id && s.WarehouseId == dto.WarehouseId);
            var before = row?.Quantity ?? 0m;
            var delta = dto.CountedQuantity.Value - before;

            var result = new StockSettleResultDto
            {
                ProductId = product.Id,
                Code = product.Code,
                WarehouseId = dto.WarehouseId,
                WarehouseName = warehouse?.Name,
                Before = before,
                After = before,
                Delta = 0m,
            };

            if (delta == 0m)
            {
                // لا حركةَ بلا فرقٍ: صفْرٌ في السجلِّ يزيّنُ الشاشةَ بـ«تمَّتِ المطابقةُ»
                // وهوَ لم يفعلْ شيئاً، فالأصدقُ أن تُطرَحَ الحقيقةُ بلا مستندٍ.
                result.Message = "الرفُّ يقرَأُ الرقمَ نفسَهُ — لا حركةَ تُكتَبُ";
                return result;
            }

            var movements = await _stock.PostAsync(new StockPosting
            {
                Product = product,
                WarehouseId = dto.WarehouseId,
                Direction = delta > 0m ? "In" : "Out",
                Quantity = Math.Abs(delta),
                ReferenceType = AdjustReference,
                // صفرُ البطاقةِ لا يُشهَدُ ثمنًا: قيدُ STOCK-ADJ يرفضُ الغائبَ باسمِهِ،
                // أمَّا صفرٌ مكتوبٌ فيقرَأُهُ الميزانُ رفًّا لا كلفةَ لهُ.
                UnitCost = product.CostPrice > 0m ? product.CostPrice : (decimal?)null,
                // والرقمُ من البطاقةِ فعملةُ بطاقتِهِ — لا سكوتٌ يقرَأُهُ الدفترُ ليرةً.
                CostCurrency = GoodsPricing.Effective(product.PriceCurrency),
                Notes = dto.Reason.Trim(),
                UserId = userId,
                EnforceAvailability = true,
                AffectsTotal = true,
            });

            if (movements.Count == 0)
                throw new Exception("لم تكتبِ التسويةُ حركةً — راجعِ المتوفّرَ في الرفِّ");

            result.MovementIds = movements.Select(m => m.Id).ToList();
            result.After = movements[^1].BalanceAfter;
            result.Delta = delta > 0m ? movements.Sum(m => m.Quantity) : -movements.Sum(m => m.Quantity);

            // السلسلةُ تُعادُ بالمرتبةِ بعدَ حركةٍ قد تسبقُ ما بعدَها بتاريخِ الإدخالِ نفسِهِ.
            await _stock.RestateBalancesAsync(new[] { product.Id });
            await _context.SaveChangesAsync();

            // تحرَّكَ الرفُّ فتغيَّرَت قيمةُ المخزونِ، والدفترُ يسألُ عن اليدِ الثانيةِ:
            // 1501 فروقاتُ جردِ المخزونِ في مقابلِ 1201. والثمنُ من لقطةِ الحركةِ لا من
            // بطاقةٍ قد تُبدَّلُ بعدَ التوقيعِ، ومن لا ثمنَ لهُ يُترَكُ بلا قيدٍ مع إعلانٍ:
            // رقمٌ مخترَعٌ في الدفترِ أخطرُ من دفترٍ ينتظرُ تسويةً صادقةً. والصفُّ الذي
            // كُتِبَ من بطاقةٍ لا شاهدَ لرقمِها يقولُ ذلكَ لنفسِهِ — الدفترُ لا يُرقِي
            // التقديرَ إلى يقينٍ بمرورِ القلمِ عليهِ.
            //
            // أمّا لغةُ القيدِ فلغةُ الدفترِ لا لغةُ البطاقةِ: البطاقةُ قد تكونُ بدولارٍ
            // والميزانُ لا يقرَأُ سواهُ، فجمعُ الرقمَينِ في خانةٍ واحدةٍ يقرَأُ أربعينَ
            // دولاراً أربعينَ ليرةً. التحويلُ لذلكَ لا يكونُ بسعرٍ في رأسِ المُدخِلِ ولا
            // بسعرٍ مختلَعٍ، بل بصفٍّ في سجلِّ الأسعارِ لهُ تاريخٌ مضًى ويدٌ سمَّت مصدرَهُ —
            // وبلا ذلكَ تُعلَنُ العلّةُ ويُترَكُ الدفترُ صامتاً منتظراً: سعرٌ وهميٌّ يدخلُ
            // الميزانَ يبقى فيهِ سنواتٍ بعدَ أن يُنسى من كتَبَهُ.
            var (gapValue, gapRefusal, rateNote) = await LedgerValueAsync(movements);
            var entryReference = $"STOCK-ADJ-{movements[0].Id}";
            result.JournalAmount = gapValue;
            result.JournalReason = gapRefusal;

            if (gapRefusal != null)
            {
                result.JournalStatus = "Skipped";
            }
            else
            {
                try
                {
                    if (!await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == entryReference))
                    {
                        var (debits, credits) = result.Delta < 0m
                            ? (new Dictionary<string, decimal> { [CountDifferenceAccount] = gapValue },
                               new Dictionary<string, decimal> { [InventoryAccount] = gapValue })
                            : (new Dictionary<string, decimal> { [InventoryAccount] = gapValue },
                               new Dictionary<string, decimal> { [CountDifferenceAccount] = gapValue });
                        await _accounting.PostJournalEntryAsync(
                            LedgerLine($"تسويةُ جردٍ «{product.Name}» في «{warehouse?.Name}»: {result.Delta:+0.##;-0.##} " +
                                $"— يقينُ الثمنِ: {CostProvenanceService.Arabic(product.CostConfidence)}",
                                rateNote),
                            debits, credits, DateTime.Now, "auto:stock-settlement", entryReference);
                    }
                    result.JournalStatus = "Posted";
                    result.JournalReference = entryReference;
                }
                catch (Exception ex)
                {
                    // الحركةُ نافذةٌ فلا تُلغى لأنَّ الدفترَ أبى، لكنَّها لا تُعلَنُ نجاحاً
                    // ناقصاً: الشاشةُ تقرأُ «تعذَّرَ القيدُ» ومنهُ تُعادُ بمعرِّفِها.
                    result.JournalStatus = "Failed";
                    _logger.LogError(ex, "فشل ترحيل قيد تسوية الجرد للمادة {ProductId}", product.Id);
                }
            }

            await _audit.Log("StockSettlement", "Product", product.Id,
                $"تسويةُ جردٍ «{product.Name}» في «{warehouse?.Name}»: {before} ← {result.After} " +
                $"({result.Delta:+0.##;-0.##}) بسببِ: {dto.Reason.Trim()} — " +
                (result.JournalStatus == "Posted" ? $"قيدُ {entryReference} بمبلغِ {gapValue} ليرةً{rateNote}"
                    : result.JournalStatus == "Skipped" ? $"بلا قيدٍ: {result.JournalReason}"
                    : "بلا قيدٍ: تعذَّرَ الترحيلُ"));

            result.Message = $"كُتِبَتْ حركةُ {Math.Abs(result.Delta)} في «{warehouse?.Name}»" +
                (result.JournalStatus switch
                {
                    "Posted" => $"، وقابلَها قيدٌ بمبلغِ {gapValue} ليرةً على فروقاتِ الجردِ{rateNote}",
                    "Skipped" => $"، وبلا قيدٍ: {result.JournalReason}",
                    "Failed" => "، لكنَّ القيدَ تعذَّرَ: الحركةُ نافذةٌ والدفترُ لا يعلمُ",
                    _ => "",
                });
            return result;
        }

        /// <summary>
        /// ثمنُ الحركاتِ كما يقرَأُهُ الدفترُ: ليراتٌ لا خليطاً من عملتينِ في سطرٍ واحدٍ.
        /// البطاقةُ الأجنبيةُ لا تُترجَمُ إلا بصفٍّ موثَّقٍ في سجلِّ الأسعارِ — رقمٌ موجبٌ،
        /// تاريخُهُ مضًى، ويدٌ سمَّت مصدرَهُ. غيابُ واحدٍ من الثلاثةِ «لا سوقَ»، والجوابُ
        /// رفضٌ مسمّى لا رقمٌ هادئٌ: من ترجمَ دولاراً بسعرٍ لا شاهدَ لهُ فقد كتَبَ في
        /// الميزانِ رقمَينِ، واحدًا للمخزونِ وواحداً لخيالِ كاتبِهِ.
        /// </summary>
        private async Task<(decimal Amount, string Refusal, string Note)> LedgerValueAsync(
            List<MaterialMovement> movements)
        {
            if (movements.Any(m => !m.UnitCost.HasValue || m.UnitCost.Value <= 0m))
                return (0m, "ثمنُ المادةِ غيرُ مُدوَّنٍ فلا يُختلَعُ رقمٌ للدفترِ", null);

            var amount = 0m;
            var notes = new List<string>();
            foreach (var group in movements.GroupBy(m => GoodsPricing.Effective(m.CostCurrency)))
            {
                var raw = group.Sum(m => m.Quantity * m.UnitCost.Value);
                if (string.Equals(group.Key, InvoiceCurrency.Base, StringComparison.Ordinal))
                {
                    // بطاقةٌ ليريّةٌ (أو قديمةٌ لا عملةَ لَها) رقمُها رقمُ الدفترِ: ضربُها
                    // في سعرِ اليومِ يُضاعِفُ ما هوَ ليرةٌ أصلاً.
                    amount += InvoiceCurrency.Round(raw);
                    continue;
                }

                var rate = await DocumentedRateAsync(group.Key, DateTime.Now);
                if (rate == null)
                    return (0m, $"ثمنُ الحركةِ بـ{InvoiceCurrency.Label(group.Key)} ولا سعرَ صرفٍ موثَّقاً " +
                        "بتاريخِهِ ومصدرِهِ يُترجمُهُ، فلا ليرةَ تُختلَعُ للدفترِ", null);

                amount += GoodsPricing.ToBase(raw, group.Key, rate.Rate);
                notes.Add($"بسعرِ {rate.Rate:0.####} ليرةً لكلِّ {InvoiceCurrency.Label(group.Key)} " +
                    $"بتاريخِ {rate.EffectiveDate:yyyy/MM/dd} ومصدرِهِ «{rate.Source.Trim()}»");
            }

            amount = InvoiceCurrency.Round(amount);
            if (amount <= 0m)
                return (0m, "لا قيمةَ للفروقةِ، فلا قيدَ بصفرٍ", null);

            return (amount, null, notes.Count == 0 ? null : " — " + string.Join("، ", notes));
        }

        /// <summary>صفٌّ في سجلِّ الأسعارِ يصلحُ شاهداً: رقمٌ موجبٌ وتاريخٌ ماضٍ ويدٌ سمَّت
        /// مصدرَها. الصفرُ ليسَ سعراً، والمستقبلُ ليسَ سوقاً، والمصدرُ المجهولُ ليسَ مصدراً.</summary>
        private async Task<ExchangeRate> DocumentedRateAsync(string currency, DateTime moment)
        {
            var endOfDay = moment.Date.AddDays(1);
            return await _context.ExchangeRates.AsNoTracking()
                .Where(r => r.Currency == currency && r.EffectiveDate < endOfDay && r.Rate > 0m
                    && r.Source != null && r.Source.Trim() != "")
                .OrderByDescending(r => r.EffectiveDate)
                .FirstOrDefaultAsync();
        }

        /// <summary>بيانُ القيدِ عمودٌ بثلاثمئةِ حرفٍ: البطاقةُ قد تحملُ اسماً بطولِ سطرينِ،
        /// والقطعُ من آخرِ السطرِ يُلغي الشاهدَ الذي جُعلَ السطرُ لأجلِهِ، فيُقطَعُ الرأسُ
        /// ويبقى سعرُ الصرفِ بذيلِهِ.</summary>
        private static string LedgerLine(string head, string tail)
        {
            var note = tail ?? "";
            var line = head + note;
            if (line.Length <= LedgerDescriptionLimit) return line;
            var room = Math.Max(0, LedgerDescriptionLimit - note.Length - 1);
            return head[..room] + "…" + note;
        }

        private static string NameTheGap(bool hasMovements, StockSettlementLineDto row)
        {
            // رفٌّ بكمّيَةٍ لا حركةَ حولَهُ: الرقمُ جاؤُ من خارجِ الدفترِ، فلا تسويةٌ تشرحُهُ
            // ولا رقمُ البطاقةِ شاهدٌ عليهِ — وهوَ أخطرُ ما في اللوحةِ لأنَّ صفْرَ الفرقِ يُنسِيهِ.
            if (!hasMovements && row.ShelfQuantity != 0m) return "رفٌّ لا سجلَّ لهُ";
            if (row.CountedQuantity == null)
                return row.ShelfLedgerGap != 0m ? "لا ورقةَ، والرفُّ لا يُنتِجُهُ السجلُّ" : "لا ورقةَ جردٍ";
            if (row.UnattributedImport) return UnattributedImportCause;
            if (row.ShelfLedgerGap != 0m && row.SheetLedgerGap != 0m)
                return "الرفُّ والورقةُ والسجلُّ ثلاثةُ أرقامٍ";
            if (row.ShelfLedgerGap != 0m) return "الرفُّ لا يُنتِجُهُ السجلُّ";
            if (row.SheetLedgerGap != 0m) return "الورقةُ لا تُطابِقُ دفترَ مساءِها";
            return "لا فروقةَ";
        }

        /// <summary>حركاتٌ تُصحِّحُ الدفترَ لا تُحرِّكُ بضاعةً: تسويةُ جردٍ وترميمُ انحرافٍ.
        /// من عدَّها حركةً بعدَ الورقةِ بقيَ السطرُ مفتوحًا بعدَ أنْ أُغلِقَ بيدٍ، ومن عدَّ
        /// المبيعاتِ تصحيحًا أسقطَ فروقةً حقيقيةً بصفرٍ. و«CardAdjust» هنا معَ «Adjust»
        /// لا بعدَها: تسويةُ بطاقةِ الموادِ تصحيحٌ دفتريٌّ بلا قيدٍ، فاستثناءُها من
        /// هذهِ القائمةِ يجعلُ كلَّ تعديلٍ يدويٍّ سابقاً حركةً «بعدَ الورقةِ» ويقلبُ المطابقةَ.</summary>
        private static bool IsCorrection(string referenceType) =>
            referenceType == "Adjust" || referenceType == "CardAdjust" || referenceType == "Reconcile";

        private static decimal SignedSum(IEnumerable<MovementSlice> rows) =>
            rows == null ? 0m : rows.Sum(x => x.Direction == "Out" ? -x.Quantity : x.Quantity);

        private sealed record MovementSlice(int ProductId, int WarehouseId, string Direction, decimal Quantity,
            DateTime Date, string ReferenceType, int? ReferenceId);

        private sealed record CountedSlice(int ProductId, int WarehouseId, decimal Quantity,
            DateTime CountDate, string DocumentNumber, int DocumentId);
    }
}
