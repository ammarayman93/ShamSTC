using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace ISPSystem.Services
{
    public class CashBoxService
    {
        private readonly AppDbContext _context;
        private readonly AccountingService _accounting;
        private readonly BranchScopeService _branches;
        private readonly ILogger<CashBoxService> _logger;

        /// <summary>الحساب المقابل الافتراضي لحركات وارد حسب نوع المرجع، حين لا يحدد المستدعي حساباً نشطاً</summary>
        private static readonly Dictionary<string, string> InCounterFallback = new()
        {
            ["Renewal"] = "4103",        // إيرادات اشتراكات الإنترنت
            ["Activation"] = "4103",
            ["Invoice"] = "4103",
            ["Payment"] = "4103",
            ["SalesInvoice"] = "4101",   // إيرادات المبيعات
            ["Opening"] = "3101"         // رأس المال
        };

        public CashBoxService(AppDbContext context, AccountingService accounting,
            BranchScopeService branches, ILogger<CashBoxService> logger)
        {
            _context = context;
            _accounting = accounting;
            _branches = branches;
            _logger = logger;
        }

        public async Task<List<CashBoxDto>> GetAll()
        {
            var scope = await _branches.CurrentAsync();
            var visible = await _branches.VisibleCashBoxIdsAsync(scope);

            var q = _context.CashBoxes.Include(c => c.Account).AsQueryable();
            // الصندوق العام وصندوق مركزه وعهدَةُ يده — وما عداها صندوقُ جار.
            if (visible != null) q = q.Where(b => visible.Contains(b.Id));

            return await MapAsync(await q.OrderBy(b => b.Id).ToListAsync());
        }

        public async Task<CashBoxDto> GetById(int id)
        {
            var c = await _context.CashBoxes.Include(x => x.Account).FirstOrDefaultAsync(x => x.Id == id);
            if (c == null) return null;
            _branches.EnsureAssetVisible(await _branches.CurrentAsync(), c.BranchId, "الصندوق", c.CustodianUserId);
            return (await MapAsync(new List<CashBox> { c })).First();
        }

        /// <summary>
        /// دفترُ صندوقِ الجار لا يُقرأ بطلبٍ من هنا ولو عُرف رقمُه: القراءةَ بالـ id
        /// لا تردعها القائمة المرشَّحة.
        /// </summary>
        private async Task EnsureBoxVisibleAsync(int cashBoxId)
        {
            var scope = await _branches.CurrentAsync();
            if (scope == null || scope.Unrestricted) return;

            var box = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.Id == cashBoxId)
                .Select(b => new { b.BranchId, b.CustodianUserId })
                .FirstOrDefaultAsync();
            if (box == null) return;
            _branches.EnsureAssetVisible(scope, box.BranchId, "الصندوق", box.CustodianUserId);
        }

        private async Task<List<CashBoxDto>> MapAsync(List<CashBox> rows)
        {
            var branchIds = rows.Where(b => b.BranchId != null).Select(b => b.BranchId.Value).Distinct().ToList();
            var branches = await _branches.NamesAsync(branchIds);

            var userIds = rows.Where(b => b.CustodianUserId != null)
                .Select(b => b.CustodianUserId.Value).Distinct().ToList();
            var users = userIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.Username }).ToListAsync())
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName);

            return rows.Select(c => new CashBoxDto
            {
                Id = c.Id,
                Code = c.Code,
                Name = c.Name,
                AccountId = c.AccountId,
                AccountName = c.Account?.Name,
                BranchId = c.BranchId,
                BranchName = c.BranchId != null ? branches.GetValueOrDefault(c.BranchId.Value) : null,
                IsMain = c.IsMain,
                CustodianUserId = c.CustodianUserId,
                CustodianName = c.CustodianUserId != null ? users.GetValueOrDefault(c.CustodianUserId.Value) : null,
                Balance = c.Balance,
                IsActive = c.IsActive,
                Notes = c.Notes,
                CreatedAt = c.CreatedAt
            }).ToList();
        }

        public async Task<CashBox> Create(CreateCashBoxDto dto)
        {
            if (await _context.CashBoxes.AnyAsync(c => c.Code == dto.Code))
                throw new Exception("رمز الصندوق موجود مسبقاً");

            var scope = await _branches.CurrentAsync();
            // صندوقٌ بلا ختمٍ ليس في مركز أحد: المُقيَّد يختمه لمركزه، والمالك يختمه بما
            // طلب أو يتركه مشتركاً. طلبُ مركزٍ ليس في نطاقه رفضٌ قبل أن تُكتب الليرة.
            var branchId = await _branches.StampAsync(scope, dto.BranchId);
            var (custodian, custodianBranch) = await ResolveCustodianAsync(dto.CustodianUserId, scope);
            await GuardMainAsync(dto.IsMain, null);
            // العهدة تُنسَب لمركز حاملها حين لم يُطلب مركزٌ صراحةً: صندوقٌ في يدٍ بلا فرع
            // يبقى خارج قوائم محاسب ذلك الفرع، فلا يصفّيه ولا يراجعه.
            branchId ??= custodianBranch;

            var box = new CashBox
            {
                Code = dto.Code.Trim().ToUpper(),
                Name = dto.Name.Trim(),
                AccountId = dto.AccountId,
                BranchId = branchId,
                CustodianUserId = custodian,
                IsMain = dto.IsMain,
                // الرصيد لا يُكتب هنا: الرصيد الافتتاحي حركة مثل غيرها، وكتابتها مرتين
                // تجعل رصيد الصندوق ضعف دفتر القيد المزدوج.
                Balance = 0m,
                Notes = dto.Notes,
                IsActive = true,
                CreatedAt = DateTime.Now
            };

            _context.CashBoxes.Add(box);
            await _context.SaveChangesAsync();

            if (dto.OpeningBalance != 0)
            {
                await AddTransactionInternal(box, dto.OpeningBalance > 0 ? "In" : "Out",
                    Math.Abs(dto.OpeningBalance), null, "Opening", null, "رصيد افتتاحي", null);
            }

            return box;
        }

        public async Task<CashBox> Update(int id, UpdateCashBoxDto dto)
        {
            var box = await _context.CashBoxes.FindAsync(id);
            if (box == null) return null;
            var scope = await _branches.CurrentAsync();
            _branches.EnsureAssetVisible(scope, box.BranchId, "الصندوق", box.CustodianUserId);

            var (custodian, custodianBranch) = await ResolveCustodianAsync(dto.CustodianUserId, scope);
            if (dto.IsMain || box.IsMain) await GuardMainAsync(dto.IsMain, id);

            box.Name = dto.Name.Trim();
            box.AccountId = dto.AccountId;
            box.IsActive = dto.IsActive;
            box.CustodianUserId = custodian;
            // المركزُ لم يُطلب تغييره في هذا الطلب، لكن إذا كان الصندوق مشتركاً وعُيِّد له
            // حاملُ عهدةٍ من مركزٍ جارٍ صار مالُه مالَ ذلك المركز — فلا يفلت من التصفية.
            box.BranchId ??= custodianBranch;
            box.IsMain = dto.IsMain;
            box.Notes = dto.Notes;

            await _context.SaveChangesAsync();
            return box;
        }

        /// <summary>
        /// عهدةُ الصندوق في يد موظّفٍ بعينه. الحارسُ على مركز الموظّف لا على الصندوق:
        /// الصندوقُ هو ما يُنشَأ الآن، فمن يُسلِّم عهدةً لموظّفِ مركزٍ جارٍ ينقل مالَه
        /// إلى يدٍ لا يراها في قوائمه. يُرد معُيَّدِ المركز مع فرعتِه كي يرثها الصندوقُ
        /// المشترك؛ والمُقيَّد لا يستلم عهدةً لموظّفٍ بلا مركز أصلاً.
        /// </summary>
        private async Task<(int? Id, int? BranchId)> ResolveCustodianAsync(int? userId, BranchScope scope)
        {
            if (userId == null || userId.Value <= 0) return (null, null);
            var u = await _context.Users.AsNoTracking()
                .Where(x => x.Id == userId)
                .Select(x => new { x.Id, x.FullName, x.Username, x.BranchId })
                .FirstOrDefaultAsync();
            if (u == null) throw new Exception("موظّف العهدة غير موجود");
            var label = string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName;
            _branches.EnsureVisible(scope, u.BranchId, $"عهدة {label}");
            return (u.Id, u.BranchId);
        }

        /// <summary>
        /// صندوقٌ رئيسيٌّ واحد نشط: التصفيةُ تَسيل إليه، فوجودُ اثنين يجعل مالَ المراكز
        /// يتوزّع على من يصل أولاً. الإلغاءُ مسموح، والإزاحةُ لا — وإلا ضاع وجهُ المال.
        /// </summary>
        private async Task GuardMainAsync(bool wantMain, int? selfId)
        {
            if (!wantMain) return;
            var other = await _context.CashBoxes.AsNoTracking()
                .FirstOrDefaultAsync(b => b.IsMain && b.IsActive && b.Id != (selfId ?? 0));
            if (other != null)
                throw new Exception($"الصندوق الرئيسي موجود بالفعل: «{other.Name}» — اجعله غير رئيسي أولاً");
        }

        /// <summary>
        /// حركة يدوية وارد/صادر
        /// </summary>
        public async Task<CashBoxTransaction> ManualMovement(ManualCashMovementDto dto, int? userId)
        {
            var box = await _context.CashBoxes.FindAsync(dto.CashBoxId);
            if (box == null || !box.IsActive)
                throw new Exception("الصندوق غير موجود أو غير نشط");
            // الحركة يدٌ تدخل الصندوق: لا تُقرأ دفاترُ الجار فحسب، لا تُكتب أيضاً.
            _branches.EnsureAssetVisible(await _branches.CurrentAsync(), box.BranchId, "الصندوق", box.CustodianUserId);

            var dir = dto.Direction?.Trim();
            if (dir != "In" && dir != "Out")
                throw new Exception("الاتجاه يجب أن يكون In أو Out");

            if (dir == "Out" && box.Balance < dto.Amount)
                throw new Exception("رصيد الصندوق غير كافٍ");

            return await AddTransactionInternal(box, dir, dto.Amount, dto.AccountId,
                "Manual", null, dto.Notes, userId);
        }

        /// <summary>
        /// أنواعُ مراجع تُرحَّل كقيدٍ واحد متوازن للطرفين لا كقيدَين، فتُستثنى من مرآة
        /// الحركة الفردية ومن إعادة احتساب الدفتر معاً.
        /// </summary>
        private static bool IsPaired(string referenceType) =>
            referenceType == "Transfer" || referenceType == "Settlement";

        /// <summary>
        /// تحويل بين صندوقين
        /// </summary>
        public async Task Transfer(CashBoxTransferDto dto, int? userId)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            CashBox from = null, to = null;
            CashBoxTransaction inTrx = null;
            try
            {
                (from, to, inTrx) = await TransferPairAsync(dto.FromCashBoxId, dto.ToCashBoxId,
                    dto.Amount, "Transfer", null, dto.Notes, userId);
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }

            if (from != null)
                await PostPairEntryAsync(from, to, inTrx,
                    $"تحويل بين الصناديق: {from.Name} ← {to.Name} — {dto.Notes}");
        }

        /// <summary>
        /// مسارُ المال الواحد: حركةٌ صادرة وحركةٌ واردة مقابلة لها بالضبط. التحويلُ
        /// والتصفية يستدعيانه معاً — نسخةٌ ثانية من هذا الحاجر تعني أن يصلح أحدهما
        /// ويبقى الآخر مكسوراً. المعاملةُ ملكُ المستدعي: التصفية تكتب سطرَها
        /// وحركتَيها في معاملةٍ واحدة، لذلك لا يفتح هذا Method transaction.
        /// referenceId عندما يُطلب يكون المرجعَ المشترك للحركتين (رقم التصفية)، وحين
        /// يُترك فارغاً يكون كلُّ طرفٍ مرجعَ الآخر كما اعتاد التحويل.
        /// </summary>
        public async Task<(CashBox From, CashBox To, CashBoxTransaction In)> TransferPairAsync(
            int fromId, int toId, decimal amount, string referenceType,
            int? referenceId, string notes, int? userId, bool requireFunds = true)
        {
            if (fromId == toId)
                throw new Exception("لا يمكن التحويل لنفس الصندوق");
            if (amount <= 0)
                throw new Exception("المبلغ يجب أن يكون أكبر من صفر");

            var from = await _context.CashBoxes.FindAsync(fromId);
            var to = await _context.CashBoxes.FindAsync(toId);
            if (from == null || to == null)
                throw new Exception("أحد الصندوقين غير موجود");
            // التحويل ينقل نقداً بين طرفين: أحدهما خارج مراكزه فالتحويل تسريبٌ لا
            // تسوية، ويُرفَض قبل أن تُفتح المعاملة.
            var scope = await _branches.CurrentAsync();
            _branches.EnsureAssetVisible(scope, from.BranchId, "الصندوق المُصدِر", from.CustodianUserId);
            _branches.EnsureAssetVisible(scope, to.BranchId, "الصندوق المستلِم", to.CustodianUserId);
            if (!from.IsActive || !to.IsActive)
                throw new Exception("أحد الصندوقين غير نشط");
            // الحاجرُ اختياري لأن التراجع عن تصفية يجب أن يمرّ ولو كان الصندوق
            // المستلِم قد فرّغ بعدها، وإلا بقي الانحراف في الدفتر دائماً.
            if (requireFunds && from.Balance < amount)
                throw new Exception("رصيد صندوق المصدر غير كافٍ");

            var note = (notes ?? "").Trim();
            var outTrx = await AddTransactionInternal(from, "Out", amount, null, referenceType,
                referenceId ?? toId, $"تحويل إلى {to.Name}" + (note.Length == 0 ? "" : $": {note}"), userId);
            var inTrx = await AddTransactionInternal(to, "In", amount, null, referenceType,
                referenceId ?? fromId, $"تحويل من {from.Name}" + (note.Length == 0 ? "" : $": {note}"), userId);

            return (from, to, inTrx);
        }

        /// <summary>
        /// قيدُ الطرفَين بعد الالتزام لا قبله: الفشلُ في الدفتر لا يلغي النقدَ الذي
        /// خرج ودخل فعلاً — الحركةُ النقدية هي الحقيقة التشغيلية، والفجوة تُسمَّر
        /// بمرجع AUTO-TRF-{id} وتُرمَّم بإعادة الاحتساب.
        /// </summary>
        public async Task PostPairEntryAsync(CashBox from, CashBox to, CashBoxTransaction inTrx, string description)
        {
            try
            {
                var reference = $"AUTO-TRF-{inTrx.Id}";
                if (await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference)) return;

                var (fromCode, toCode) = await ResolveAccountCodesAsync(from.AccountId, "1101", to.AccountId, "1101");
                await _accounting.PostJournalEntryAsync(description,
                    new Dictionary<string, decimal> { { toCode, inTrx.Amount } },
                    new Dictionary<string, decimal> { { fromCode, inTrx.Amount } },
                    inTrx.Date, "auto:cashbox", reference);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل ترحيل التحويل إلى الدفتر (حركة {TrxId})", inTrx.Id);
            }
        }

        public async Task<List<CashBoxTransactionDto>> GetTransactions(int cashBoxId, int page = 1, int pageSize = 50)
        {
            await EnsureBoxVisibleAsync(cashBoxId);
            return await _context.CashBoxTransactions
                .Include(t => t.CashBox)
                .Include(t => t.Account)
                .Where(t => t.CashBoxId == cashBoxId)
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(t => new CashBoxTransactionDto
                {
                    Id = t.Id,
                    CashBoxId = t.CashBoxId,
                    CashBoxName = t.CashBox.Name,
                    Direction = t.Direction,
                    Amount = t.Amount,
                    BalanceAfter = t.BalanceAfter,
                    AccountId = t.AccountId,
                    AccountName = t.Account != null ? t.Account.Name : null,
                    ReferenceType = t.ReferenceType,
                    ReferenceId = t.ReferenceId,
                    Date = t.Date,
                    Notes = t.Notes
                })
                .ToListAsync();
        }

        /// <summary>
        /// يُستدعى من خدمات المشتريات/المبيعات/المصروفات لاحقاً
        /// </summary>
        public async Task<CashBoxTransaction> PostReference(
            int cashBoxId, string direction, decimal amount,
            int? accountId, string referenceType, int? referenceId,
            string notes, int? userId)
        {
            var box = await _context.CashBoxes.FindAsync(cashBoxId);
            if (box == null || !box.IsActive)
                throw new Exception("الصندوق غير موجود أو غير نشط");
            if (direction == "Out" && box.Balance < amount)
                throw new Exception($"رصيد {box.Name} غير كافٍ");

            return await AddTransactionInternal(box, direction, amount, accountId,
                referenceType, referenceId, notes, userId);
        }

        public async Task<CashBoxTransaction> PostReferenceInTransactionAsync(
            int cashBoxId, string direction, decimal amount,
            int? accountId, string referenceType, int? referenceId,
            string notes, int? userId, MySqlConnection connection, MySqlTransaction transaction)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (!ReferenceEquals(_context.Database.CurrentTransaction?.GetDbTransaction(), transaction))
                throw new InvalidOperationException("حركة الصندوق يجب أن تستخدم معاملة قاعدة التطبيق نفسها");

            var box = await _context.CashBoxes
                .FromSqlInterpolated($"SELECT * FROM `CashBoxes` WHERE `Id` = {cashBoxId} LIMIT 1 FOR UPDATE")
                .FirstOrDefaultAsync();
            if (box != null) await _context.Entry(box).ReloadAsync();
            if (box == null || !box.IsActive)
                throw new Exception("الصندوق غير موجود أو غير نشط");
            if (direction == "Out" && box.Balance < amount)
                throw new Exception($"رصيد {box.Name} غير كافٍ");

            return await AddTransactionInternal(box, direction, amount, accountId,
                referenceType, referenceId, notes, userId);
        }

        /// <summary>
        /// حركةُ مالٍ لوثيقةٍ بعملةٍ أجنبية. لا حركةَ صندوقٍ هنا إطلاقاً: الدفاترُ تُمسك
        /// بالليرة، فالدولارُ يُسجَّل في طبقة العملة بعدد وحداته وسعرِ الوثيقة، ويقابله
        /// قيدٌ واحدٌ متوازنٌ بالليرة. تسجيلُه حركةَ صندوقٍ كان يضيف ليراتٍ إلى رصيدٍ
        /// لم يَرَها أحد، وتجاهلُ القيد كان يترك دولاراً في الصندوق لا يعرفه الميزان.
        /// فشلُ القيد يُلغي الحركة — صناديقُ عملاتٍ بقيَمٍ مجهولة أسوأ من رفضٍ واحد.
        /// </summary>
        public async Task<CashBoxEntry> PostForeignAsync(
            string accountCode, string currency, decimal foreignAmount, decimal rate,
            string direction, string referenceType, int? referenceId,
            string counterAccountCode, string notes, DateTime? date = null)
        {
            if (foreignAmount <= 0m)
                throw new Exception("المبلغ بعملة المستند يجب أن يكون أكبر من صفر");

            var money = CurrencyConverter.ToBase(foreignAmount, currency, rate);
            var moment = date ?? DateTime.Now;

            var entry = new CashBoxEntry
            {
                AccountCode = accountCode,
                Currency = money.Currency,
                ForeignAmount = money.Amount,
                ExchangeRate = money.Rate,
                SypAmount = money.BaseAmount,
                Direction = direction == "Out" ? "Out" : "In",
                Source = referenceType,
                Reference = $"{referenceType}:{referenceId}",
                Notes = notes,
                CreatedAt = moment
            };
            _context.CashBoxEntries.Add(entry);
            await _context.SaveChangesAsync();

            var reference = ForeignJournalReference(referenceType, referenceId);
            if (!await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference))
            {
                var incoming = entry.Direction == "In";
                await _accounting.PostJournalEntryAsync(
                    $"{(incoming ? "دخول" : "خروج")} {money.Amount:N2} {money.Currency} @ {money.Rate:N0} — {notes}",
                    new Dictionary<string, decimal> { { incoming ? accountCode : counterAccountCode, money.BaseAmount } },
                    new Dictionary<string, decimal> { { incoming ? counterAccountCode : accountCode, money.BaseAmount } },
                    moment, "auto:foreign", reference);
            }

            return entry;
        }

        /// <summary>
        /// عكس حركة العملة الأجنبية لوثيقةٍ ملغاة: حركةٌ معاكسةٌ بعدد الوحدات وبسعرِ
        /// الأصل، ثم ردُّ القيد بمراجعه فلا يُعاد تقييمُ ما مضى بالسعر الجاري. القيدُ
        /// يُرَدُّ وحده لا تُرحَّل الحركة المعاكسة — مرآةُ الردّ هي قيده، ورحيلُ الاثنين
        /// قيدان متعاكسان في اليومية عن وثيقةٍ واحدة. الطلب الثاني لاغٍ لأن صافي
        /// حركات الوثيقة يعود صفراً.
        /// </summary>
        public async Task<bool> ReverseForeignAsync(string referenceType, int referenceId, int? userId, string reason)
        {
            var marker = $"{referenceType}:{referenceId}";
            var rows = await _context.CashBoxEntries.Where(e => e.Reference == marker).ToListAsync();
            if (rows.Count == 0) return false;

            var net = Math.Round(rows.Sum(e => e.Direction == "In" ? e.ForeignAmount : -e.ForeignAmount), 4);
            if (net == 0m) return false;

            var origin = rows.FirstOrDefault(e => e.Direction == (net > 0 ? "In" : "Out")) ?? rows[0];
            // السعرُ من الحركة نفسها لا من سجل الأسعار: دولارٌ قُبظ بألفٍ وخمسمئة ليرة
            // يومَها لا يُرَدّ بألفٍ وأربعمئة لأن السوق تحرّك بعدها.
            var rate = origin.ExchangeRate > 0 ? origin.ExchangeRate : 1m;

            _context.CashBoxEntries.Add(new CashBoxEntry
            {
                AccountCode = origin.AccountCode,
                Currency = origin.Currency,
                ForeignAmount = Math.Abs(net),
                ExchangeRate = rate,
                SypAmount = Math.Round(Math.Abs(net) * rate, 2),
                Direction = net > 0 ? "Out" : "In",
                Source = $"{origin.Source}-reverse",
                Reference = marker,
                Notes = $"عكس — {reason}",
                CreatedAt = DateTime.Now
            });
            await _context.SaveChangesAsync();

            await _accounting.ReverseEntryAsync(ForeignJournalReference(referenceType, referenceId),
                $"عكس قيد عملة أجنبية — {reason}", "auto:foreign-reverse");
            return true;
        }

        private static string ForeignJournalReference(string referenceType, int? referenceId) =>
            $"AUTO-FX-{referenceType}-{referenceId}";

        /// <summary>
        /// عكس الأثر النقدي لوثيقة عند إلغائها: حركة معاكسة بقدر صافي حركاتها، والدفتر
        /// يُرحَّل من مرآة الحركة نفسها. الحذف الصامت كان يترك الصندوق أعلى من الحقيقة —
        /// قياساً على قاعدة التجربة: «صندوق المبيعات» حمل 2,143,949.96 وقاعدة لا تحتوي
        /// فاتورة واحدة. الطلب الثاني لاغٍ لأن الصافي يعود صفراً بعد العكس.
        /// </summary>
        public async Task<bool> ReverseReferenceAsync(string referenceType, int referenceId, int? userId, string reason)
        {
            var rows = await _context.CashBoxTransactions
                .Where(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId)
                .ToListAsync();

            var reversed = false;
            foreach (var group in rows.GroupBy(t => t.CashBoxId))
            {
                var net = Math.Round(group.Sum(t => t.Direction == "In" ? t.Amount : -t.Amount), 2);
                if (net == 0) continue;

                var box = await _context.CashBoxes.FindAsync(group.Key);
                if (box == null) continue;

                // الاتجاه معاكس للصافي، وبلا حاجر «الرصيد غير كافٍ»: الإلغاء يجب أن يمرّ
                // ولو كان الصندوق قد فرّغ بعد الفاتورة، وإلا بقي الانحراف.
                await AddTransactionInternal(box, net > 0 ? "Out" : "In", Math.Abs(net),
                    await CounterAccountOfAsync(group.ToList(), net > 0 ? "In" : "Out"),
                    referenceType, referenceId, $"عكس — {reason}", userId);
                reversed = true;
            }

            return reversed;
        }

        /// <summary>
        /// الحساب الذي يقع عليه العكس. إن كانت مرآة الحركة الأصلية مطبّقة فالمرجع هو
        /// مقابلُها حرفياً (لا تخمين «5501» للصادر)؛ وإن كانت غائبة — ترحيل فشل وقتها —
        /// نعيد نفس الحساب الذي ستختاره المرآة عند التسوية، فيبقى العكس والأصل متقابلين
        /// ولا تتلوّث قائمة الدخل بتصنيف مختلف.
        /// </summary>
        private async Task<int?> CounterAccountOfAsync(List<CashBoxTransaction> rows, string originalDirection)
        {
            // المقابل هو الطرف الآخر من القيد الأصلي: الوارد دائن، والصادر مدين.
            // الاعتماد على الجهة أدقّ من استبعاد كود الصندوق، لأن حساب الصندوق قد يُعاد
            // ربطه بعد ترحيل الحركة فيبدو الطرفان «غير الصندوق» ويُختار النقد خطأً.
            var counterIsCredit = originalDirection == "In";
            var references = rows.Select(t => $"AUTO-CBT-{t.Id}").ToList();

            var posted = await _context.JournalEntryLines
                .Where(l => references.Contains(l.JournalEntry.ReferenceNumber)
                            && (counterIsCredit ? l.Credit : l.Debit) > 0)
                .Select(l => (int?)l.AccountId)
                .FirstOrDefaultAsync();
            if (posted != null) return posted;

            var first = rows[0];
            var fallbackCode = originalDirection == "In"
                ? InCounterFallback.GetValueOrDefault(first.ReferenceType, "4201")
                : (first.ReferenceType == "PurchaseInvoice" ? "1201" : "5501");

            return (await _context.Accounts.FirstOrDefaultAsync(a => a.Code == fallbackCode))?.Id;
        }

        private async Task<CashBoxTransaction> AddTransactionInternal(
            CashBox box, string direction, decimal amount,
            int? accountId, string referenceType, int? referenceId,
            string notes, int? userId)
        {
            if (direction == "In")
                box.Balance += amount;
            else
                box.Balance -= amount;

            var trx = new CashBoxTransaction
            {
                CashBoxId = box.Id,
                Direction = direction,
                Amount = amount,
                BalanceAfter = box.Balance,
                AccountId = accountId,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Date = DateTime.Now,
                Notes = notes,
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            };

            _context.CashBoxTransactions.Add(trx);
            await _context.SaveChangesAsync();

            // كل حركة صندوق تُرحَّل تلقائياً إلى دفتر القيد المزدوج (قيد واحد لكل حركة، محمي من التكرار).
            // حركاتُ التحويل والتصفية تُرحَّل كقيدٍ واحد متوازن للطرفين لا كقيدَين.
            if (!IsPaired(trx.ReferenceType))
                await TryMirrorToLedgerAsync(trx, box);

            return trx;
        }

        /// <summary>كودا حسابين نشطين برحلةٍ واحدة إلى القاعدة، مع سقوطٍ آمن لكلٍّ إلى افتراضه.</summary>
        private async Task<(string, string)> ResolveAccountCodesAsync(
            int? firstId, string firstFallback, int? secondId, string secondFallback)
        {
            var ids = new[] { firstId, secondId }.Where(x => x.HasValue).Select(x => x.Value).Distinct().ToList();
            var found = ids.Count == 0
                ? new Dictionary<int, Account>()
                : await _context.Accounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);

            string Code(int? id, string fallback) =>
                id.HasValue && found.TryGetValue(id.Value, out var acc) && acc.IsActive ? acc.Code : fallback;

            return (Code(firstId, firstFallback), Code(secondId, secondFallback));
        }

        /// <returns>هل صار للحركة قيدٌ في الدفتر الآن — مرحَّلٌ للتوّ أو موجودٌ من قبل.</returns>
        private async Task<bool> TryMirrorToLedgerAsync(CashBoxTransaction trx, CashBox box)
        {
            try
            {
                var reference = $"AUTO-CBT-{trx.Id}";
                if (await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference))
                    return true;

                var counterFallback = trx.Direction == "In"
                    ? InCounterFallback.GetValueOrDefault(trx.ReferenceType, "4201")
                    : (trx.ReferenceType == "PurchaseInvoice" ? "1201" : "5501");
                var (boxCode, counterCode) = await ResolveAccountCodesAsync(
                    box.AccountId, "1101", trx.AccountId, counterFallback);

                var debits = new Dictionary<string, decimal>();
                var credits = new Dictionary<string, decimal>();
                if (trx.Direction == "In")
                {
                    debits[boxCode] = trx.Amount;
                    credits[counterCode] = trx.Amount;
                }
                else
                {
                    debits[counterCode] = trx.Amount;
                    credits[boxCode] = trx.Amount;
                }

                await _accounting.PostJournalEntryAsync(
                    $"[{box.Code}] {trx.Direction} {trx.Amount:N2} — {trx.Notes}",
                    debits, credits, trx.Date, "auto:cashbox", reference);
                return true;
            }
            catch (Exception ex)
            {
                // الحركة النقدية هي الحقيقة التشغيلية ولا تُرفض لأن الدفتر فشل؛
                // الفجوة تُسجَّل في سجل التدقيق ويُعاد ترحيلها يدوياً أو بإعادة الاحتساب.
                _logger.LogError(ex, "فشل ترحيل حركة الصندوق {TrxId} إلى دفتر القيد المزدوج", trx.Id);
                try
                {
                    _context.AuditLogs.Add(new AuditLog
                    {
                        Action = "JournalMirrorFailed",
                        Entity = "CashBoxTransaction",
                        EntityId = trx.Id,
                        Username = "system",
                        Date = DateTime.Now
                    });
                    await _context.SaveChangesAsync();
                }
                catch (Exception auditEx)
                {
                    _logger.LogError(auditEx, "فشل تسجيل فجوة الترحيل للحركة {TrxId}", trx.Id);
                }
                return false;
            }
        }

        /// <summary>
        /// كشف فجوات الدفتر وردمها. الترحيل يحدث لحظة كتابة الحركة فقط، فأي حركة سبقت
        /// تفعيل المحاسبة أو فشل ترحيلها (الاستثناء يُبتلع عمداً) تبقى مالاً في الصندوق
        /// بلا قيد: قياساً على قاعدة التجربة بقيت حركتا تجديد بلا قيود من أصل 12 حركة.
        /// الطلب افتراضياً قراءة فقط، والترحيل محمي من التكرار بمرجع AUTO-CBT-{id}.
        /// </summary>
        public async Task<object> ReconcileLedgerAsync(bool apply = false, int take = 2000)
        {
            if (take < 1) take = 1;
            if (take > 5000) take = 5000;

            const string stem = "AUTO-CBT-";

            var mirrored = (await _context.JournalEntries
                    .Where(e => e.ReferenceNumber.StartsWith(stem))
                    .Select(e => e.ReferenceNumber)
                    .ToListAsync())
                .ToHashSet();

            var candidates = await _context.CashBoxTransactions
                .Include(t => t.CashBox)
                .Where(t => t.ReferenceType != "Transfer" && t.ReferenceType != "Settlement")
                .OrderBy(t => t.Id)
                .Take(take)
                .ToListAsync();

            var missing = candidates.Where(t => !mirrored.Contains(stem + t.Id)).ToList();

            var repaired = 0;
            if (apply)
            {
                foreach (var trx in missing)
                {
                    // المرآة تُخبر بنفسها ما رحّلته: كانت كل حركةٍ تُسأل القاعدة بعدها
                    // «هل ظهر قيدك؟» فتصير رحلةً إضافية على ألف حركةٍ في الترميم.
                    if (trx.CashBox == null) continue;
                    if (await TryMirrorToLedgerAsync(trx, trx.CashBox)) repaired++;
                }
            }

            return new
            {
                scanned = candidates.Count,
                missing = missing.Count,
                repaired,
                applied = apply,
                capReached = candidates.Count == take,
                message = apply
                    ? $"رُحِّل {repaired} قيداً"
                    : "قراءة فقط — أعد الطلب بـ apply=true للترحيل"
            };
        }
    }
}
