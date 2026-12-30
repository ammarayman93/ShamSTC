using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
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
        private readonly BranchScopeService _branches;

        public StockCountService(AppDbContext context, AuditService audit, BranchScopeService branches)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
        }

        /// <summary>
        /// الرفوفُ التي يقرَأُها هذا النطاقُ: null تعني لا تضييقَ، فيبقى المالكُ واليدُ
        /// النظاميّةُ تقرأَانِ الدفترَ كلَّهُ كما كانَ. رفٌّ لا مركزَ لهُ رفٌّ للشركةِ
        /// كلِّها، فلا يُنزَعُ من عاملٍ لأنَّهُ لم يُنسَبْ إلى أحدٍ.
        /// </summary>
        private async Task<HashSet<int>?> VisibleWarehouseIdsAsync(BranchScope scope)
        {
            var ids = await _branches.VisibleWarehouseIdsAsync(scope);
            return ids == null ? null : ids.ToHashSet();
        }

        /// <summary>
        /// الحارسُ يُسمّي الرفَّ الذي رُفِضَ: «مستودعُ «الرئيسي» ليسَ ضمنَ مراكزِك» جملةٌ
        /// يعرفُ قارئُها أيَّ رفٍّ عنى، لا رقمُ صفٍّ في صفحةِ خطأٍ. الورقةُ لا تُقرَأُ ولا
        /// تُوقَّعُ ولا تُنسَبُ على رفٍّ خارجَ النطاقِ — القراءةُ هنا تسريبٌ كما الكتابةُ.
        /// </summary>
        private async Task EnsureWarehouseVisibleAsync(BranchScope scope, int warehouseId, string what)
        {
            if (scope == null || scope.Unrestricted) return;
            var branchId = await _context.Warehouses.AsNoTracking()
                .Where(w => w.Id == warehouseId).Select(w => w.BranchId).FirstOrDefaultAsync();
            _branches.EnsureAssetVisible(scope, branchId, what);
        }

        /// <summary>
        /// قراءةٌ لا تكتبُ شيئاً: ما عُدَّ من مصدرِ الاستيرادِ، وهل يوافقُهُ الرفُّ، وهل لهُ ثمنٌ.
        /// السطرُ غيرُ المُفسَّرِ يبقى مرفوضاً بسببً مسمّى، لأنَّ «رصيدٌ لا يُدرى من أينَ» خطرٌ
        /// لا يُزالُ باعتمادِهِ، ويُمسي رقماً في الميزانِ لا يجرؤُ أحدٌ على سؤالِهِ.
        /// </summary>
        public async Task<StockCountDraftDto> AnalyzeBaselineAsync(DateTime countDate, string sourceReference)
        {
            // النطاقُ يُقرَأُ قبلَ الدفترِ: ورقةٌ تُعرِضُ رفوفَ فرعٍ آخرَ تسريبٌ قبلَ أن تكونَ
            // خطؤُ كتابةٍ، ومن وقَّعَها ظنَّنَ في الميزانِ عدًّا لم يقفْ عليهِ صاحبُهُ.
            var scope = await _branches.CurrentAsync();
            var visible = await VisibleWarehouseIdsAsync(scope);

            // قراءةٌ واحدةٌ للسجلِّ ثمَّ تجميعٌ في الذاكرةِ: سؤالُ كلِّ مجموعةٍ على حدةٍ كانَ
            // مئتي استعلامٍ في شاشةٍ تُفتَحُ للمراجعةِ لا للكتابةِ.
            var ledger = (await _context.MaterialMovements.AsNoTracking()
                .Select(m => new MovementRow(m.ProductId, m.WarehouseId, m.Direction, m.Quantity,
                    m.ReferenceType, m.ReferenceId, m.SourceLineId))
                .ToListAsync())
                .ToLookup(m => (m.ProductId, m.WarehouseId));

            var shelfRows = await _context.ProductStocks.AsNoTracking().ToListAsync();
            if (visible != null)
                shelfRows = shelfRows.Where(s => visible.Contains(s.WarehouseId)).ToList();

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
                if (visible != null && !visible.Contains(group.key.WarehouseId)) continue;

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
            draft.UncountedLines = draft.Lines.Count(l => l.CountedQuantity == null);
            draft.TotalUnits = draft.Lines.Sum(l => l.CountedQuantity ?? 0m);
            return draft;
        }

        /// <summary>
        /// عددُ الملفِّ يُعايَنُ ولا يُصدَّقُ: الكمّيَةُ تُؤخَذُ من ورقةِ العدِّ، والشهادةُ
        /// تُقرَأُ من الدفترِ. سطرٌ في الملفِّ لا رفَّ لهُ حركةُ استيرادٍ يُعلَنُ ولا يُختلَعُ
        /// لهُ سطرٌ، لأنَّ رصيدًا بلا مصدرٍ هوَ السؤالُ الذي جاءَ الجردُ ليجيبَ عنهُ لا
        /// ليدخلَ الميزانَ. لا كتابةَ هنا: المُخرَجُ مسودَةٌ يوقِّعُها بشرٌ بعدَ أن يقرَأَها.
        /// </summary>
        public async Task<StockCountDraftDto> ApplySheetAsync(DateTime countDate, string sourceReference,
            StockCountSheet sheet)
        {
            var draft = await AnalyzeBaselineAsync(countDate, sourceReference);
            if (sheet == null) return draft;

            foreach (var note in sheet.Notes) AddNote(draft, note);

            var byCode = draft.Lines
                .Where(l => !string.IsNullOrWhiteSpace(l.Code))
                .GroupBy(l => l.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in sheet.Rows)
            {
                var code = (row.Code ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(row.Error))
                {
                    AddNote(draft, $"سطرُ {row.Row}: {row.Error}");
                    continue;
                }
                if (!seen.Add(code))
                {
                    AddNote(draft, $"سطرُ {row.Row}: الرمزُ «{code}» مرّتينِ في الورقةِ — " +
                        "الأولُ يُقرَأُ وثانيهُ لا يُجمَعُ معهُ، فضعفُ رفٍّ رقمٌ لا عددانِ.");
                    continue;
                }
                if (!byCode.TryGetValue(code, out var matches))
                {
                    AddNote(draft, $"سطرُ {row.Row}: «{code}» لا رفَّ لهُ حركةُ استيرادٍ في الدفترِ — " +
                        "عددٌ بلا شاهدٍ لا يدخلُ الورقةَ، فإمّا أن تُصحَّحَ الكتابةُ وإمّا أن تُثبَتَ المادةُ أولًا.");
                    continue;
                }
                if (row.Quantity < 0m)
                {
                    AddNote(draft, $"سطرُ {row.Row}: كمّيَةٌ سالبةٌ على «{code}» — الرفُّ لا يُعَدُّ دونَ صفرٍ.");
                    continue;
                }

                var target = matches.Count == 1 ? matches[0] : MatchWarehouse(matches, row.WarehouseName);
                if (target == null)
                {
                    AddNote(draft, $"سطرُ {row.Row}: «{code}» في {matches.Count} رفوفٍ والمستودعُ غيرُ مسمّى " +
                        "في الورقةِ — لا يُقسَمُ عددٌ على رفّينِ.");
                    continue;
                }

                target.CountedQuantity = row.Quantity;
                draft.FileApplied++;
            }

            draft.FileRows = sheet.Rows.Count;
            draft.UncountedLines = draft.Lines.Count(l => l.CountedQuantity == null);
            draft.TotalUnits = draft.Lines.Sum(l => l.CountedQuantity ?? 0m);
            return draft;
        }

        /// <summary>الرفُّ يُسمّى باسمِهِ أو ببعضِهِ: «المستودع الرئيسي» و«الرئيسي» رفٌّ واحدٌ،
        /// فإنْ بقيَ السطرُ مبهمًا رُجِعَ إلى صاحبِهِ لا إلى تخمينٍ.</summary>
        private static StockCountDraftLineDto MatchWarehouse(List<StockCountDraftLineDto> matches,
            string warehouseName)
        {
            var wanted = (warehouseName ?? "").Trim();
            if (wanted.Length == 0) return null;
            var hit = matches.FirstOrDefault(l => string.Equals((l.WarehouseName ?? "").Trim(), wanted,
                StringComparison.OrdinalIgnoreCase));
            return hit ?? matches.FirstOrDefault(l => (l.WarehouseName ?? "")
                .Contains(wanted, StringComparison.OrdinalIgnoreCase));
        }

        private const int MaxFileNotes = 40;

        private static void AddNote(StockCountDraftDto draft, string text)
        {
            if (draft.FileNotes.Count >= MaxFileNotes)
            {
                if (draft.FileNotes.Count == MaxFileNotes)
                    draft.FileNotes.Add("الورقةُ أطولُ من أن تُعرَضَ كلُّ ملاحظاتِها؛ ما سُجِّلَ من أسطرٍ موثَّقٌ.");
                return;
            }
            draft.FileNotes.Add(text);
        }

        /// <summary>
        /// اعتمادُ الورقةِ: سطورٌ مُفسَّرةُ المصدرِ فقط، وربطٌ بحركةٍ لم يكن لها صاحبٌ.
        /// الرفضُ لا التجاهلُ: سطرٌ واحدٌ بلا شاهدٍ يمنعُ الورقةَ كلَّها، لأنَّ نصفَ تسويةٍ
        /// معتمدةٍ أخطرُ من تسويةٍ معلَّقةٍ — الأولُ يدخلُ الميزانَ والثانيةُ تدخلُ السؤالَ.
        ///
        /// الشهادةُ تُعادُ قراءتُها من السجلِّ هنا، ولا تُؤخَذُ من المُرسَلِ: لو صدَّقَ
        /// المحرِّكُ «سطورٌ بلا مصدرٍ: صفرٌ» الذي كتبَهُ المتصفّحُ لانقلبَ الحاجزُ بابًا،
        /// ودخلَ الميزانَ رصيدٌ لم يَرَهُ أحدٌ. الرقمُ الذي يقبلُ التعديلَ هوَ العدُّ وحدَهُ.
        /// </summary>
        public async Task<int> ApproveBaselineAsync(StockCountDraftDto draft, int? userId)
        {
            if (draft == null) throw new ArgumentNullException(nameof(draft));
            if (draft.Lines.Count == 0)
                throw new Exception("لا سطرَ في ورقةِ الجردِ — لا رصيدٌ يُعتمَدُ بلا كمّيَةٍ.");
            if (draft.CountDate.Date > DateTime.Today)
                throw new Exception("لا تُعتمَدُ ورقةُ جردٍ بتاريخِ عدٍّ لم يأتِ بعدُ.");
            if (string.IsNullOrWhiteSpace(draft.SourceReference))
                throw new Exception("لا تُعتمَدُ ورقةٌ بلا مصدرٍ يُسمِّي الرقمَ: ملفٌ أو نسخةٌ احتياطيةٌ أو ورقةٌ موقَّعةٌ.");

            var witnessed = await AnalyzeBaselineAsync(draft.CountDate, draft.SourceReference.Trim());
            if (witnessed.UnverifiedLines > 0)
                throw new Exception($"لا تُعتمَدُ ورقةٌ وفيها {witnessed.UnverifiedLines} سطراً بلا مصدرٍ مُفسَّرٍ.");

            var byKey = new Dictionary<(int, int), StockCountDraftLineDto>();
            foreach (var line in witnessed.Lines)
                byKey[(line.ProductId, line.WarehouseId)] = line;

            // «لم تُعَدَّ» حالةٌ مسمّاةٌ لا صفرٌ بالنقلِ: سطرٌ تُرِكَ بلا رقمٍ لا يدخلُ الورقةَ
            // ويبقى رفًّا بلا شاهدٍ في عدادِ السؤالِ، أمّا صفرٌ كُتِبَت عليهُ يدٌ فرفٌّ أُفرِغَ
            // فعلاً. والفارقُ بينَهما حركةُ صادرٍ كاملةٌ في الدفترِ، فلا يُقرَّرُ بخلوِّ خانةٍ.
            var seen = new HashSet<(int, int)>();
            var uncounted = 0;
            var scope = await _branches.CurrentAsync();
            foreach (var line in draft.Lines)
            {
                if (!seen.Add((line.ProductId, line.WarehouseId)))
                    throw new Exception("سطرانِ لمادةٍ واحدةٍ في رفٍّ واحدٍ: رصيدٌ يُعتمَدُ مرّتينِ في ورقةٍ واحدةٍ.");
                // الرفُّ خارجَ النطاقِ لا يُوقَّعُ عليهِ ولا يُبلَغُ عنهُ «لا حركةَ استيرادٍ»:
                // الحارسُ يُسمّي السببَ، والمنفَذُ يردُّهُ 403 لا طلبًا مرفوضًا.
                await EnsureWarehouseVisibleAsync(scope, line.WarehouseId,
                    $"مستودعُ السطرِ «{line.Name}»");
                if (!byKey.TryGetValue((line.ProductId, line.WarehouseId), out var origin))
                    throw new Exception($"لا حركةَ استيرادٍ لـ«{line.Name}» في هذا الرفِّ تُنسَبُ إليهِ الورقةُ — " +
                        "رصيدٌ لا مصدرَ لهُ لا يُعتمَدُ.");
                if (line.CountedQuantity == null)
                {
                    uncounted++;
                    continue;
                }
                if (line.CountedQuantity < 0m)
                    throw new Exception($"لا كمّيَةَ عدٍّ سالبةً على «{line.Name}» — الرفُّ لا يُعَدُّ بأقلَّ من صفرٍ.");
            }

            var counted = draft.Lines.Where(l => l.CountedQuantity != null).ToList();
            if (counted.Count == 0)
                throw new Exception("لا سطرَ مَعْدودَ في الورقةِ: لا تُوقَّعُ ورقةٌ كلُّ أسطرِها بلا رقمٍ — " +
                    "فإمّا عددٌ تقرأُهُ يدُكَ وإمّا صفرٌ تقصدُهُ.");

            var unpriced = counted.Count(l => byKey[(l.ProductId, l.WarehouseId)].CostSource != "Card");
            var totalUnits = counted.Sum(l => l.CountedQuantity.Value);
            var document = new StockCountDocument
            {
                DocumentNumber = $"CNT-{draft.CountDate:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                CountDate = draft.CountDate.Date,
                EnteredAt = DateTime.Now,
                Scope = BaselineScope,
                SourceReference = draft.SourceReference.Trim(),
                Status = "Approved",
                ApprovedBy = userId,
                ApprovedAt = DateTime.Now,
                Notes = $"سطورٌ مَعْدودةٌ: {counted.Count}، وحداتٌ: {totalUnits}، " +
                        $"بلا ثمنٍ مدوَّنٍ: {unpriced}، سطورٌ تُرِكَت بلا عددٍ: {uncounted}",
            };
            _context.StockCountDocuments.Add(document);
            await _context.SaveChangesAsync();

            foreach (var line in counted)
            {
                // الثمنُ من البطاقةِ ساعةَ الاعتمادِ لا من الطلبِ: رقمُ وحدةٍ جاؤُ في
                // الجسدِ المُرسَلِ يزيِّنُ الميزانَ بشاهدٍ لا يملكُهُ أحدٌ.
                var origin = byKey[(line.ProductId, line.WarehouseId)];
                _context.StockCountLines.Add(new StockCountLine
                {
                    StockCountDocumentId = document.Id,
                    ProductId = line.ProductId,
                    WarehouseId = line.WarehouseId,
                    Quantity = line.CountedQuantity.Value,
                    UnitCost = origin.UnitCost,
                    CostSource = origin.CostSource,
                    SourceVerified = origin.SourceVerified,
                });
            }
            await _context.SaveChangesAsync();

            // حركةُ سطرٍ تُرِكَ بلا عددٍ لا تُنسَبُ: شهادتُها بقيَت في عدادِ المستوردِ
            // غيرِ المفسَّرِ، تقرَأُها شاشةُ المطابقةِ سؤالاً لا رصيدًا موقَّعًا.
            var linked = await AttributeMovementsAsync(document.Id, counted.Select(l => (l.ProductId, l.WarehouseId)).ToList());

            await _audit.Log("StockCountApproved", "StockCountDocument", document.Id,
                $"ورقةُ جردٍ {document.DocumentNumber} بتاريخِ عدٍّ {draft.CountDate:yyyy-MM-dd}: " +
                $"{counted.Count} سطراً و{linked} حركةً منسوبةً، مصدرُها {document.SourceReference}. " +
                $"دقَّقَها المحرِّكُ من السجلِّ لا من الطلبِ ({witnessed.Lines.Count} سطراً مُفسَّرًا). " +
                (uncounted > 0 ? $"تُرِكَ {uncounted} سطراً بلا عددٍ فلا رفَّ لهُ ولا شهادةَ." : ""));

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

            // فكُّ النسبةِ كتابةٌ في دفترِ فرعٍ: من لا يقرَأُ رفَّ السطرِ لا يردُّ نسبتَهُ،
            // وإلا كانَ الحجابُ في القراءةِ وبابٌ مفتوحٌ في التراجعِ.
            var scope = await _branches.CurrentAsync();
            foreach (var warehouseId in document.Lines.Select(l => l.WarehouseId).Distinct())
                await EnsureWarehouseVisibleAsync(scope, warehouseId,
                    $"مستودعُ سطرٍ في ورقةِ الجردِ {document.DocumentNumber}");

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

            // سؤالُ الرصيدِ دفترٌ كاملٌ بحركاتِهِ لا رقمٌ وحدهُ: رفٌّ خارجَ النطاقِ يُعرَضُ
            // مسارُهُ كلُّهُ، فالقراءةُ هنا تسريبٌ كما الكتابةُ هناك.
            await EnsureWarehouseVisibleAsync(await _branches.CurrentAsync(), warehouseId,
                "المستودعُ المطلوبُ");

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
            var scope = await _branches.CurrentAsync();
            var visible = await VisibleWarehouseIdsAsync(scope);

            var stocks = await _context.ProductStocks.AsNoTracking()
                .Where(s => s.Quantity != 0)
                .ToListAsync();
            if (visible != null)
                stocks = stocks.Where(s => visible.Contains(s.WarehouseId)).ToList();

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
