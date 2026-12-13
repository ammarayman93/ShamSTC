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
            // التصفيةُ تحويلٌ بين الصندوق وصندوق الشركة: بعملتين لا يمرّ، فصندوقٌ
            // دولارٌ لا يُصفّى في جيبٍ ليرِيّ — الشاشة تُريه لا يُصفّى وسببُه ظاهر.
            var mainCurrency = main == null ? null : InvoiceCurrency.Normalize(main.Currency);

            var rows = pool
                .Where(b => b.IsActive && !b.IsMain && (b.BranchId != null || b.CustodianUserId != null))
                .Select(b => new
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
                    Settlable = b.Balance > 0m && mainCurrency != null
                                && InvoiceCurrency.Normalize(b.Currency) == mainCurrency
                })
                .OrderBy(r => r.Kind).ThenBy(r => r.Name)
                .ToList();

            return new
            {
                mainBox = main == null ? null : new { main.Id, main.Code, main.Name, main.Balance, main.Currency },
                boxes = rows,
                branches = await _branches.OptionsAsync(scope),
                canSettle = main != null && rows.Any(r => r.Settlable),
                reason = main == null
                    ? "لا صندوق رئيسي نشط — حدّد صندوق الشركة الرئيسي قبل التصفية"
                    : (rows.Count == 0 ? "لا صناديق مراكز ولا عُهد موظفين بعد" : null)
            };
        }

        public async Task<object> ListAsync(int? branchId, int? custodianUserId, string status,
            DateTime? from, DateTime? to, int page = 1, int pageSize = 25)
        {
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 200) pageSize = 25;

            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "المركز");
            if (custodianUserId != null && !scope.Unrestricted)
            {
                var home = await _branches.StaffBranchAsync(custodianUserId);
                if (!scope.Sees(home) && custodianUserId.Value != scope.UserId)
                    throw new BranchScopeException("عهدةُ هذا الموظّف خارج مراكزك المصرّح بها");
            }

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
                var ids = scope.BranchIds;
                q = q.Where(s => (s.BranchId != null && ids.Contains(s.BranchId.Value))
                                 || visible.Contains(s.FromCashBoxId));
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

            return new { items = await MapAsync(rows), total, page, pageSize };
        }

        /// <summary>
        /// كشفُ مركز: ماذا في صناديقه الآن، كم صُفّي منه، وكم بقي في الأيدي. الأرقامُ
        /// تُحسب من الصناديق لا من الطلب، فمن يرى مركزاً يرى ماليّتَه كلها لا ما اختاره.
        /// </summary>
        public async Task<object> StatementAsync(int branchId, DateTime? from, DateTime? to)
        {
            var scope = await _branches.CurrentAsync();
            _branches.EnsureVisible(scope, branchId, "المركز");

            // عُهدُ موظّفي المركز تُرى في كشفه: الصندوق في يد حامله لا في فرعِه،
            // والكشفُ بلا عهدةِ موظّفيه كشفٌ ناقص عن مالٍ موجود.
            var centerStaff = await _context.Users.AsNoTracking()
                .Where(u => u.BranchId == branchId).Select(u => u.Id).ToListAsync();

            var boxes = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.BranchId == branchId ||
                            (b.BranchId == null && b.CustodianUserId != null &&
                             centerStaff.Contains(b.CustodianUserId.Value)))
                .OrderBy(b => b.Name)
                .Select(b => new { b.Id, b.Code, b.Name, b.Balance, b.Currency, b.IsMain, b.CustodianUserId })
                .ToListAsync();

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
            if (from == null) throw new Exception("صندوق العهدة غير موجود");
            // الموظفُ يصفّي عهدتَه وحدَها؛ تصفيةُ عهدةِ زميلٍ قرارُ مشرف. والرفضُ
            // يُقال قبل أي حسابٍ كي لا يرى الطالبُ رسالةَ «رصيدٍ غير كافٍ» على
            // صندوقٍ ليس له.
            if (from.CustodianUserId != null && !actorIsSupervisor && from.CustodianUserId != userId)
                throw new Exception($"«{from.Name}» عهدَةُ موظّفٍ آخر — لا تصفيتها إلا لمشرف");
            _branches.EnsureAssetVisible(scope, from.BranchId, "صندوق العهدة", from.CustodianUserId);
            if (!from.IsActive) throw new Exception($"«{from.Name}» صندوقٌ معطّل");
            if (from.IsMain)
                throw new Exception("الصندوق الرئيسي هو وجهّة التحصيل — لا يُصفّى إلى نفسه");

            var toId = dto.ToCashBoxId ?? await MainBoxIdAsync();
            if (toId == from.Id) throw new Exception("لا يمكن التحويل لنفس الصندوق");
            var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == toId);
            if (to == null) throw new Exception("صندوق الاستلام غير موجود");
            _branches.EnsureAssetVisible(scope, to.BranchId, "صندوق الاستلام", to.CustodianUserId);
            if (!to.IsActive) throw new Exception($"«{to.Name}» صندوقٌ معطّل");
            if (to.CustodianUserId != null && !actorIsSupervisor && to.CustodianUserId != userId)
                throw new Exception($"«{to.Name}» عهدَةُ موظّفٍ آخر — لا يُودَع فيها إلا لمشرف");

            // الانتماءُ يُقرأ من الصندوق لا من الطلب: مُقيَّدٌ يختم تصفيةَ مركزٍ في
            // صندوقِ جارٍ يجعل مالَ الجار في دفترِه.
            var custodian = from.CustodianUserId;
            var branchId = from.BranchId ?? await _branches.StaffBranchAsync(custodian);
            if (custodian == null && branchId == null)
                throw new Exception($"«{from.Name}» غير مُنسَب إلى مركزٍ ولا إلى عهدة موظّف — لا تُعرف تصفيتُه");

            if (dto.BranchId != null && dto.BranchId.Value != (branchId ?? 0))
                throw new Exception("المركز المطلوب ليس مركز هذا الصندوق");
            if (dto.CustodianUserId != null && dto.CustodianUserId.Value != (custodian ?? 0))
                throw new Exception("حاملُ العهدة ليس صاحب هذا الصندوق");
            if (dto.Kind != null && dto.Kind.Trim().Length > 0)
            {
                var want = dto.Kind.Trim();
                var actual = custodian != null ? "Custodian" : "Branch";
                if (!string.Equals(want, actual, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"هذا الصندوق عهدةُ {actual} — ليست تصفية {want}");
            }
            _branches.EnsureVisible(scope, branchId, "المركز");

            var amount = dto.Full ? from.Balance : Math.Round(dto.Amount, 2);
            if (dto.Full && amount <= 0m)
                throw new Exception($"لا شيء في «{from.Name}» ليُصفّى");
            if (amount <= 0m) throw new Exception("مبلغ التصفية يجب أن يكون أكبر من صفر");
            if (amount > from.Balance)
                throw new Exception($"التصفية {amount:N2} أعلى من رصيد «{from.Name}» ({from.Balance:N2})");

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
        /// </summary>
        public async Task<SettlementDto> UndoAsync(int id, string reason, int? userId, string username)
        {
            var scope = await _branches.CurrentAsync();
            var s = await _context.BranchSettlements.FirstOrDefaultAsync(x => x.Id == id);
            if (s == null) return null;
            if (s.Status == "Reverted") throw new Exception("هذه التصفية مُتراجع عنها سابقاً");

            var from = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.FromCashBoxId);
            var to = await _context.CashBoxes.FirstOrDefaultAsync(b => b.Id == s.ToCashBoxId);
            if (from == null || to == null) throw new Exception("أحد صندوقَي التصفية غير موجود");
            _branches.EnsureAssetVisible(scope, from.BranchId, "صندوق العهدة", from.CustodianUserId);
            _branches.EnsureAssetVisible(scope, to.BranchId, "صندوق الاستلام", to.CustodianUserId);
            _branches.EnsureVisible(scope, s.BranchId, "المركز");

            var why = Truncate((reason ?? "").Trim(), 200);
            using var tx = await _context.Database.BeginTransactionAsync();
            CashBoxTransaction inTrx;
            try
            {
                (_, _, inTrx) = await _cash.TransferPairAsync(to.Id, from.Id, s.Amount, "Settlement",
                    s.Id, $"تراجع عن تصفية {s.Number}" + (why.Length == 0 ? "" : $": {why}"),
                    userId, requireFunds: false, actorIsSupervisor: true);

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

        // ==================== أدوات داخلية ====================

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
                throw new Exception("لا صندوق رئيسي نشط — حدّد صندوق الشركة الرئيسي أولاً");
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
