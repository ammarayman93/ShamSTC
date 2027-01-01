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
    /// تصفية العُهد: نقدُ مركزٍ أو عهدةُ موظّف يعود إلى الصندوق الرئيسي كعمليةٍ واحدة
    /// لها رقمٌ وحالة، لا كحركةٍ مجهولة في دفتر الصندوق.
    ///
    /// ما لا يُستنتج من الكود:
    /// <list type="bullet">
    /// <item>مسارُ المال واحد — الحركةُ والقيدة تُكتبان عبر CashBoxService.TransferPairAsync
    /// لا هنا، فالتحويلُ والتصفية لا ينفصلان عند أول إصلاح للحواجز.</item>
    /// <item>التصفيةُ جزئية بجواب: يُقبل أي مبلغ ≤ رصيد الصندوق وتُعاد كرّات، لأن
    /// «رصيد الفرع» ليس ما في الصندوق — يبقى للمركز فواتير ومخزون بعد التصفية.</item>
    /// <item>التراجعُ لا يمحو الصف: يحرّك المال عكساً ويرحّل القيد المرآة، ويُبقي
    /// الاسمَ والتاريخ شاهدَين على الوصل الملغى.</item>
    /// </list>
    /// </summary>
    public class SettlementService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cash;
        private readonly BranchScopeService _branches;
        private readonly ILogger<SettlementService> _logger;

        private static readonly HashSet<string> Methods =
            new(StringComparer.OrdinalIgnoreCase) { "Cash", "Bank", "Wire" };

        public SettlementService(AppDbContext context, CashBoxService cash,
            BranchScopeService branches, ILogger<SettlementService> logger)
        {
            _context = context;
            _cash = cash;
            _branches = branches;
            _logger = logger;
        }

        /// <summary>
        /// يدٌ تحملُ رمزَ التجاوزِ الصريحِ، لا اسماً في عمودِ الدورِ. التراجعُ عن سندٍ
        /// يحرّكُ عكسَ تصفيةٍ في عهدةِ غيرِ الطالبِ، و«اعتمادُ التسوياتِ والتراجعُ عنها»
        /// («settlements.manage») وعدٌ على السندِ لا وكالةٌ في جيبِ زميلٍ: الرمزُ الثاني
        /// («cashboxes.custody.override») هو الوكالةُ، يُرى في شاشةِ الأدوارِ ويُسحَبُ منها.
        /// عامٌّ لأنَّ المتحكِّمَ يسألُهُ قبلَ أن يندُدَ، فيردَّ 403 بالرمزِ المسمّى لا 400
        /// يظنُّ معها الموظفُ أنَّ المبلغَ الذي كتبَهُ خاطئٌ.
        /// </summary>
        public Task<bool> MayOverrideCustodyAsync(int? userId) =>
            _cash.MayOverrideCustodyAsync(userId);

        // ==================== القراءة ====================

        /// <summary>
        /// ما الذي يمكن تصفيته الآن وإلى أين. الشاشةُ لا تخمِن الصندوق الرئيسي ولا
        /// ترصد العهدة الفارغة: يُعرض صندوقٌ له مركز أو حاملٌ فقط، وبرصيدٍ فوق صفر.
        /// </summary>
        public async Task<object> OptionsAsync()
        {
            var scope = await _branches.CurrentAsync();
            var visible = await _branches.VisibleCashBoxIdsAsync(scope);

            var boxes = await _context.CashBoxes.AsNoTracking()
                .OrderBy(b => b.Id)
                .Select(b => new { b.Id, b.Code, b.Name, b.Balance, b.Currency, b.IsActive, b.IsMain, b.BranchId, b.CustodianUserId })
                .ToListAsync();

            var userIds = boxes.Where(b => b.CustodianUserId != null)
                .Select(b => b.CustodianUserId.Value).Distinct().ToList();
            var names = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);

            var branchNames = await _branches.NamesAsync(
                boxes.Where(b => b.BranchId != null).Select(b => b.BranchId.Value));

            var pool = visible == null ? boxes : boxes.Where(b => visible.Contains(b.Id)).ToList();
            var main = pool.FirstOrDefault(b => b.IsMain && b.IsActive)
                       ?? boxes.FirstOrDefault(b => b.IsMain && b.IsActive);

            var settledBy = await SettledSumsAsync(null);
            var poolIds = pool.Select(b => b.Id).ToList();
            var pendingBoxIds = (await _context.BranchSettlements.AsNoTracking()
                    .Where(s => s.Status == "Pending" && poolIds.Contains(s.FromCashBoxId))
                    .Select(s => s.FromCashBoxId)
                    .ToListAsync())
                .ToHashSet();
            // التصفيةُ تحويلٌ بين الصندوق وصندوق الشركة: بعملتين لا يمرّ، فصندوقٌ
            // دولارٌ لا يُصفّى في جيبٍ ليرِيّ — الشاشة تُريه لا يُصفّى وسببُه ظاهر.
            var mainCurrency = main == null ? null : InvoiceCurrency.Normalize(main.Currency);

            var rows = pool
                .Where(b => b.IsActive && !b.IsMain && (b.BranchId != null || b.CustodianUserId != null))
                .Select(b =>
                {
                    // السببُ يُحسبُ حيث تُحسبُ الأهليةُ لا في الشاشة: زرٌّ يُعطَّلُ بلا
                    // عبارةٍ يترك الموظفَ يظنُّ أنَّ نظامَهُ معطوبٌ وهو ينتظر سلفةً.
                    var boxCurrency = InvoiceCurrency.Normalize(b.Currency);
                    string why = null;
                    if (b.Balance <= 0m)
                        why = "رصيدُ الصندوق صفرٌ — لا شيء ليُصفّى؛ تُقبَضُ سلفةٌ أو دفعةٌ أولاً";
                    else if (mainCurrency == null)
                        why = "لا صندوق رئيسي نشط — التصفيةُ تحتاج وجهةً تُقبل فيها";
                    else if (boxCurrency != mainCurrency)
                        why = $"عملتُهُ {boxCurrency} لا تدخلُ صندوقاً رئيسياً بـ{mainCurrency}";
                    else if (pendingBoxIds.Contains(b.Id))
                        why = "له سندُ تفريغٍ معلَّقٌ — انتظر عدَّ المحاسب واعتمادَه أو رفضَه";
                    return new
                    {
                        b.Id,
                        b.Code,
                        b.Name,
                        b.Balance,
                        b.Currency,
                        b.BranchId,
                        BranchName = b.BranchId != null ? branchNames.GetValueOrDefault(b.BranchId.Value) : null,
                        b.CustodianUserId,
                        CustodianName = b.CustodianUserId != null ? names.GetValueOrDefault(b.CustodianUserId.Value) : null,
                        Kind = b.CustodianUserId != null ? "Custodian" : "Branch",
                        Settled = settledBy.GetValueOrDefault(b.Id),
                        HasPending = pendingBoxIds.Contains(b.Id),
                        Settlable = why == null,
                        SettlableReason = why
                    };
                })
                .OrderBy(r => r.Kind).ThenBy(r => r.Name)
                .ToList();

            var anySettlable = rows.Any(r => r.Settlable);
            var blocked = rows.FirstOrDefault(r => !r.Settlable);
            return new
            {
                mainBox = main == null ? null : new { main.Id, main.Code, main.Name, main.Balance, main.Currency },
                boxes = rows,
                branches = await _branches.OptionsAsync(scope),
                pendingCount = pendingBoxIds.Count,
                canSettle = main != null && anySettlable,
                reason = main == null
                    ? "لا صندوق رئيسي نشط — حدّد صندوق الشركة الرئيسي قبل التصفية"
                    : rows.Count == 0
                        ? "لا صناديق مراكز ولا عُهد موظفين بعد"
                        : !anySettlable && blocked != null
                            ? "لا صندوقَ في نطاقِكَ قابلٌ للتصفية الآن — مثالٌ: «" + blocked.Name + "» " + blocked.SettlableReason
                            : null
            };
        }

        public async Task<object> ListAsync(int? branchId, int? custodianUserId, string status,
            DateTime? from, DateTime? to, int page = 1, int pageSize = 25)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 25;

            var scope = await _branches.CurrentAsync();
            if (!IsSupervisorScope(scope))
                _branches.EnsureFilter(scope, branchId, "المركز");
            var supervisor = IsSupervisorScope(scope);
            if (custodianUserId != null && !supervisor && custodianUserId.Value != scope.UserId)
                throw new BranchScopeException("عهدةُ هذا الموظّف خارج نطاقك — يرى الموظف صندوقه وحده");

            var visible = await _branches.VisibleCashBoxIdsAsync(scope);

            var q = _context.BranchSettlements.AsNoTracking();
            if (branchId != null) q = q.Where(s => s.BranchId == branchId);
            if (custodianUserId != null) q = q.Where(s => s.CustodianUserId == custodianUserId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (from != null) q = q.Where(s => s.Date >= from.Value.Date);
            if (to != null)
            {
                var end = to.Value.Date.AddDays(1).AddTicks(-1);
                q = q.Where(s => s.Date <= end);
            }
            // التصفيةُ بالـ id لا تردع النظر في دفاتر الجار: الصفُّ يُرى بمَخرجِه، لا
            // بادّعاءٍ في الطلب. ووجهةُ المالِ ليست سبباً للرؤية — كلُّ تصفيةٍ تنتهي
            // في الصندوق المشترك للشركة، فلو عُدَّ الطرفان لقرأ كلُّ مركزٍ تصفياتِ غيره.
            if (visible != null)
            {
                if (scope.Unrestricted)
                {
                    // موظّفٌ بنطاقٍ مفتوح يقرأ تصفيات الشركة كلها، أما سندات العهدة
                    // فلا يرى منها إلا ما انطلق من صندوقٍ يملك رؤيته.
                    q = q.Where(s => s.Kind != "Custodian" || visible.Contains(s.FromCashBoxId));
                }
                else
                {
                    var ids = scope.BranchIds;
                    q = q.Where(s => (s.Kind != "Custodian" && s.BranchId != null && ids.Contains(s.BranchId.Value))
                                     || visible.Contains(s.FromCashBoxId));
                }
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
                .Skip(Paging.Offset(page, pageSize)).Take(pageSize).ToListAsync();

            return new { items = await MapAsync(rows), total, page, pageSize };
        }

        /// <summary>
        /// كشفُ مركز: ماذا في صناديقه الآن، كم صُفّي منه، وكم بقي في الأيدي. الأرقامُ
        /// تُحسب من الصناديق لا من الطلب، فمن يرى مركزاً يرى ماليّتَه كلها لا ما اختاره.
        /// </summary>
        public async Task<object> StatementAsync(int branchId, DateTime? from, DateTime? to)
        {
            var scope = await _branches.CurrentAsync();
            if (!IsSupervisorScope(scope))
                _branches.EnsureVisible(scope, branchId, "المركز");

            // عُهدُ موظّفي المركز تُرى في كشفه: الصندوق في يد حامله لا في فرعِه،
            // والكشفُ بلا عهدةِ موظّفيه كشفٌ ناقص عن مالٍ موجود.
            var centerStaff = await _context.Users.AsNoTracking()
                .Where(u => u.BranchId == branchId).Select(u => u.Id).ToListAsync();

            var boxesRaw = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.BranchId == branchId ||
                            (b.BranchId == null && b.CustodianUserId != null &&
                             centerStaff.Contains(b.CustodianUserId.Value)))
                .OrderBy(b => b.Name)
                .Select(b => new { b.Id, b.Code, b.Name, b.Balance, b.Currency, b.IsMain, b.BranchId, b.CustodianUserId })
                .ToListAsync();
            // عهدةُ الزميل لا تظهر في كشف المركز إلا لمشرف: الموظف يرى صندوقه وحده.
            var boxes = boxesRaw
                .Where(b => BranchScopeService.SeesAsset(scope, b.BranchId, b.CustodianUserId))
                .ToList();

            var ids = boxes.Select(b => b.Id).ToList();

            var sums = await _context.CashBoxTransactions.AsNoTracking()
                .Where(t => ids.Contains(t.CashBoxId))
                .GroupBy(t => t.CashBoxId)
                .Select(g => new
                {
                    CashBoxId = g.Key,
                    In = g.Where(t => t.Direction == "In" && t.ReferenceType != "Transfer"
                                      && t.ReferenceType != "Settlement").Sum(t => (decimal?)t.Amount) ?? 0m,
                    Out = g.Where(t => t.Direction == "Out" && t.ReferenceType != "Transfer"
                                       && t.ReferenceType != "Settlement").Sum(t => (decimal?)t.Amount) ?? 0m
                })
                .ToListAsync();

            var settledBy = await SettledSumsAsync(branchId);

            var q = _context.BranchSettlements.AsNoTracking().Where(s => s.BranchId == branchId);
            if (!IsSupervisorScope(scope))
            {
                var visibleBoxIds = ids;
                q = q.Where(s => s.Kind != "Custodian" || visibleBoxIds.Contains(s.FromCashBoxId));
            }
            if (from != null) q = q.Where(s => s.Date >= from.Value.Date);
            if (to != null)
            {
                var end = to.Value.Date.AddDays(1).AddTicks(-1);
                q = q.Where(s => s.Date <= end);
            }
            var settlements = await q.OrderByDescending(s => s.Date).ToListAsync();

            var userIds = boxes.Where(b => b.CustodianUserId != null)
                .Select(b => b.CustodianUserId.Value).Distinct().ToList();
            var names = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);

            var currencyOf = boxes.GroupBy(b => b.Id)
                .ToDictionary(g => g.Key, g => InvoiceCurrency.Normalize(g.First().Currency));

            return new
            {
                branch = (await _branches.NamesAsync(new List<int> { branchId })).GetValueOrDefault(branchId),
                branchId,
                period = new
                {
                    from = from?.Date ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
                    to = to?.Date ?? DateTime.Today
                },
                boxes = boxes.Select(b =>
                {
                    var s = sums.FirstOrDefault(x => x.CashBoxId == b.Id);
                    return new
                    {
                        b.Id,
                        b.Code,
                        b.Name,
                        b.IsMain,
                        b.CustodianUserId,
                        CustodianName = b.CustodianUserId != null ? names.GetValueOrDefault(b.CustodianUserId.Value) : null,
                        b.Balance,
                        b.Currency,
                        Collected = s?.In ?? 0m,
                        PaidOut = s?.Out ?? 0m,
                        Settled = settledBy.GetValueOrDefault(b.Id)
                    };
                }).ToList(),
                // رقمٌ واحدٌ يجمع الليرةَ والدولارَ لا يصدّقه ميزان: كلُ عملةٍ تُجمَع
                // وحدها وتُعرَض وحدها، والصندوقُ بلا عملةٍ محفوظةٍ ليرةٌ كبقيةِ الدفاتر.
                totals = new
                {
                    inBoxes = ByCurrency(boxes.Select(b => (b.Currency, b.Balance))),
                    settled = ByCurrency(settlements.Where(x => x.Status == "Settled")
                        .Select(x => (currencyOf.GetValueOrDefault(x.FromCashBoxId), x.Amount))),
                    reverted = ByCurrency(settlements.Where(x => x.Status == "Reverted")
                        .Select(x => (currencyOf.GetValueOrDefault(x.FromCashBoxId), x.Amount)))
                },
                settlements = await MapAsync(settlements)
            };
        }

        // ==================== الكتابة ====================

        /// <summary>
        /// تصفيةٌ كاملة أو جزئية: سطرُ التصفية وحركتَا الصندوق في معاملةٍ واحدة، ثم
        /// القيدُ بعد الالتزام كبقية مسار المال. الرفضُ هنا لا يحرّك ليرة: الحواجزُ
        /// كلها قبل أول SaveChanges.
        /// </summary>
        public async Task<SettlementDto> SettleAsync(SettleDto dto, int? userId, bool actorIsSupervisor = false)
        {
            var scope = await _branches.CurrentAsync();

            var from = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == dto.FromCashBoxId);
            if (from == null) throw Rejection.BadRequest("صندوق العهدة غير موجود");
            // الموظفُ يصفّي عهدتَه وحدَها؛ تصفيةُ عهدةِ زميلٍ قرارُ مشرف. والرفضُ
            // يُقال قبل أي حسابٍ كي لا يرى الطالبُ رسالةَ «رصيدٍ غير كافٍ» على
            // صندوقٍ ليس له.
            if (from.CustodianUserId != null && !actorIsSupervisor && from.CustodianUserId != userId)
                throw Rejection.Forbidden($"«{from.Name}» عهدَةُ موظّفٍ آخر — لا تصفيتها إلا لمشرف");
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "صندوق العهدة", userId, actorIsSupervisor);
            if (!from.IsActive) throw Rejection.Conflict($"«{from.Name}» صندوقٌ معطّل");
            if (from.IsMain)
                throw Rejection.Conflict("الصندوق الرئيسي هو وجهّة التحصيل — لا يُصفّى إلى نفسه");

            var toId = dto.ToCashBoxId ?? await MainBoxIdAsync();
            if (toId == from.Id) throw Rejection.BadRequest("لا يمكن التحويل لنفس الصندوق");
            var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == toId);
            if (to == null) throw Rejection.BadRequest("صندوق الاستلام غير موجود");
            if (!to.IsActive) throw Rejection.Conflict($"«{to.Name}» صندوقٌ معطّل");
            if (to.CustodianUserId != null && !actorIsSupervisor && to.CustodianUserId != userId)
                throw Rejection.Forbidden($"«{to.Name}» عهدَةُ موظّفٍ آخر — لا يُودَع فيها إلا لمشرف");
            // العهدةُ تُسمَّى قبلَ المركزِ: رسالةُ «ليس ضمن مراكزَكَ» على جيبِ زميلٍ
            // ترمي بالخطئِ على المحورِ الخطأ، والحاجزُ الذي ردَّ الطالبَ هو العهدةُ.
            await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                "صندوق الاستلام", userId, actorIsSupervisor);

            // الانتماءُ يُقرأ من الصندوق لا من الطلب: مُقيَّدٌ يختم تصفيةَ مركزٍ في
            // صندوقِ جارٍ يجعل مالَ الجار في دفترِه.
            var custodian = from.CustodianUserId;
            var branchId = from.BranchId ?? await _branches.StaffBranchAsync(custodian);
            if (custodian == null && branchId == null)
                throw Rejection.Conflict($"«{from.Name}» غير مُنسَب إلى مركزٍ ولا إلى عهدة موظّف — لا تُعرف تصفيتُه");

            if (dto.BranchId != null && dto.BranchId.Value != (branchId ?? 0))
                throw Rejection.BadRequest("المركز المطلوب ليس مركز هذا الصندوق");
            if (dto.CustodianUserId != null && dto.CustodianUserId.Value != (custodian ?? 0))
                throw Rejection.BadRequest("حاملُ العهدة ليس صاحب هذا الصندوق");
            if (dto.Kind != null && dto.Kind.Trim().Length > 0)
            {
                var want = dto.Kind.Trim();
                var actual = custodian != null ? "Custodian" : "Branch";
                if (!string.Equals(want, actual, StringComparison.OrdinalIgnoreCase))
                    throw Rejection.BadRequest($"هذا الصندوق عهدةُ {actual} — ليست تصفية {want}");
            }
            // عهدةُ الموظف لا تُفرَّغ بتصفيةٍ مباشرةٍ تتجاوز المرحلتين: طلبٌ من الحامل
            // يراجعه المحاسب ويعدّه ويعتمده بسندٍ يحمل ApprovedByUserId والفرق.
            if (custodian != null)
                throw Rejection.Conflict("تفريغ عهدة الموظف يمرّ بسندٍ من مرحلتين: طلبٌ من الحامل ثم اعتمادُ المحاسب بالعدّ");
            if (!IsSupervisorScope(scope))
                _branches.EnsureVisible(scope, branchId, "المركز");

            var amount = dto.Full ? from.Balance : Math.Round(dto.Amount, 2);
            if (dto.Full && amount <= 0m)
                throw Rejection.Conflict($"لا شيء في «{from.Name}» ليُصفّى");
            if (amount <= 0m) throw Rejection.BadRequest("مبلغ التصفية يجب أن يكون أكبر من صفر");
            if (amount > from.Balance)
                throw Rejection.Conflict($"التصفية {amount:N2} أعلى من رصيد «{from.Name}» ({from.Balance:N2})");

            var method = string.IsNullOrWhiteSpace(dto.Method) || !Methods.Contains(dto.Method.Trim())
                ? "Cash" : dto.Method.Trim();
            var note = (dto.Notes ?? "").Trim();

            using var tx = await _context.Database.BeginTransactionAsync();
            BranchSettlement s = null;
            CashBoxTransaction inTrx;
            try
            {
                s = new BranchSettlement
                {
                    Number = await NextNumberAsync(),
                    Kind = custodian != null ? "Custodian" : "Branch",
                    BranchId = branchId,
                    CustodianUserId = custodian,
                    FromCashBoxId = from.Id,
                    ToCashBoxId = to.Id,
                    Amount = amount,
                    BalanceBefore = from.Balance,
                    BalanceAfter = from.Balance - amount,
                    Status = "Settled",
                    Date = DateTime.Now,
                    Method = method,
                    Notes = note.Length == 0 ? null : Truncate(note, 300),
                    CreatedBy = userId,
                    CreatedAt = DateTime.Now
                };
                _context.BranchSettlements.Add(s);
                await _context.SaveChangesAsync();

                (_, _, inTrx) = await _cash.TransferPairAsync(from.Id, to.Id, amount, "Settlement",
                    s.Id, $"تصفية {s.Kind} — {s.Number}", userId, actorIsSupervisor: actorIsSupervisor);

                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            await _cash.PostPairEntryAsync(from, to, inTrx,
                $"تصفية عهدة: {from.Name} ← {to.Name} ({amount:N2})" +
                (note.Length == 0 ? "" : $" — {note}"));

            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        /// <summary>
        /// تراجعٌ عن تصفية: المالُ يعود إلى صندوق العهدة كما خرج، والقيدُ يُرحَّل مرآةً
        /// بقدرٍ معاكس. تمرّ حتى لو فرغ صندوق الاستلام بعدها — منعُها يعني أن يبقى
        /// الانحراف في الدفتر دائماً، والإلغاءُ قرارٌ لا حركةٌ جديدة.
        ///
        /// لا علمَ ناقِلَ هنا عمداً: الوكالةُ تُقرأُ من القرصِ على معرّفِ الطالبِ، فلا
        /// يستطيعُ ندٌّ أن يمرّرَ «true» بيدهِ ويُنقصَ جيبَ زميلِهِ — البابُ الوحيدُ لهذا
        /// المسارِ هو «cashboxes.custody.override» المكتوبُ في شاشةِ الأدوارِ.
        /// </summary>
        public async Task<SettlementDto> UndoAsync(int id, string reason, int? userId, string username)
        {
            var scope = await _branches.CurrentAsync();
            var s = await _context.BranchSettlements.FirstOrDefaultAsync(x => x.Id == id);
            if (s == null) return null;
            if (s.Status == "Pending") throw Rejection.Conflict("طلب التفريغ المعلّق يُرفض ولا يُتراجع عنه");
            if (s.Status == "Rejected") throw Rejection.Conflict("سند التفريغ المرفوض لا يُتراجع عنه");
            if (s.Status == "Reverted") throw Rejection.Conflict("هذه التصفية مُتراجع عنها سابقاً");
            if (s.Status != "Settled") throw Rejection.Conflict($"حالة السند «{s.Status}» لا تسمح بالتراجع");

            var from = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.FromCashBoxId);
            var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.ToCashBoxId);
            if (from == null || to == null) throw Rejection.Conflict("أحد صندوقَي التصفية غير موجود");
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "صندوق العهدة", userId);
            await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                "صندوق الاستلام", userId);
            if (!IsSupervisorScope(scope))
                _branches.EnsureVisible(scope, s.BranchId, "المركز");

            var why = Truncate((reason ?? "").Trim(), 200);
            if (s.CountedAmount != null)
                return await UndoHandoverAsync(s, from, to, userId, username, why);
            using var tx = await _context.Database.BeginTransactionAsync();
            CashBoxTransaction inTrx;
            try
            {
                (_, _, inTrx) = await _cash.TransferPairAsync(to.Id, from.Id, s.Amount, "Settlement",
                    s.Id, $"تراجع عن تصفية {s.Number}" + (why.Length == 0 ? "" : $": {why}"),
                    userId, requireFunds: false, actorIsSupervisor: await MayOverrideCustodyAsync(userId));

                s.Status = "Reverted";
                s.UndoneAt = DateTime.Now;
                s.UndoneBy = Truncate(string.IsNullOrWhiteSpace(username) ? "system" : username, 120);
                var trail = $"تراجع {s.UndoneBy}: {why}" +
                            (string.IsNullOrWhiteSpace(s.Notes) ? "" : $" | {s.Notes}");
                s.Notes = Truncate(trail, 300);
                await _context.SaveChangesAsync();

                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            await _cash.PostPairEntryAsync(to, from, inTrx,
                $"تراجع عن تصفية {s.Number}: {s.Amount:N2}" + (why.Length == 0 ? "" : $" — {why}"));

            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        // ==================== سندُ التفريغ من مرحلتين ====================

        /// <summary>
        /// المرحلة الأولى: حاملُ العهدة يطلب تفريغ صندوقه — كلَّه أو مبلغاً يسمّيه. السندُ
        /// يُولد بحالة Pending ولا تتحرّك ليرة: الرصيدُ الكتابيُّ يُلتقط للحفظ، والمطلوبُ
        /// يُخزَن في Amount، والاعتمادُ وحده يفرّغ.
        /// </summary>
        public async Task<SettlementDto> RequestHandoverAsync(HandoverRequestDto dto, int? userId, bool actorIsSupervisor = false)
        {
            if (dto == null) throw Rejection.BadRequest("طلب التفريغ فارغ");
            var scope = await _branches.CurrentAsync();
            var from = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == dto.CashBoxId);
            if (from == null) throw Rejection.BadRequest("صندوق العهدة غير موجود");
            if (from.CustodianUserId == null)
                throw Rejection.BadRequest("طلب تفريغ العهدة خاصٌّ بصناديق عهدة الموظفين — تصفية المركز تمرّ من التصفية المباشرة");
            if (!actorIsSupervisor && from.CustodianUserId != userId)
                throw Rejection.Forbidden($"«{from.Name}» عهدَةُ موظّفٍ آخر — لا يُطلب تفريغها إلا حاملُها أو مشرف");
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "صندوق العهدة", userId, actorIsSupervisor);
            if (!from.IsActive) throw Rejection.Conflict($"«{from.Name}» صندوقٌ معطّل");
            if (from.IsMain)
                throw Rejection.Conflict("الصندوق الرئيسي هو وجهة التحصيل — لا يُفرَّغ إلى نفسه");
            var book = Math.Round(from.Balance, 2);
            if (book <= 0m)
                throw Rejection.Conflict($"لا شيء في «{from.Name}» لتفريغه");

            // التفريغُ الجزئيُّ يُخزَنُ في Amount لحظةَ الطلبِ: المحاسبُ يعدُّ أمامَهُ رقمَاً
            // لا رأياً، و0 يعني «الكلُّ» كما كانَ السندُ قبلَ البندِ 13. الرصيدُ يتحرّكُ بينَ
            // الطلبِ والاعتمادِ، لذلكَ لا يُخصمُ هذا الرقمُ هنا — الاعتمادُ هو اليدُ.
            var requested = dto.Amount.HasValue ? Math.Round(dto.Amount.Value, 2) : 0m;
            if (requested < 0m)
                throw Rejection.BadRequest("مبلغُ التفريغِ لا يكونُ سالباً");
            if (requested > book)
                throw Rejection.BadRequest(
                    $"التفريغُ المطلوبُ {requested:N2} أعلى من رصيدِ «{from.Name}» ({book:N2})");
            if (requested == book) requested = 0m;

            var branchId = from.BranchId ?? await _branches.StaffBranchAsync(from.CustodianUserId);
            if (branchId == null)
                throw Rejection.Conflict($"«{from.Name}» غير مُنسَب إلى مركزٍ ولا إلى عهدة موظّف — لا تُعرف تصفيتُه");
            if (!IsSupervisorScope(scope))
                _branches.EnsureVisible(scope, branchId, "المركز");

            var toId = await MainBoxIdAsync();
            var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == toId);
            if (to == null)
                throw Rejection.Conflict("الصندوق الرئيسي غير موجود");
            if (InvoiceCurrency.Normalize(to.Currency) != InvoiceCurrency.Normalize(from.Currency))
                throw Rejection.Conflict($"لا تُفرَّغ عهدةٌ بـ{InvoiceCurrency.Normalize(from.Currency)} في صندوقٍ رئيسيٍّ بـ{InvoiceCurrency.Normalize(to.Currency)} — غيّر عملة الصندوق أو استخدم صرفاً مستقلاً");

            var pending = await _context.BranchSettlements.AsNoTracking()
                .Where(x => x.FromCashBoxId == from.Id && x.Status == "Pending")
                .Select(x => x.Number).FirstOrDefaultAsync();
            if (pending != null)
                throw Rejection.Conflict($"لصندوق «{from.Name}» طلبُ تفريغٍ معلّقٌ بالفعل ({pending}) — انتظر اعتماد المحاسب أو رفضه");

            var note = Truncate((dto.Notes ?? "").Trim(), 300);
            var now = DateTime.Now;
            var s = new BranchSettlement
            {
                Number = await NextNumberAsync(),
                Kind = "Custodian",
                BranchId = branchId,
                CustodianUserId = from.CustodianUserId,
                FromCashBoxId = from.Id,
                ToCashBoxId = to.Id,
                Amount = requested,
                BalanceBefore = book,
                BalanceAfter = book,
                Status = "Pending",
                Date = now,
                Method = "Cash",
                Notes = note.Length == 0 ? null : note,
                CreatedBy = userId,
                CreatedAt = now
            };
            _context.BranchSettlements.Add(s);
            await _context.SaveChangesAsync();
            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        /// <summary>
        /// المرحلة الثانية: المحاسب يعدّ النقد فعلاً ويعتمد الاستلام. المعاملةُ الذرّية
        /// تُخرج ما طلبَهُ الحاملُ — وكلَّ الكتابيِّ في السندِ الكاملِ — تستلم المعدودَ إلى
        /// الرئيسي، تُسجّل العجزَ ذمةً (1402) أو الزيادةَ إيراداً (4202)، وتُكتب القيدُ في
        /// المعاملة نفسها قبل الالتزام. ما بقيَ في العهدةِ يبقى لدورةٍ بعدها.
        /// </summary>
        public async Task<SettlementDto> ApproveHandoverAsync(int id, ApproveHandoverDto dto, int? userId, bool actorIsSupervisor)
        {
            if (!actorIsSupervisor)
                throw Rejection.Forbidden("اعتماد استلام العهدة قرار المحاسب أو الإدارة");
            if (dto == null) throw Rejection.BadRequest("بيانات الاعتماد فارغة");
            var counted = Math.Round(dto.CountedAmount, 2);
            if (counted < 0m)
                throw Rejection.BadRequest("المبلغ المعدود لا يكون سالباً");

            var scope = await _branches.CurrentAsync();
            using var tx = await _context.Database.BeginTransactionAsync();
            BranchSettlement s;
            try
            {
                s = await _context.BranchSettlements
                    .FromSqlInterpolated($"SELECT * FROM `BranchSettlements` WHERE `Id` = {id} LIMIT 1 FOR UPDATE")
                    .FirstOrDefaultAsync();
                if (s == null)
                {
                    await tx.RollbackAsync();
                    return null;
                }
                if (s.Kind != "Custodian")
                    throw Rejection.Conflict("هذا السند ليس سند تفريغ عهدة موظف");
                if (s.Status == "Settled")
                    throw Rejection.Conflict("سند التفريغ معتمدٌ سابقاً");
                if (s.Status == "Rejected")
                    throw Rejection.Conflict("سند التفريغ مرفوض — يُطلب سندٌ جديد");
                if (s.Status != "Pending")
                    throw Rejection.Conflict($"حالة السند «{s.Status}» لا تسمح بالاعتماد");

                var from = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.FromCashBoxId);
                var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.ToCashBoxId);
                if (from == null || to == null)
                    throw Rejection.Conflict("أحد صندوقَي التفريغ غير موجود");
                await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                    "صندوق العهدة", userId, actorIsSupervisor);
                await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                    "صندوق الاستلام", userId, actorIsSupervisor);
                if (s.BranchId != null && !IsSupervisorScope(scope))
                    _branches.EnsureVisible(scope, s.BranchId, "المركز");

                var method = string.IsNullOrWhiteSpace(dto.Method) || !Methods.Contains(dto.Method.Trim())
                    ? "Cash" : dto.Method.Trim();
                var approvalNote = (dto.Notes ?? "").Trim();

                var result = await _cash.HandoverPairAsync(from.Id, to.Id, counted, s.Id,
                    $"سند {s.Number}", userId, actorIsSupervisor: actorIsSupervisor,
                    handoverAmount: s.Amount > 0m ? s.Amount : (decimal?)null);

                var book = result.BookAmount;
                // الفرقُ يُقاسُ على ما خرجَ من العهدةِ فعلياً لا على الكتابيِّ كلِّهِ: ما بقيَ
                // في الصندوقِ مالٌ لم يُنقَد بعدُ، فلا يُحمَلُ على المحاسبِ عجزاً ولا يُترَكُ زيادةً.
                var outAmount = result.OutTrx.Amount;
                var shortage = outAmount > counted ? Math.Round(outAmount - counted, 2) : 0m;
                var surplus = counted > outAmount ? Math.Round(counted - outAmount, 2) : 0m;
                var now = DateTime.Now;

                s.Amount = counted;
                s.BalanceBefore = book;
                s.BalanceAfter = Math.Round(book - outAmount, 2);
                s.CountedAmount = counted;
                s.ShortageAmount = shortage;
                s.SurplusAmount = surplus;
                s.Status = "Settled";
                s.Method = method;
                s.ApprovedByUserId = userId;
                s.ApprovedAt = now;
                if (approvalNote.Length > 0)
                {
                    var merged = (string.IsNullOrWhiteSpace(s.Notes) ? "" : s.Notes + " | ") + "اعتماد: " + approvalNote;
                    s.Notes = Truncate(merged, 300);
                }
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        /// <summary>رفضُ طلب التفريغ: لا يحرّك مالاً، ويُبقي الطلبَ شاهداً بحالة Rejected.</summary>
        public async Task<SettlementDto> RejectHandoverAsync(int id, string reason, int? userId, string username, bool actorIsSupervisor = false)
        {
            if (!actorIsSupervisor)
                throw Rejection.Forbidden("رفض طلب تفريغ العهدة قرار المحاسب أو الإدارة");
            var why = Truncate((reason ?? "").Trim(), 200);
            if (why.Length < 2)
                throw Rejection.BadRequest("سبب الرفض مطلوب");

            var scope = await _branches.CurrentAsync();
            var s = await _context.BranchSettlements.FirstOrDefaultAsync(x => x.Id == id);
            if (s == null) return null;
            if (s.Kind != "Custodian")
                throw Rejection.Conflict("هذا السند ليس سند تفريغ عهدة موظف");
            if (s.Status != "Pending")
                throw Rejection.Conflict("لا يُرفض إلا طلبُ تفريغٍ معلّق");
            if (s.BranchId != null && !IsSupervisorScope(scope))
                _branches.EnsureVisible(scope, s.BranchId, "المركز");

            var by = string.IsNullOrWhiteSpace(username) ? "system" : username;
            var trail = $"رفض {by}: {why}" +
                        (string.IsNullOrWhiteSpace(s.Notes) ? "" : $" | {s.Notes}");
            s.Status = "Rejected";
            s.Notes = Truncate(trail, 300);
            await _context.SaveChangesAsync();
            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        /// <summary>
        /// سلفة/عهدة إضافية: حركةٌ واردةٌ صريحةٌ إلى عهدة الموظف مقابل ذمةٍ تُسجَّل في
        /// حساب ذمم الموظفين / عجز الصندوق (1402). لا يُفتح بذلك رصيدٌ سالبٌ عام، ولا يُسمح بها
        /// إلا للمحاسب أو الإدارة.
        /// </summary>
        public async Task<CustodyAdvanceResultDto> RecordCustodyAdvanceAsync(CustodyAdvanceDto dto, int? userId, bool actorIsSupervisor)
        {
            if (!actorIsSupervisor)
                throw Rejection.Forbidden("تسجيل السلفة/العهدة الإضافية قرار المحاسب أو الإدارة");
            if (dto == null) throw Rejection.BadRequest("بيانات السلفة فارغة");
            var amount = Math.Round(dto.Amount, 2);
            if (amount <= 0m)
                throw Rejection.BadRequest("مبلغ السلفة/العهدة الإضافية يجب أن يكون أكبر من صفر");
            var note = (dto.Notes ?? "").Trim();
            if (note.Length < 2)
                throw Rejection.BadRequest("سبب السلفة/العهدة الإضافية مطلوب");

            var scope = await _branches.CurrentAsync();
            var box = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == dto.CashBoxId);
            if (box == null) throw Rejection.BadRequest("صندوق العهدة غير موجود");
            if (box.CustodianUserId == null)
                throw Rejection.Conflict("السلفة/العهدة الإضافية تُسجَّل على صندوق عهدة موظّف فقط");
            if (!box.IsActive) throw Rejection.Conflict($"«{box.Name}» صندوقٌ معطّل");
            await EnsureBoxSightAsync(scope, box.BranchId, box.CustodianUserId,
                "صندوق العهدة", userId, actorIsSupervisor);

            var receivable = await _context.Accounts.FirstOrDefaultAsync(a => a.Code == "1402");
            if (receivable == null || !receivable.IsActive)
                throw Rejection.Conflict("حساب ذمم الموظفين / عجز الصندوق (1402) غير موجود أو معطّل");

            var trx = await _cash.SettleReferenceAsync(
                box.Id, "In", amount, box.Currency, box.Currency, receivable.Id,
                "CustodyAdvance", null, Truncate($"سلفة/عهدة إضافية — {note}", 240), userId,
                actorIsSupervisor: actorIsSupervisor);

            return new CustodyAdvanceResultDto
            {
                TransactionId = trx.Id,
                CashBoxId = trx.CashBoxId,
                Amount = trx.Amount,
                Currency = InvoiceCurrency.Normalize(trx.Currency),
                BalanceAfter = trx.BalanceAfter
            };
        }

        private async Task<SettlementDto> UndoHandoverAsync(
            BranchSettlement s, CashBox from, CashBox to, int? userId, string username, string why)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var counted = s.CountedAmount ?? s.Amount;
                // التراجعُ يردُّ ما خرجَ لا ما في الصندوقِ: الفرقُ بينَ ما كانَ وما بقيَ هو
                // المُخرَجُ بعينِهِ، ويعودُ في السندِ الكاملِ الكتابيُّ كلُّهُ كما كانَ.
                var handed = Math.Round(s.BalanceBefore - s.BalanceAfter, 2);
                if (handed <= 0m) handed = s.BalanceBefore;
                await _cash.ReverseHandoverAsync(from.Id, to.Id, handed, counted,
                    s.ShortageAmount, s.SurplusAmount, s.Id,
                    $"تراجع عن سند {s.Number}" + (why.Length == 0 ? "" : $": {why}"),
                    userId, actorIsSupervisor: await MayOverrideCustodyAsync(userId));

                s.Status = "Reverted";
                s.UndoneAt = DateTime.Now;
                s.UndoneBy = Truncate(string.IsNullOrWhiteSpace(username) ? "system" : username, 120);
                var trail = $"تراجع {s.UndoneBy}: {why}" +
                            (string.IsNullOrWhiteSpace(s.Notes) ? "" : $" | {s.Notes}");
                s.Notes = Truncate(trail, 300);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            return (await MapAsync(new List<BranchSettlement> { s })).First();
        }

        // ==================== أدوات داخلية ====================

        /// <summary>
        /// سؤالُ الرؤيةِ في مسارِ التصفيةِ يُجابُ من الرمزِ الذي تُجابُ منهُ اليدُ
        /// («cashboxes.custody.override»)، لا من لقبٍ في عمودِ الوظيفةِ: من يملكُ أن يفرّغَ
        /// جيبَ زميلِهِ لا يُغلَقُ الصندوقُ في وجهِهِ برسالةٍ تسمّي المركزَ والسببُ العهدةُ،
        /// ومن نُزِعَ عنهُ الرمزُ رُدَّ بالسؤالينِ معاً.
        /// </summary>
        private async Task EnsureBoxSightAsync(BranchScope scope, int? branchId, int? custodianId,
            string what, int? userId, bool custodyAuthorized = false)
        {
            var opens = custodyAuthorized || await MayOverrideCustodyAsync(userId);
            _branches.EnsureAssetVisible(scope, branchId, what, custodianId, opens);
        }

        /// <summary>المدير والمحاسب (أو سياق نظامي بلا هوية) مشرفون يرون كل العهد.</summary>
        private static bool IsSupervisorScope(BranchScope scope) =>
            scope == null || scope.UserId == null || BranchScopeService.IsSupervisorRole(scope.Role);

        private static string Truncate(string v, int max) =>
            string.IsNullOrEmpty(v) || v.Length <= max ? v : v.Substring(0, max);

        private async Task<int> MainBoxIdAsync()
        {
            var id = await _context.CashBoxes
                .Where(b => b.IsMain && b.IsActive)
                .OrderBy(b => b.Id)
                .Select(b => b.Id)
                .FirstOrDefaultAsync();
            if (id == 0)
                throw Rejection.Conflict("لا صندوق رئيسي نشط — حدّد صندوق الشركة الرئيسي أولاً");
            return id;
        }

        /// <summary>STL-000123: العمود فريد، فالأدراج المتزامنة تُرفض في القاعدة لا بصمت.</summary>
        private async Task<string> NextNumberAsync()
        {
            const string stem = "STL-";
            var last = await _context.BranchSettlements
                .Where(x => x.Number.StartsWith(stem))
                .OrderByDescending(x => x.Number)
                .Select(x => x.Number).FirstOrDefaultAsync();

            int seq = 1;
            if (last != null && int.TryParse(last.Substring(stem.Length), out var n)) seq = n + 1;
            return $"{stem}{seq:D6}";
        }

        /// <summary>ما صُفّي لكل صندوق من تصفياتٍ قائمة — الملغاة لا تُحسب.</summary>
        private async Task<Dictionary<int, decimal>> SettledSumsAsync(int? branchId)
        {
            var q = _context.BranchSettlements.AsNoTracking()
                .Where(s => s.Status == "Settled");
            if (branchId != null) q = q.Where(s => s.BranchId == branchId);

            var rows = await q.Select(s => new { s.FromCashBoxId, s.Amount }).ToListAsync();
            return rows.GroupBy(x => x.FromCashBoxId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));
        }

        /// <summary>مجموعٌ لكل عملةٍ وحدها: الليرةُ مع الدولارِ في خانةٍ واحدة رقمٌ لا
        /// يقرؤه صندوقٌ ولا ميزان.</summary>
        private static Dictionary<string, decimal> ByCurrency(IEnumerable<(string Currency, decimal Amount)> rows)
            => rows.GroupBy(r => InvoiceCurrency.Normalize(r.Currency))
                   .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Amount), 2));

        private async Task<List<SettlementDto>> MapAsync(List<BranchSettlement> rows)
        {
            if (rows.Count == 0) return new List<SettlementDto>();

            var branchIds = rows.Where(r => r.BranchId != null).Select(r => r.BranchId.Value).Distinct().ToList();
            var branches = await _branches.NamesAsync(branchIds);

            var boxIds = rows.Select(r => r.FromCashBoxId).Concat(rows.Select(r => r.ToCashBoxId))
                .Distinct().ToList();
            var boxRows = await _context.CashBoxes.AsNoTracking().Where(b => boxIds.Contains(b.Id))
                    .Select(b => new { b.Id, b.Name, b.Currency }).ToListAsync();
            var boxNames = boxRows.ToDictionary(b => b.Id, b => b.Name);
            var boxCurrencies = boxRows.ToDictionary(b => b.Id, b => InvoiceCurrency.Normalize(b.Currency));

            var userIds = rows.Where(r => r.CustodianUserId != null).Select(r => r.CustodianUserId.Value)
                .Concat(rows.Where(r => r.CreatedBy != null).Select(r => r.CreatedBy.Value))
                .Concat(rows.Where(r => r.ApprovedByUserId != null).Select(r => r.ApprovedByUserId.Value))
                .Distinct().ToList();
            var users = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);

            return rows.Select(s => new SettlementDto
            {
                Id = s.Id,
                Number = s.Number,
                Kind = s.Kind,
                BranchId = s.BranchId,
                BranchName = s.BranchId != null ? branches.GetValueOrDefault(s.BranchId.Value) : null,
                CustodianUserId = s.CustodianUserId,
                CustodianName = s.CustodianUserId != null ? users.GetValueOrDefault(s.CustodianUserId.Value) : null,
                FromCashBoxId = s.FromCashBoxId,
                FromCashBoxName = boxNames.GetValueOrDefault(s.FromCashBoxId),
                ToCashBoxId = s.ToCashBoxId,
                ToCashBoxName = boxNames.GetValueOrDefault(s.ToCashBoxId),
                Amount = s.Amount,
                Currency = boxCurrencies.GetValueOrDefault(s.FromCashBoxId),
                BalanceBefore = s.BalanceBefore,
                BalanceAfter = s.BalanceAfter,
                CountedAmount = s.CountedAmount,
                ShortageAmount = s.ShortageAmount,
                SurplusAmount = s.SurplusAmount,
                ApprovedByUserId = s.ApprovedByUserId,
                ApprovedByName = s.ApprovedByUserId != null ? users.GetValueOrDefault(s.ApprovedByUserId.Value) : null,
                ApprovedAt = s.ApprovedAt,
                Status = s.Status,
                Date = s.Date,
                Method = s.Method,
                Notes = s.Notes,
                CreatedByName = s.CreatedBy != null ? users.GetValueOrDefault(s.CreatedBy.Value) : null,
                UndoneAt = s.UndoneAt,
                UndoneBy = s.UndoneBy
            }).ToList();
        }
    }
}
