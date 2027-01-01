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
        private readonly AuditService _audit;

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
            BranchScopeService branches, ILogger<CashBoxService> logger, AuditService audit)
        {
            _context = context;
            _accounting = accounting;
            _branches = branches;
            _logger = logger;
            _audit = audit;
        }

        /// <summary>
        /// عهدَةُ الصندوق: من يحمل النقدَ لا يُشاركُه من لا يحمله. صندوقُ الشركة (بلا
        /// حامل) مشاعٌ لكل الموظّفين، وعهدةُ موظّفٍ لا يُقيَّد فيها ولا منها إلا حاملُها
        /// أو مشرفٌ صريح. الفحصُ في الخادم لا في الشاشة: من يرسل معرّفَ صندوقٍ زميلٍ
        /// بيده لا يمرّ.
        /// </summary>
        private static void EnsureCustodyAllowed(
            int? custodianUserId, string boxName, int? actorUserId, bool actorIsSupervisor)
        {
            if (custodianUserId == null) return;
            if (actorIsSupervisor) return;
            if (actorUserId.HasValue && actorUserId.Value == custodianUserId.Value) return;
            throw Rejection.Forbidden(
                $"«{boxName}» عهدَةُ موظّفٍ آخر — لا يُقيَّد فيها أو منها إلا حاملُ العهدة، " +
                "أو مشرفٌ بتصفيةٍ مسجّلة");
        }

        private static void EnsureCustodyAllowed(
            CashBox box, int? actorUserId, bool actorIsSupervisor)
            => EnsureCustodyAllowed(box?.CustodianUserId, box?.Name, actorUserId, actorIsSupervisor);

        /// <summary>
        /// بوّابةٌ لمن يختار الصندوق بنفسه خارج مسارات التسوية (كصندوق المحفظة)، كي
        /// تبقى قاعدة العهدة واحدةً في النظام لا نسخةً ثانية تُصلَح وحدها.
        /// </summary>
        public void EnsureCustody(CashBox box, int? actorUserId, bool actorIsSupervisor = false)
            => EnsureCustodyAllowed(box, actorUserId, actorIsSupervisor);

        /// <summary>
        /// أبوابُ يدِ المالِ محمولةٌ مرةً واحدةً في الرحلةِ: عكسُ تسويةٍ يسألُ عن أربعةِ
        /// صناديقَ، فلا معنى لأن يُعيدَ قراءةَ صفِّ الموظفِ وقالبِهِ ومنحِهِ أربعَ مراتٍ
        /// ليُجابَ عن قرارٍ واحدٍ. والفارغُ هنا ليس «لا إذنَ»: إنَّهُ لا إذنَتْ لأنَّ لا
        /// يدَ — ومن لا معرّفَ في الطلبِ لا يتجاوزُ عهدةَ أحدٍ.
        /// </summary>
        private readonly Dictionary<int?, (bool Custody, bool Wide, bool Rate)> _moneyDoors = new();

        private async Task<(bool Custody, bool Wide, bool Rate)> MoneyDoorsAsync(int? userId)
        {
            // لا يدَ ⇒ لا وكالةَ: مسارُ النظامِ (بلا مستخدمٍ في الطلبِ) يُجابُ بلا صفرٍ،
            // فلا يُستفتحُ بابٌ باسمِ صفٍّ غيرِ موجودٍ في القاموسِ.
            if (userId == null) return (false, false, false);

            if (_moneyDoors.TryGetValue(userId, out var cached)) return cached;

            var codes = await MoneyAuthority.CodesAsync(_context, userId);
            var doors = (codes.Contains(MoneyAuthority.CustodyOverride),
                         codes.Contains(MoneyAuthority.WideScopeWrite),
                         codes.Contains(MoneyAuthority.RateOverride));
            _moneyDoors[userId] = doors;
            return doors;
        }

        /// <summary>
        /// بابُ الكنترولراتِ: اليدُ التي تملكُ عكسَ مالٍ في عهدةِ غيرِها. لا تُقرأُ من اسمِ
        /// الوظيفةِ في العمودِ ولا من <c>User.IsInRole</c>، بل من الرمزِ الذي تسمّيهِ شاشةُ
        /// الصلاحياتِ — فتُغلَقُ بيدِ مديرٍ ينزعُها وتُفتَحُ بيدٍ يمنحُها، بلا تعديلِ شيفرةٍ.
        /// </summary>
        public async Task<bool> MayOverrideCustodyAsync(int? userId)
        {
            var doors = await MoneyDoorsAsync(userId);
            return doors.Custody;
        }

        /// <summary>
        /// المحورُ الثاني من حركةِ المالِ — مركزُ الصندوقِ — بسؤالٍ واحدٍ لا ثمانيةٍ:
        /// النطاقُ الشاملُ قراءةٌ، أما الكتابةُ النقديةُ في مركزٍ غيرِ مركزِ الموظفِ
        /// فَرمزٌ صريحٌ «cashboxes.scope.wide». لا يُسألُ القرصُ حين لا طلبَ مُدارٌ
        /// (سياقُ النظامِ)، ولا حين لا مركزَ للصندوقِ (جيبُ الشركةِ مشاعٌ).
        /// </summary>
        private async Task EnsureCenterWritableAsync(int? branchId, int? userId, string what)
        {
            if (branchId == null) return;
            var doors = await MoneyDoorsAsync(userId);
            _branches.EnsureCenterWritable(await _branches.CurrentAsync(), branchId, what, doors.Wide);
        }

        private async Task EnsureCenterWritableAsync(CashBox box, int? userId, string what)
        {
            if (box == null) return;
            await EnsureCenterWritableAsync(box.BranchId, userId, what);
        }

        /// <summary>
        /// سؤالُ الرؤيةِ في مسارِ المالِ يُجابُ من الرمزِ نفسِهِ الذي يُجابُ منهُ سؤالُ
        /// اليدِ، لا من لقبٍ في عمودِ الوظيفةِ: من نُزِعَ عنهُ الرمزُ لا يلمسُ الجيبَ ولا
        /// يراهُ، ومن أُعطيَهُ يمرُّ من السؤالينِ معاً. بلا هذا كانَ الرمزُ يفتحُ البابَ
        /// ويُغلِقُ الصندوقُ في وجهِ حامِلِهِ برسالةٍ تسمّي المركزَ والسببُ العهدةُ.
        /// </summary>
        private async Task EnsureBoxSightAsync(BranchScope scope, int? branchId, int? custodianId,
            string what, int? actorUserId, bool custodyAuthorized = false)
        {
            var opens = custodyAuthorized || (await MoneyDoorsAsync(actorUserId)).Custody;
            _branches.EnsureAssetVisible(scope, branchId, what, custodianId, opens);
        }

        /// <summary>
        /// الحارسُ الواحدُ لكلِّ حركةِ مالٍ في صندوقٍ معروفٍ: العهدةُ برمزٍ صريحٍ، والمركزُ
        /// بنطاقٍ مصرَّحٍ بهِ لا باسمِ وظيفةٍ.
        ///
        /// لِمَ كانَ هذا الحارسُ ناقصاً في مساراتِ العكسِ؟ لأنَّ العكسَ وُلِدَ لاحقاً على
        /// أطرافِ الإلغاءِ (حذفُ فاتورةٍ، تراجعُ تجديدٍ) لا في جسدِ الإثباتِ، فبقيَ
        /// «PostReferenceInTransactionAsync» يسألُ «أنتَ صاحبُ اليدِ؟» وتُجيبُ كنسةُ
        /// العكسِ بلا سؤالٍ: موظفٌ يقرعُ «DELETE /sales-invoices/5» يُخرجُ نقداً من عهدةِ
        /// زميلِهِ لأنَّ البابَ الذي قبضَ محروسٌ والبابَ الذي نقَضَ غيرُهُ. القياسُ على
        /// الصفيحةِ (الجولةُ الرابعةُ T1/T2/T3): الرصيدُ نقصَ والقيدُ انعكسَ والسندُ محِيَ،
        /// بيدٍ لا تحملُ العهدةَ ولا الرمزَ.
        /// </summary>
        private async Task EnsureMoneyDoorAsync(CashBox box, int? userId, bool actorIsSupervisor, string what)
        {
            EnsureCustodyAllowed(box, userId, actorIsSupervisor);
            await EnsureCenterWritableAsync(box, userId, what);
        }

        private async Task EnsureMoneyPathAsync(CashBox box, int? userId, string what)
        {
            var doors = await MoneyDoorsAsync(userId);
            await EnsureMoneyDoorAsync(box, userId, doors.Custody, what);
        }

        /// <summary>
        /// كلُّ صندوقٍ يلمسُهُ العكسُ يُفحصُ، لا أولُها: فاتورةٌ قُبِضَت في عهدةٍ ثم حُوِّلَ
        /// مقابلُها إلى صندوقِ المركزِ حركةٌ في جيبينِ، وحارسٌ ينظرُ إلى واحدٍ منهما يتركُ
        /// الآخرَ بلا سؤالٍ. والفحصُ كلُّهُ قبلَ أيِّ قلمٍ — الرفضُ الذي بعدَ أن نقصَ
        /// الرصيدُ يتركُ نصفَ حركةٍ لا عكسَها ولا أصلَها.
        /// </summary>
        private async Task EnsureMoneyPathsAsync(IEnumerable<CashBox> boxes, int? userId, string what)
        {
            var distinct = new List<CashBox>();
            foreach (var box in boxes)
            {
                if (box == null || distinct.Any(b => b.Id == box.Id)) continue;
                distinct.Add(box);
            }

            foreach (var box in distinct)
                await EnsureMoneyPathAsync(box, userId, what);
        }

        public async Task<List<CashBoxDto>> GetAll()
        {
            var scope = await _branches.CurrentAsync();
            var visible = await _branches.VisibleCashBoxIdsAsync(scope);

            var q = _context.CashBoxes.Include(c => c.Account).AsQueryable();
            // الصندوق العام وصندوق مركزه وعهدَةُ يده — وما عداها صندوقُ جار.
            if (visible != null) q = q.Where(b => visible.Contains(b.Id));

            // ترتيبٌ يقرأه المحاسبُ من أعلى: صناديق الشركة أولاً (الرئيسي منها في
            // القمّة)، ثم عهدُ الموظفين مجموعةً واحدةً لكلِّ حاملٍ، وفي كلِّ عهدةٍ
            // الليرةُ قبل الدولار. الترتيبُ بالمعرّفِ وحده كان يخلط العهد بين
            // صناديق الشركة كلّما أُنشئ موظّفٌ جديد.
            var rows = await q.ToListAsync();
            rows = rows
                .OrderBy(b => b.CustodianUserId.HasValue ? 1 : 0)
                .ThenByDescending(b => b.IsMain)
                .ThenBy(b => b.CustodianUserId ?? 0)
                .ThenBy(b => string.Equals(b.Currency, "SYP", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(b => b.Id)
                .ToList();

            return await MapAsync(rows);
        }

        public async Task<CashBoxDto> GetById(int id)
        {
            var c = await _context.CashBoxes.Include(x => x.Account).FirstOrDefaultAsync(x => x.Id == id);
            if (c == null) return null;
            var seen = await _branches.CurrentAsync();
            await EnsureBoxSightAsync(seen, c.BranchId, c.CustodianUserId, "الصندوق", seen?.UserId);
            return (await MapAsync(new List<CashBox> { c })).First();
        }

        /// <summary>
        /// دفترُ صندوقِ الجار لا يُقرأ بطلبٍ من هنا ولو عُرف رقمُه: القراءةَ بالـ id
        /// لا تردعها القائمة المرشَّحة.
        /// </summary>
        private async Task EnsureBoxVisibleAsync(int cashBoxId)
        {
            var scope = await _branches.CurrentAsync();
            if (scope == null) return;

            var box = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.Id == cashBoxId)
                .Select(b => new { b.BranchId, b.CustodianUserId })
                .FirstOrDefaultAsync();
            if (box == null) return;
            await EnsureBoxSightAsync(scope, box.BranchId, box.CustodianUserId, "الصندوق", scope.UserId);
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
                Currency = c.Currency,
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

            var currency = InvoiceCurrency.Normalize(dto.Currency);
            await EnsureAccountCurrencyAsync(dto.AccountId, currency);

            var box = new CashBox
            {
                Code = dto.Code.Trim().ToUpper(),
                Name = dto.Name.Trim(),
                Currency = currency,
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
            await EnsureBoxSightAsync(scope, box.BranchId, box.CustodianUserId, "الصندوق",
                scope?.UserId);

            var (custodian, custodianBranch) = await ResolveCustodianAsync(dto.CustodianUserId, scope);
            if (dto.IsMain || box.IsMain) await GuardMainAsync(dto.IsMain, id);

            var currency = InvoiceCurrency.Normalize(box.Currency);
            await EnsureAccountCurrencyAsync(dto.AccountId, currency);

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
        public async Task<CashBoxTransaction> ManualMovement(
            ManualCashMovementDto dto, int? userId, bool actorIsSupervisor = false)
        {
            var box = await _context.CashBoxes.FindAsync(dto.CashBoxId);
            if (box == null || !box.IsActive)
                throw Rejection.BadRequest("الصندوق غير موجود أو غير نشط");
            // الحركة يدٌ تدخل الصندوق: لا تُقرأ دفاترُ الجار فحسب، لا تُكتب أيضاً.
            EnsureCustodyAllowed(box, userId, actorIsSupervisor);
            await EnsureBoxSightAsync(await _branches.CurrentAsync(), box.BranchId,
                box.CustodianUserId, "الصندوق", userId, actorIsSupervisor);
            await EnsureCenterWritableAsync(box, userId, "حركةُ صندوقٍ يدويةٌ");

            var dir = dto.Direction?.Trim();
            if (dir != "In" && dir != "Out")
                throw Rejection.BadRequest("الاتجاه يجب أن يكون In أو Out");

            if (dir == "Out" && box.Balance < dto.Amount)
                throw Rejection.Conflict("رصيد الصندوق غير كافٍ");

            return await SettleReferenceAsync(
                box.Id, dir, dto.Amount, box.Currency, box.Currency,
                dto.AccountId, "Manual", null, dto.Notes, userId,
                actorIsSupervisor: actorIsSupervisor);
        }

        private async Task EnsureAccountCurrencyAsync(int? accountId, string currency)
        {
            if (!accountId.HasValue) return;
            var code = await _context.Accounts
                .Where(a => a.Id == accountId.Value)
                .Select(a => a.Code)
                .FirstOrDefaultAsync();
            if (code == null) throw Rejection.BadRequest("حساب الصندوق غير موجود");

            var cur = InvoiceCurrency.Normalize(currency);
            var foreignAccount = code is "1103" or "1105";
            var baseAccount = code is "1101" or "1102" or "1104";
            if (foreignAccount && cur == InvoiceCurrency.Base)
                throw Rejection.BadRequest("حساب صندوق العملات لا يمكن ربطه بصندوق ليرة");
            if (baseAccount && cur != InvoiceCurrency.Base)
                throw Rejection.BadRequest("حساب النقدية أو البنك لا يمكن ربطه بصندوق عملة أجنبية");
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
        public async Task Transfer(CashBoxTransferDto dto, int? userId, bool actorIsSupervisor = false)
        {
            using var tx = await _context.Database.BeginTransactionAsync();
            CashBox from = null, to = null;
            CashBoxTransaction inTrx = null;
            try
            {
                (from, to, inTrx) = await TransferPairAsync(dto.FromCashBoxId, dto.ToCashBoxId,
                    dto.Amount, "Transfer", null, dto.Notes, userId,
                    actorIsSupervisor: actorIsSupervisor);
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
            int? referenceId, string notes, int? userId, bool requireFunds = true,
            bool actorIsSupervisor = false)
        {
            if (fromId == toId)
                throw Rejection.BadRequest("لا يمكن التحويل لنفس الصندوق");
            if (amount <= 0)
                throw Rejection.BadRequest("المبلغ يجب أن يكون أكبر من صفر");

            var from = await _context.CashBoxes.FindAsync(fromId);
            var to = await _context.CashBoxes.FindAsync(toId);
            if (from == null || to == null)
                throw Rejection.BadRequest("أحد الصندوقين غير موجود");
            // التحويل ينقل نقداً بين طرفين: أحدهما خارج مراكزه فالتحويل تسريبٌ لا
            // تسوية، ويُرفَض قبل أن تُفتح المعاملة.
            // وجهةُ المال هنا: صندوقُ عهدةٍ لا يُفرَّغ ولا يُملأ بيدٍ غير حاملها.
            EnsureCustodyAllowed(from, userId, actorIsSupervisor);
            EnsureCustodyAllowed(to, userId, actorIsSupervisor);
            var scope = await _branches.CurrentAsync();
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "الصندوق المُصدِر", userId, actorIsSupervisor);
            await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                "الصندوق المستلِم", userId, actorIsSupervisor);
            await EnsureCenterWritableAsync(from, userId, "تحويلٌ صادرٌ");
            await EnsureCenterWritableAsync(to, userId, "تحويلٌ واردٌ");
            if (!from.IsActive || !to.IsActive)
                throw Rejection.Conflict("أحد الصندوقين غير نشط");
            if (InvoiceCurrency.Normalize(from.Currency) != InvoiceCurrency.Normalize(to.Currency))
                throw Rejection.Conflict("لا يُحوَّل المال بين صندوقين بعملتين مختلفتين — استخدم حركة صرف مستقلة");
            // الحاجرُ اختياري لأن التراجع عن تصفية يجب أن يمرّ ولو كان الصندوق
            // المستلِم قد فرّغ بعدها، وإلا بقي الانحراف في الدفتر دائماً.
            if (requireFunds && from.Balance < amount)
                throw Rejection.Conflict("رصيد صندوق المصدر غير كافٍ");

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
                var baseAmount = inTrx.BaseAmount != 0m ? inTrx.BaseAmount : inTrx.Amount;
                await _accounting.PostJournalEntryAsync(description,
                    new Dictionary<string, decimal> { { toCode, baseAmount } },
                    new Dictionary<string, decimal> { { fromCode, baseAmount } },
                    inTrx.Date, "auto:cashbox", reference);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "فشل ترحيل التحويل إلى الدفتر (حركة {TrxId})", inTrx.Id);
            }
        }

        /// <summary>
        /// تفريغُ عهدةِ موظّفٍ بسندٍ من مرحلتين: يُخصَمُ من العهدة ما طُلبَ تفريغُه — وكلُّ
        /// الكتابيِّ حين لا يُسمَّى رقمٌ — والصندوقُ الرئيسي يستلم المعدودَ فعلاً فقط، والفرقُ
        /// يُقيَّد ذمةً على الموظف (1402 عجزاً) أو إيراداً مسجَّلاً (4202 زيادةً). الحركاتُ
        /// والقيدُ في معاملة المستدعي نفسها: فشلُ القيد يُسقط الحركة ولا يترك نقداً بلا قيد.
        /// </summary>
        public async Task<(CashBox From, CashBox To, decimal BookAmount, CashBoxTransaction OutTrx, CashBoxTransaction InTrx)> HandoverPairAsync(
            int fromId, int toId, decimal countedAmount, int referenceId,
            string notes, int? userId, bool actorIsSupervisor = false, decimal? handoverAmount = null)
        {
            if (fromId == toId)
                throw Rejection.BadRequest("لا يمكن التحويل لنفس الصندوق");
            countedAmount = Math.Round(countedAmount, 2);
            if (countedAmount < 0m)
                throw Rejection.BadRequest("المبلغ المعدود لا يكون سالباً");

            var from = await LockBoxAsync(fromId);
            var to = await LockBoxAsync(toId);
            if (from == null || to == null)
                throw Rejection.BadRequest("أحد الصندوقين غير موجود");
            EnsureCustodyAllowed(from, userId, actorIsSupervisor);
            EnsureCustodyAllowed(to, userId, actorIsSupervisor);
            var scope = await _branches.CurrentAsync();
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "الصندوق المُصدِر", userId, actorIsSupervisor);
            await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                "الصندوق المستلِم", userId, actorIsSupervisor);
            // سندُ العهدةِ يحرّكُ جيبينِ في مركزينِ قد يفترقانِ: الطرفانِ يُسألانِ، لا
            // مصدرُ المالِ وحدَهُ.
            await EnsureCenterWritableAsync(from, userId, "تفريغُ عهدةٍ صادرٌ");
            await EnsureCenterWritableAsync(to, userId, "تفريغُ عهدةٍ واردٌ");
            if (!from.IsActive || !to.IsActive)
                throw Rejection.Conflict("أحد الصندوقين غير نشط");
            if (InvoiceCurrency.Normalize(from.Currency) != InvoiceCurrency.Normalize(to.Currency))
                throw Rejection.Conflict("لا يُحوَّل المال بين صندوقين بعملتين مختلفتين — استخدم حركة صرف مستقلة");

            var bookAmount = Math.Round(from.Balance, 2);
            if (bookAmount <= 0m)
                throw Rejection.Conflict($"لا رصيد في «{from.Name}» لتفريغه");

            // الجزئيُّ يُقاسُ على الرصيدِ بعدَ قفلِ الصفِّ لا على ما قرأَهُ الطالبُ عندَ
            // الطلبِ: في أثناءِ الانتظارِ يُحصَّلُ أكثرُ أو يُنفَقُ، واليدُ التي تخصمُ
            // لا تُخصمُ من رقمٍ قديمٍ بل مما في الصندوقِ الآنَ.
            var outAmount = bookAmount;
            if (handoverAmount.HasValue)
            {
                outAmount = Math.Round(handoverAmount.Value, 2);
                if (outAmount <= 0m)
                    throw Rejection.BadRequest("مبلغُ التفريغِ الجزئيِّ يجبُ أن يكونَ أكبرَ من صفرٍ");
                if (outAmount > bookAmount)
                    throw Rejection.Conflict(
                        $"المطلوبُ تفريغُهُ {outAmount:N2} أعلى من رصيدِ «{from.Name}» الآنَ ({bookAmount:N2}) — أعِدِ الطلبَ بالرقمِ الحاضرِ");
            }

            var reference = $"AUTO-STL-{referenceId}";
            if (await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference))
                throw Rejection.Conflict($"قيد السند «{reference}» مرحَّل من قبل — السند لا يُعتمد مرتين");

            var note = (notes ?? "").Trim();
            var outTrx = await AddTransactionInternal(from, "Out", outAmount, null, "Settlement",
                referenceId, $"تفريغ عهدة — {note}".Trim(), userId);
            CashBoxTransaction inTrx = null;
            if (countedAmount > 0m)
                inTrx = await AddTransactionInternal(to, "In", countedAmount, null, "Settlement",
                    referenceId, $"استلام عهدة — {note}".Trim(), userId);

            var bookBase = outTrx.BaseAmount != 0m ? outTrx.BaseAmount : outAmount;
            var countedBase = inTrx != null
                ? (inTrx.BaseAmount != 0m ? inTrx.BaseAmount : countedAmount)
                : 0m;

            var currency = InvoiceCurrency.Normalize(from.Currency);
            var fallback = InvoiceCurrency.LedgerAccountFor(currency, InvoiceCurrency.Cash);
            var (fromCode, toCode) = await ResolveAccountCodesAsync(
                from.AccountId, fallback, to.AccountId, fallback);

            var debits = new Dictionary<string, decimal>();
            var credits = new Dictionary<string, decimal>();
            if (outAmount > countedAmount)
            {
                // عجز: المدينُ الصندوقُ الرئيسيُّ بالمعدودِ + ذممُ الموظفينَ بالفرقِ، والدائنُ ما خرجَ من العهدةِ.
                if (countedBase > 0m) debits[toCode] = countedBase;
                debits["1402"] = Math.Round(bookBase - countedBase, 2);
                credits[fromCode] = bookBase;
            }
            else if (countedAmount > outAmount)
            {
                // زيادة: المدينُ الرئيسيُّ بالمعدودِ، والدائنُ ما خرجَ من العهدةِ + إيرادُ زيادةِ الصندوقِ بالفرقِ.
                debits[toCode] = countedBase;
                credits[fromCode] = bookBase;
                credits["4202"] = Math.Round(countedBase - bookBase, 2);
            }
            else
            {
                debits[toCode] = countedBase;
                credits[fromCode] = bookBase;
            }

            await _accounting.PostJournalEntryAsync(
                $"تفريغ عهدة: {from.Name} ← {to.Name} — مُخرَج {outAmount:N2} من كتابي {bookAmount:N2} / معدود {countedAmount:N2}" +
                (note.Length == 0 ? "" : $" — {note}"),
                debits, credits, DateTime.Now, "auto:cashbox", reference);

            return (from, to, bookAmount, outTrx, inTrx);
        }

        /// <summary>
        /// تراجعٌ عن تفريغ عهدةٍ بمرحلتين: يعيدُ إلى العهدةِ ما خرجَ منهُ فعلياً — وكلُّ
        /// الكتابيِّ في السندِ الكاملِ — ويستردّ المعدودَ من الصندوق الرئيسي، ويعكس ذمةَ
        /// العجز (1402) أو إيرادَ الزيادة (4202) في القيد نفسه، كلُّه داخل معاملة المستدعي.
        /// </summary>
        public async Task ReverseHandoverAsync(
            int fromId, int toId, decimal bookAmount, decimal countedAmount,
            decimal shortageAmount, decimal surplusAmount, int referenceId,
            // الافتتاحُ مغلقٌ لا مفتوحٌ: من نسِيَ العلمَ عندَ النداءِ يقفُ عندَ بابِ العهدةِ،
            // ولا يُمحى أثرُ سندٍ بصفةٍ لم تُسمَّ.
            string notes, int? userId, bool actorIsSupervisor = false)
        {
            if (fromId == toId)
                throw Rejection.BadRequest("لا يمكن التحويل لنفس الصندوق");
            bookAmount = Math.Round(bookAmount, 2);
            countedAmount = Math.Round(countedAmount, 2);
            if (bookAmount <= 0m)
                throw Rejection.BadRequest("مبلغ التراجع يجب أن يكون أكبر من صفر");

            var from = await LockBoxAsync(fromId);
            var to = await LockBoxAsync(toId);
            if (from == null || to == null)
                throw Rejection.BadRequest("أحد الصندوقين غير موجود");
            EnsureCustodyAllowed(from, userId, actorIsSupervisor);
            EnsureCustodyAllowed(to, userId, actorIsSupervisor);
            var scope = await _branches.CurrentAsync();
            await EnsureBoxSightAsync(scope, from.BranchId, from.CustodianUserId,
                "الصندوق المُصدِر", userId, actorIsSupervisor);
            await EnsureBoxSightAsync(scope, to.BranchId, to.CustodianUserId,
                "الصندوق المستلِم", userId, actorIsSupervisor);
            // سندُ العهدةِ يحرّكُ جيبينِ في مركزينِ قد يفترقانِ: الطرفانِ يُسألانِ، لا
            // مصدرُ المالِ وحدَهُ.
            await EnsureCenterWritableAsync(from, userId, "تفريغُ عهدةٍ صادرٌ");
            await EnsureCenterWritableAsync(to, userId, "تفريغُ عهدةٍ واردٌ");
            if (!from.IsActive || !to.IsActive)
                throw Rejection.Conflict("أحد الصندوقين غير نشط");
            if (InvoiceCurrency.Normalize(from.Currency) != InvoiceCurrency.Normalize(to.Currency))
                throw Rejection.Conflict("لا يُحوَّل المال بين صندوقين بعملتين مختلفتين — استخدم حركة صرف مستقلة");

            var reference = $"AUTO-STL-REV-{referenceId}";
            if (await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == reference))
                throw Rejection.Conflict($"قيد تراجع السند «{reference}» مرحَّل من قبل");

            var note = (notes ?? "").Trim();
            var fromInTrx = await AddTransactionInternal(from, "In", bookAmount, null, "Settlement",
                referenceId, $"تراجع عن تفريغ عهدة — {note}".Trim(), userId);
            CashBoxTransaction toOutTrx = null;
            if (countedAmount > 0m)
                toOutTrx = await AddTransactionInternal(to, "Out", countedAmount, null, "Settlement",
                    referenceId, $"تراجع عن استلام عهدة — {note}".Trim(), userId);

            var bookBase = fromInTrx.BaseAmount != 0m ? fromInTrx.BaseAmount : bookAmount;
            var countedBase = toOutTrx != null
                ? (toOutTrx.BaseAmount != 0m ? toOutTrx.BaseAmount : countedAmount)
                : 0m;

            var currency = InvoiceCurrency.Normalize(from.Currency);
            var fallback = InvoiceCurrency.LedgerAccountFor(currency, InvoiceCurrency.Cash);
            var (fromCode, toCode) = await ResolveAccountCodesAsync(
                from.AccountId, fallback, to.AccountId, fallback);

            var debits = new Dictionary<string, decimal>();
            var credits = new Dictionary<string, decimal>();
            if (shortageAmount > 0m)
            {
                debits[fromCode] = bookBase;
                if (countedBase > 0m) credits[toCode] = countedBase;
                credits["1402"] = Math.Round(bookBase - countedBase, 2);
            }
            else if (surplusAmount > 0m)
            {
                debits[fromCode] = bookBase;
                debits["4202"] = Math.Round(countedBase - bookBase, 2);
                credits[toCode] = countedBase;
            }
            else
            {
                debits[fromCode] = bookBase;
                credits[toCode] = countedBase;
            }

            await _accounting.PostJournalEntryAsync(
                $"تراجع عن تفريغ عهدة: {to.Name} ← {from.Name} — {bookAmount:N2}" +
                (note.Length == 0 ? "" : $" — {note}"),
                debits, credits, DateTime.Now, "auto:cashbox", reference);
        }

        public async Task<List<CashBoxTransactionDto>> GetTransactions(int cashBoxId, int page = 1, int pageSize = 50)
        {
            // البابُ هنا يُرجعُ قائمةً عاريةً فلا يُرى في الجوابِ إلا عددُ الأسطرِ: «pageSize=0»
            // كانت «لا حركةَ في الصندوقِ» لا «صفحتي الافتراضيةُ»، و«-5» LIMIT سالبةٌ فاستثناءٌ.
            page = Paging.Page(page);
            pageSize = Paging.Size(pageSize, 50);

            await EnsureBoxVisibleAsync(cashBoxId);
            return await _context.CashBoxTransactions
                .Include(t => t.CashBox)
                .Include(t => t.Account)
                .Where(t => t.CashBoxId == cashBoxId)
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(t => new CashBoxTransactionDto
                {
                    Id = t.Id,
                    CashBoxId = t.CashBoxId,
                    CashBoxName = t.CashBox.Name,
                    Direction = t.Direction,
                    Amount = t.Amount,
                    Currency = t.Currency,
                    SourceCurrency = t.SourceCurrency,
                    SourceAmount = t.SourceAmount,
                    ExchangeRate = t.ExchangeRate,
                    SettlementRate = t.SettlementRate,
                    BaseAmount = t.BaseAmount,
                    ReversesTransactionId = t.ReversesTransactionId,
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

        /// <summary>قبض أو دفع بعملة الصندوق نفسه عبر مسار التسوية الموحّد.</summary>
        public async Task<CashBoxTransaction> PostReference(
            int cashBoxId, string direction, decimal amount,
            int? accountId, string referenceType, int? referenceId,
            string notes, int? userId, bool actorIsSupervisor = false)
        {
            var box = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.Id == cashBoxId)
                .Select(b => new { b.Currency })
                .FirstOrDefaultAsync();
            if (box == null) throw new Exception("الصندوق غير موجود");

            return await SettleReferenceAsync(
                cashBoxId, direction, amount, box.Currency, box.Currency,
                accountId, referenceType, referenceId, notes, userId,
                actorIsSupervisor: actorIsSupervisor);
        }

        /// <summary>صندوقٌ مُرشَّحٌ لتسوية مستند: الرصيدُ لا يتحرّك هنا، الصندوقُ يُختار فقط.</summary>
        public sealed class SettlementBox
        {
            public int Id;
            public string Code;
            public string Currency;
            public int? BranchId;
        }

        /// <summary>
        /// جيبُ قبضٍ لمستندٍ ليرّي — باقةٌ أو فاتورةُ اشتراك: صندوقٌ صريحٌ يُكرَّم، وإن
        /// طُولبت عملةٌ خالفَته رُفض قبل أن يُكتب. وبلا صندوقٍ تُلتمس عملةُ الدفع المطلوبة
        /// باسمها المفضّل، وبلا تلك يبقى صندوقُ التفعيلات هو الجيبَ الافتراضي كما كان.
        /// الاختيارُ لا يحرّك رصيداً — المالُ يدخل في SettleReferenceAsync وحده.
        /// </summary>
        public async Task<CashBox> PickReceiptBoxAsync(
            int? cashBoxId, int? branchId, string settlementCurrency,
            string preferredCode, string fallbackCode = "ACT",
            int? actorUserId = null, bool actorIsSupervisor = false)
        {
            var cur = string.IsNullOrWhiteSpace(settlementCurrency)
                ? null
                : InvoiceCurrency.Normalize(settlementCurrency);

            if (cashBoxId.HasValue && cashBoxId.Value > 0)
            {
                var chosen = await _context.CashBoxes
                    .FirstOrDefaultAsync(c => c.Id == cashBoxId.Value && c.IsActive);
                if (chosen == null)
                    throw Rejection.BadRequest("الصندوق غير موجود أو غير نشط");
                var chosenCurrency = InvoiceCurrency.Normalize(chosen.Currency);
                if (cur != null && cur != chosenCurrency)
                    throw Rejection.BadRequest(
                        $"الصندوق المُختار بـ{InvoiceCurrency.Label(chosenCurrency)} والدفعُ مطلوبٌ بـ{InvoiceCurrency.Label(cur)} — " +
                        "اختر صندوقَ عملته أو اتركه ليُختار تلقائياً");
                InvoiceCurrency.EnsureWalletBoxMatches(chosen.Code, chosenCurrency);
                EnsureCustodyAllowed(chosen, actorUserId, actorIsSupervisor);
                // الرفضُ عندَ الانتقاءِ لا بعدَ كتابةِ المستندِ: قبضٌ يُرفَضُ في آخرِ
                // سطرٍ من معاملةٍ يتركُ فاتورةً بلا مالٍ وذمّةً مفتوحة.
                await EnsureCenterWritableAsync(chosen, actorUserId, "قبضٌ في صندوقٍ من");
                return chosen;
            }

            // عهدتُه أولاً: قبضٌ بيد الموظّف لا يذهب إلى جيب الشركة ما دام له جيبٌ
            // بالعملة نفسها، وإلا صار الجردُ يقارن رفّاً بما في جيبٍ آخر.
            if (actorUserId.HasValue)
            {
                var wantedCur = cur ?? InvoiceCurrency.Base;
                var mine = await _context.CashBoxes.FirstOrDefaultAsync(c =>
                    c.CustodianUserId == actorUserId.Value && c.IsActive && c.Currency == wantedCur);
                if (mine != null) return mine;
            }

            // عملةٌ مطلوبةٌ صراحةً: الليرةُ تُطلب من صندوق التفعيلات أولاً لأن الاشتراكات
            // تجتمع فيه، والدولارُ من صندوقه باسمه. ومن لا جيبَ له بالعملة يُرفض — قبضُ
            // الدولار في رفٍّ ليريٍ يقرأه صاحبه في الجردِ كذباً.
            if (cur != null)
            {
                var wanted = string.IsNullOrWhiteSpace(preferredCode)
                    ? (cur == InvoiceCurrency.Base ? fallbackCode : cur)
                    : preferredCode.Trim().ToUpperInvariant();
                var picked = await PickSettlementBoxAsync(null, branchId, cur, null, wanted,
                    actorUserId: actorUserId, actorIsSupervisor: actorIsSupervisor,
                    preferCustody: true);
                if (picked == null)
                    throw Rejection.BadRequest(
                        $"لا صندوقُ قبضٍ نشطٌ بـ{InvoiceCurrency.Label(cur)} في متناولك — " +
                        "أنشئ صندوقاً بتلك العملة أو اختر صندوقاً بعينِه");
                return await _context.CashBoxes.FirstAsync(c => c.Id == picked.Id);
            }

            var box = await _context.CashBoxes
                .FirstOrDefaultAsync(c => c.Code == fallbackCode && c.IsActive && c.CustodianUserId == null);
            if (box == null)
                throw Rejection.BadRequest($"صندوق التفعيلات ({fallbackCode}) غير موجود — أعد تهيئة المحاسبة");
            return box;
        }

        /// <summary>
        /// قبضٌ ليرِيٌّ في صندوقٍ قد يكون بدولار: المستندُ ليرةٌ والجيبُ يقول كم دخل اليد.
        /// دولارُ الاشتراك لا يُضاف ليراتٍ في صندوق الليرة، ولا ليرتُه تُضاف دولاراتٍ في
        /// صندوق الدولار — التحويلُ بسعرِ يومِ القبض، والسعرُ محفوظٌ في الحركة نفسها.
        /// </summary>
        public async Task<CashBoxTransaction> PostLiraReceiptAsync(
            int cashBoxId, decimal liraAmount, int? accountId,
            string referenceType, int? referenceId, string notes, int? userId,
            DateTime? date = null, decimal? settlementRate = null,
            bool actorIsSupervisor = false)
        {
            var boxCurrency = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.Id == cashBoxId)
                .Select(b => b.Currency)
                .FirstOrDefaultAsync();
            if (boxCurrency == null) throw new Exception("الصندوق غير موجود");

            return await SettleReferenceAsync(
                cashBoxId, "In", liraAmount,
                InvoiceCurrency.Base, InvoiceCurrency.Normalize(boxCurrency),
                accountId, referenceType, referenceId, notes, userId,
                date, settlementRate: settlementRate, actorIsSupervisor: actorIsSupervisor);
        }

        /// <summary>
        /// صندوقُ التسوية يُختار بعملةِ المال لا بأولِ صندوقٍ نشط: قبضُ دولارٍ في خزنةِ
        /// الليرة يُضيف ليراتٍ لم يَرَهَا أحدٌ، ودفعُ ليرةٍ من صندوقِ الدولار يُنقص رصيداً
        /// لا يملكه. صندوقٌ صريحٌ من المُدخِل يُكرَّم ويُطابَق، وبلاهُ يُلتمس صندوقُ المركز
        /// ثم المشترك بنفس العملة، ولا يُنتقى صندوقُ مركزٍ آخر بالبقية.
        /// </summary>
        public async Task<SettlementBox> PickSettlementBoxAsync(
            int? cashBoxId, int? branchId, string currency, string channel, string preferredCode,
            int? actorUserId = null, bool actorIsSupervisor = false, bool preferCustody = false)
        {
            var cur = string.IsNullOrWhiteSpace(currency) ? null : InvoiceCurrency.Normalize(currency);

            if (cashBoxId.HasValue)
            {
                var chosen = await _context.CashBoxes.AsNoTracking()
                    .Where(c => c.Id == cashBoxId.Value)
                    .Select(c => new { c.Id, c.Code, c.Currency, c.BranchId, c.CustodianUserId })
                    .FirstOrDefaultAsync();
                if (chosen == null) throw Rejection.BadRequest("الصندوق غير موجود");
                var chosenCurrency = InvoiceCurrency.Normalize(chosen.Currency);
                if (cur != null && cur != chosenCurrency)
                    throw Rejection.BadRequest(
                        $"الصندوق المُختار بـ{InvoiceCurrency.Label(chosenCurrency)} والتسوية مطلوبة بـ{InvoiceCurrency.Label(cur)} — " +
                        "اختر صندوقَ عملته أو اتركه ليُختار تلقائياً");
                InvoiceCurrency.EnsureWalletBoxMatches(chosen.Code, chosenCurrency);
                EnsureCustodyAllowed(chosen.CustodianUserId, chosen.Code, actorUserId, actorIsSupervisor);
                await EnsureCenterWritableAsync(chosen.BranchId, actorUserId, "تسويةٌ في صندوقٍ من");
                return new SettlementBox
                { Id = chosen.Id, Code = chosen.Code, Currency = chosenCurrency, BranchId = chosen.BranchId };
            }

            // صندوقٌ غيرُ مسمًّى بلا عملةٍ مطلوبة: الليرةُ هي الجيب الافتراضي لأنها
            // عملةُ الدفاتر، لا أولُ صندوقٍ يخطر في الجدول.
            cur ??= InvoiceCurrency.Base;

            var wallet = InvoiceCurrency.NormalizeChannel(channel) == InvoiceCurrency.ShamCash;
            // القبضُ وحده يُفضّل عهدةَ الفاعل: دفعُ راتبٍ أو مشترى من عهدة موظّفٍ
            // ليس «جيباً أولى» بل صرفٌ من جيب الشركة أو من عهدته هو صراحةً.
            if (preferCustody && !wallet && actorUserId.HasValue)
            {
                var custodyBox = await _context.CashBoxes.AsNoTracking()
                    .Where(c => c.IsActive && c.Currency == cur
                                && c.CustodianUserId == actorUserId.Value)
                    .Select(c => new { c.Id, c.Code, c.BranchId })
                    .FirstOrDefaultAsync();
                if (custodyBox != null)
                    return new SettlementBox
                    { Id = custodyBox.Id, Code = custodyBox.Code, Currency = cur, BranchId = custodyBox.BranchId };
            }
            var code = wallet ? InvoiceCurrency.BoxCodeForAccount(InvoiceCurrency.ShamCashAccountFor(cur))
                              : (preferredCode ?? "").Trim().ToUpperInvariant();

            var rows = await _context.CashBoxes.AsNoTracking()
                .Where(c => c.IsActive && c.Currency == cur && c.CustodianUserId == null)
                .Select(c => new { c.Id, c.Code, c.Currency, c.BranchId })
                .ToListAsync();

            var mine = rows.Where(r => r.BranchId == branchId).ToList();
            var shared = rows.Where(r => r.BranchId == null).ToList();
            var pick = mine.FirstOrDefault(r => r.Code == code)
                       ?? shared.FirstOrDefault(r => r.Code == code)
                       ?? mine.FirstOrDefault()
                       ?? shared.FirstOrDefault();
            // لا صندوقَ مركزٍ آخر يُنتقى بالبقية: مالٌ في يدٍ لا يراها صاحبُ المستند،
            // ورفضُ التسوية أصدقُ من قيدٍ لا يُقرأ في ميزان أحد.
            if (pick == null) return null;
            return new SettlementBox
            { Id = pick.Id, Code = pick.Code, Currency = cur, BranchId = pick.BranchId };
        }

        /// <summary>
        /// تسويةُ مبلغٍ من عملة مستند إلى صندوقٍ بعملةٍ محددة. الصندوق يُقفل داخل المعاملة،
        /// ويُحفظ سعر كلٍّ من المستند والصندوق كي لا يعيد عكسُ المستند تقييم الماضي.
        /// </summary>
        public async Task<CashBoxTransaction> SettleReferenceAsync(
            int cashBoxId, string direction, decimal amount,
            string documentCurrency, string settlementCurrency,
            int? accountId, string referenceType, int? referenceId,
            string notes, int? userId, DateTime? date = null,
            decimal? documentRate = null, decimal? settlementRate = null,
            bool actorIsSupervisor = false)
        {
            if (amount <= 0m)
                throw Rejection.BadRequest("مبلغ التسوية يجب أن يكون أكبر من صفر");
            if (direction != "In" && direction != "Out")
                throw Rejection.BadRequest("الاتجاه يجب أن يكون In أو Out");

            var sourceCurrency = InvoiceCurrency.Normalize(documentCurrency);
            var boxCurrency = InvoiceCurrency.Normalize(settlementCurrency);
            var moment = date ?? DateTime.Now;
            // السعرُ يُحسَمُ قبلَ القفلِ: رفضٌ بعدَ أن يُقفلَ الصندوقُ ويُنقَصَ رصيدُهُ
            // تركَ نصفَ حركةٍ، ورفضٌ قبلَهُ لم يتركْ أثراً يُراجَعُ.
            var (sourceRate, sourceOverrode) =
                await ResolveRateAsync(sourceCurrency, moment, documentRate, userId);
            var (boxRate, boxOverrode) = sourceCurrency == boxCurrency
                ? (sourceRate, sourceOverrode)
                : await ResolveRateAsync(boxCurrency, moment, settlementRate, userId);
            var sourceMoney = CurrencyConverter.ToBase(amount, sourceCurrency, sourceRate);
            var boxAmount = CurrencyConverter.Convert(
                sourceMoney.Amount, sourceCurrency, sourceRate, boxCurrency, boxRate);

            var ownsTransaction = _context.Database.CurrentTransaction == null;
            using var tx = ownsTransaction
                ? await _context.Database.BeginTransactionAsync()
                : null;
            try
            {
                var box = await LockBoxAsync(cashBoxId);
                if (box == null || !box.IsActive)
                    throw Rejection.Conflict("الصندوق غير موجود أو غير نشط");
                EnsureCustodyAllowed(box, userId, actorIsSupervisor);
                await EnsureBoxSightAsync(await _branches.CurrentAsync(), box.BranchId,
                    box.CustodianUserId, "الصندوق", userId, actorIsSupervisor);
                // كلُّ مالٍ في النظام يمرُّ من هنا تقريباً، فحارسُ المركزِ هُنا يُغطّي ما
                // لا تُغطّيه الشاشةُ: من يختارُ صندوقَ مركزٍ آخر برقمِهِ لا بسطرٍ في القائمة.
                await EnsureCenterWritableAsync(box, userId, "قبضٌ أو صرفٌ");
                if (direction == "Out" && box.Balance < boxAmount)
                    throw Rejection.Conflict($"رصيد {box.Name} غير كافٍ");

                box.Balance = Math.Round(box.Balance + (direction == "In" ? boxAmount : -boxAmount), 2);
                var trx = new CashBoxTransaction
                {
                    CashBoxId = box.Id,
                    Direction = direction,
                    Amount = boxAmount,
                    Currency = boxCurrency,
                    SourceCurrency = sourceCurrency,
                    SourceAmount = sourceMoney.Amount,
                    ExchangeRate = sourceRate,
                    SettlementRate = boxRate,
                    BaseAmount = sourceMoney.BaseAmount,
                    BalanceAfter = box.Balance,
                    AccountId = accountId,
                    ReferenceType = referenceType,
                    ReferenceId = referenceId,
                    Date = moment,
                    Notes = notes,
                    CreatedBy = userId,
                    CreatedAt = DateTime.Now
                };
                _context.CashBoxTransactions.Add(trx);
                await _context.SaveChangesAsync();

                // تجاوزٌ مُصرَّحٌ به يجب أن يُشهَدَ عليه لا أن يُترَكَ للقارئِ يخمِنُ من
                // الفرقِ بينَ الحركةِ والدفترِ: السطرُ هنا يحملُ الرقمينِ واليدَ والرمزَ،
                // فيقعُ معَ الحركةِ في المعاملةِ نفسِها — إمّا مالٌ بسجلِّهِ أو لا هذا ولا ذاكَ.
                if (sourceOverrode || boxOverrode)
                {
                    await _audit.Log("SettlementRateOverride", "CashBoxTransaction", trx.Id,
                        $"{referenceType}#{referenceId}: قُيِّمَ المالُ بسعرٍ من الطلبِ لا من دفترِ الأسعارِ — " +
                        $"{sourceCurrency} @ {sourceRate:N4}{(boxOverrode ? $"، {boxCurrency} @ {boxRate:N4}" : "")} " +
                        $"برمزِ «{MoneyAuthority.RateOverride}» بيدِ الموظفِ {userId}.", "Success");
                }

                var counterFallback = CounterFallback(direction, referenceType);
                var (boxCode, counterCode) = await ResolveAccountCodesAsync(
                    box.AccountId,
                    InvoiceCurrency.LedgerAccountFor(boxCurrency, InvoiceCurrency.Cash),
                    accountId, counterFallback);

                if (InvoiceCurrency.IsForeign(boxCurrency))
                {
                    _context.CashBoxEntries.Add(new CashBoxEntry
                    {
                        AccountCode = boxCode,
                        Currency = boxCurrency,
                        ForeignAmount = boxAmount,
                        ExchangeRate = boxRate,
                        SypAmount = sourceMoney.BaseAmount,
                        Direction = direction,
                        Source = referenceType,
                        Reference = $"AUTO-CBT-{trx.Id}",
                        Notes = notes,
                        CreatedAt = moment
                    });
                }

                await _accounting.PostJournalEntryAsync(
                    $"[{box.Code}] {direction} {sourceMoney.Amount:N2} {sourceCurrency} ← {boxAmount:N2} {boxCurrency} — {notes}",
                    direction == "In"
                        ? new Dictionary<string, decimal> { { boxCode, sourceMoney.BaseAmount } }
                        : new Dictionary<string, decimal> { { counterCode, sourceMoney.BaseAmount } },
                    direction == "In"
                        ? new Dictionary<string, decimal> { { counterCode, sourceMoney.BaseAmount } }
                        : new Dictionary<string, decimal> { { boxCode, sourceMoney.BaseAmount } },
                    moment, "auto:cashbox", $"AUTO-CBT-{trx.Id}");

                if (ownsTransaction) await tx.CommitAsync();
                return trx;
            }
            catch
            {
                if (ownsTransaction) await tx.RollbackAsync();
                throw;
            }
        }

        private async Task<CashBox> LockBoxAsync(int cashBoxId)
        {
            var box = await _context.CashBoxes
                .FromSqlInterpolated($"SELECT * FROM `CashBoxes` WHERE `Id` = {cashBoxId} LIMIT 1 FOR UPDATE")
                .FirstOrDefaultAsync();
            if (box != null) await _context.Entry(box).ReloadAsync();
            return box;
        }

        /// <summary>
        /// سعرُ اليومِ من دفترِ الأسعارِ، لا من فمِ الطلبِ.
        ///
        /// الجولةُ الرابعةُ (T6) قاستْهُ حيّاً: «settlementRate» في جسمِ الطلبِ كانَ يُقبَلُ
        /// كما هو، فالدافعُ يختارُ كم تساوي ليرتُهُ — بخمسِ القيمةِ المسجَّلةِ خرجَ من الصندوقِ
        /// خمسُ ما خرجَ بالأمسِ، والقيدُ والحركةُ والرصيدُ كلُّها موافقةٌ لأنَّ الكلَّ يُحسَبُ
        /// من هذا الرقمِ الواحدِ. المخزنُ كانَ يحفظُ السعرَ (ExchangeRate/SettlementRate في
        /// الحركةِ) لكنَّ الحفظَ لا يحمي من كتبَهُ.
        ///
        /// القرارُ ثلاثُ حالاتٍ لا حالتينِ:
        /// • لا سعرَ في الدفترِ ⇒ رفضٌ (409): عجزُ إعدادٍ لا يدٌ مأجورة، وحلُّهُ سجلُ سعرٍ
        ///   من «/api/accounting/exchange-rates» وهي للإدارةِ وحدَها (مقيسٌ في
        ///   «RoleListRatchetTests.ExchangeRateWrite_IsStillAdminOnly»).
        /// • سعرُ الطلبِ يطابقُ الدفترَ (أربعةَ عشرَاتٍ) ⇒ يُحفَظُ رقمُ الدفترِ: الشاشةُ
        ///   تعرضُ السعرَ فتُرسِلُهُ، ومنعُ ذلكَ يعطّلُ البيعَ بلا سببٍ، والاحتكامُ هنا للقرصِ.
        /// • مخالفٌ ⇒ يدٌ تحملُ «cashboxes.rate.override» تمرُّ ويُشهَدُ عليها في السجلِّ
        ///   بالحركةِ نفسِها، ومن لا يحملُها يُردُّ 403 برسالةٍ تسمّي الرمزَ، فلا يظنُّ أنَّ
        ///   المبلغَ خاطئٌ فيعيدُ الكتابةَ.
        /// </summary>
        private async Task<(decimal Rate, bool Overrode)> ResolveRateAsync(
            string currency, DateTime moment, decimal? quotedRate, int? userId)
        {
            var cur = InvoiceCurrency.Normalize(currency);
            if (cur == InvoiceCurrency.Base) return (1m, false);

            var booked = await _accounting.LatestRateAsync(cur, moment);
            var quoted = quotedRate ?? 0m;

            if (booked <= 0m)
            {
                if (quoted > 0m && await MayQuoteRateAsync(userId))
                    return (quoted, true);
                throw Rejection.Conflict(
                    $"لا سعرَ صرفٍ مسجَّلٌ لـ{InvoiceCurrency.Label(cur)} في دفترِ الأسعارِ بتاريخ " +
                    $"{moment:yyyy-MM-dd} — تُقرَأُ قيمةُ السندِ من الدفترِ وحدَهُ، فسجّل سعرَ اليومِ " +
                    "أو اطلب من الإدارةِ تسعيرَهُ");
            }

            if (quoted <= 0m) return (booked, false);
            if (Math.Round(quoted, 4) == Math.Round(booked, 4)) return (booked, false);

            if (await MayQuoteRateAsync(userId)) return (quoted, true);

            throw Rejection.Forbidden(
                $"السعرُ المرسَلُ ({quoted:N4}) مخالفٌ لسعرِ الدفترِ يومَ التنفيذِ ({booked:N4}) — " +
                $"يُقبَضُ أو يُدفَعُ بسعرِ الدفترِ، ومن أرادَ تسعيراً آخرَ فبيدِهِ رمزُ «{MoneyAuthority.RateOverride}»");
        }

        /// <summary>
        /// اليدُ التي تملكُ أن تسعّرَ خلافاً للدفترِ: رمزٌ صريحٌ في الكتالوجِ، لا اسمُ وظيفةٍ.
        /// الرحلةُ الواحدةُ تُسألُ مرةً واحدةً كما في أبوابِ العهدةِ والمركزِ.
        /// </summary>
        private async Task<bool> MayQuoteRateAsync(int? userId)
        {
            var doors = await MoneyDoorsAsync(userId);
            return doors.Rate;
        }

        /// <summary>
        /// البابُ الوحيدُ من سعرٍ في طلبٍ إلى سعرٍ في دفترٍ: تستدعيهُ الخدماتُ التي تُقيّمُ
        /// مستنداً (ثمنُ المادةِ وقيدُهُ) قبلَ أن تكتبَ سطراً، فلا يُسعَّرُ المستندُ بيدٍ
        /// ويُقيَّمُ صندوقُها بيدٍ أخرى.
        /// </summary>
        public async Task<decimal> BookedRateAsync(
            string currency, DateTime moment, decimal? quotedRate, int? userId)
        {
            var (rate, _) = await ResolveRateAsync(currency, moment, quotedRate, userId);
            return rate;
        }

        private static string CounterFallback(string direction, string referenceType)
        {
            if (direction == "In")
                return InCounterFallback.GetValueOrDefault(referenceType, "4201");
            return referenceType switch
            {
                "PurchaseInvoice" => "1201",
                "Payroll" => "5301",
                _ => "5501"
            };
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
            EnsureCustodyAllowed(box, userId, false);
            await EnsureCenterWritableAsync(box, userId, "حركةُ صندوقٍ داخلَ معاملةِ الوثيقةِ");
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

            // طبقةُ العملةِ لا رصيدَ صندوقٍ لها، لكنَّها مالٌ يُنقَضُ في الدفترِ: الحسابُ
            // الذي خرجَ منهُ السطرُ يُدلُّ على جيبِهِ، ومن لا يملكُ الجيبَ لا ينقُضُ ما فيهِ.
            var foreignCodes = rows.Select(e => e.AccountCode)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct()
                .ToList();
            var wallets = await _context.CashBoxes.AsNoTracking()
                .Where(b => b.Account != null && foreignCodes.Contains(b.Account.Code))
                .ToListAsync();
            await EnsureMoneyPathsAsync(wallets, userId, "عملةٌ أجنبيةٌ لوثيقةٍ تُلغى");

            _context.CashBoxEntries.Add(new CashBoxEntry
            {
                AccountCode = origin.AccountCode,
                Currency = origin.Currency,
                ForeignAmount = Math.Abs(net),
                ExchangeRate = rate,
                SypAmount = InvoiceCurrency.Round(Math.Abs(net) * rate),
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
        /// عكسُ تسوياتٍ موحّدةٍ لوثيقةٍ واحدةً بسعرها المحفوظ. كل حركة تُعكس بسطرٍ
        /// مرتبطٍ بها، فلا يختلط صافيُ عملتين أو سعرين قديمين في حركةٍ واحدة.
        /// </summary>
        public async Task<bool> ReverseSettlementAsync(
            string referenceType, int referenceId, int? userId, string reason)
        {
            var candidates = await _context.CashBoxTransactions.AsNoTracking()
                .Where(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId
                            && t.SourceCurrency != null && t.ReversesTransactionId == null
                            && t.ReferenceType != "Transfer" && t.ReferenceType != "Settlement")
                .OrderBy(t => t.Id)
                .ToListAsync();
            if (candidates.Count == 0) return false;

            var ownsTransaction = _context.Database.CurrentTransaction == null;
            using var tx = ownsTransaction
                ? await _context.Database.BeginTransactionAsync()
                : null;
            try
            {
                var boxes = new Dictionary<int, CashBox>();
                foreach (var id in candidates.Select(t => t.CashBoxId).Distinct().OrderBy(id => id))
                {
                    var box = await LockBoxAsync(id);
                    if (box == null) throw new Exception("صندوق إحدى التسويات غير موجود");
                    boxes[id] = box;
                }

                // الحارسُ بعدَ القفلِ وقبلَ أولِ سطرٍ: القفلُ وحدهُ لا يقولُ لصاحبِ اليدِ
                // إنَّ هذهِ العهدةَ ليسَت لَهُ، والعكسُ الذي يُرفَضُ في وسطِهِ يتركُ
                // تسويةً ناقصةً في دفترٍ لا يُقرأُ نصفُهُ.
                await EnsureMoneyPathsAsync(boxes.Values, userId, "تسويةُ وثيقةٍ تُعكَسُ");

                var ids = candidates.Select(t => t.Id).ToList();
                var alreadyReversed = (await _context.CashBoxTransactions
                    .Where(t => t.ReversesTransactionId != null && ids.Contains(t.ReversesTransactionId.Value))
                    .Select(t => t.ReversesTransactionId.Value)
                    .ToListAsync()).ToHashSet();

                foreach (var original in candidates.Where(t => !alreadyReversed.Contains(t.Id)))
                    await ReverseOneTransactionAsync(original, boxes[original.CashBoxId], userId, reason);

                if (ownsTransaction) await tx.CommitAsync();
                return true;
            }
            catch
            {
                if (ownsTransaction) await tx.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// عكسُ حركةٍ واحدةٍ بمعرّفِها. العكسُ بالمرجعِ يجمعُ كلَّ ما وُسِمَ باسمِ الوثيقةِ،
        /// وهو للاشتراكِ الواحدِ قبوضَ سنواتٍ: «Renewal, 42» لا يفرّقُ بينِ التجديدِ الذي
        /// تمّ بالخطأِ والذي دفعَهُ صاحبُهُ قبلَ عامٍ. الطلبُ الثاني على الحركةِ نفسِها
        /// لاغٍ لأنَّ العكسَ مربوطٌ بها، والفهرسُ على Linkِها فريدٌ فلا يتكرّرُ حتى لو
        /// تقاطعتْ يدانِ.
        /// </summary>
        public async Task<bool> ReverseTransactionAsync(int transactionId, int? userId, string reason)
        {
            var original = await _context.CashBoxTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == transactionId);
            if (original == null) return false;
            if (original.ReversesTransactionId != null)
                throw new Exception("هذهِ حركةُ عكسٍ لا قبضٌ — لا يُعكسُ العكسُ");
            if (original.ReferenceType == "Transfer" || original.ReferenceType == "Settlement")
                throw new Exception("تراجعُ التحويلِ والتصفيةِ من شاشتهما: نصفُ الحركةِ المعكوسِ يتركُ صندوقاً بلا مقابلٍ");
            if (await _context.CashBoxTransactions.AnyAsync(t => t.ReversesTransactionId == transactionId))
                return false;

            var ownsTransaction = _context.Database.CurrentTransaction == null;
            using var tx = ownsTransaction
                ? await _context.Database.BeginTransactionAsync()
                : null;
            try
            {
                var box = await LockBoxAsync(original.CashBoxId);
                if (box == null) throw new Exception("صندوق الحركة غير موجود");
                await EnsureMoneyPathAsync(box, userId, "حركةُ صندوقٍ تُعكَسُ");

                await ReverseOneTransactionAsync(original, box, userId, reason);

                if (ownsTransaction) await tx.CommitAsync();
                return true;
            }
            catch
            {
                if (ownsTransaction) await tx.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// جسدُ العكسِ لحركةٍ واحدةٍ: الرصيدُ، ومرآةُ الدفترِ، وعكسُ قيدِها بالسعرِ
        /// المحفوظِ عليها لا بسعرِ اليومِ. استدعتهُ كنسةُ التسوياتِ والتراجعُ عن تجديدٍ،
        /// ونسخةٌ ثانيةٌ من هذا الجسمِ تعني أن يصلحَ أحدُهما ويبقى الآخرُ مكسوراً.
        /// المعاملةُ ملكُ المستدعي.
        /// </summary>
        private async Task ReverseOneTransactionAsync(
            CashBoxTransaction original, CashBox box, int? userId, string reason)
        {
            box.Balance = Math.Round(box.Balance +
                (original.Direction == "In" ? -original.Amount : original.Amount), 2);

            var reversal = new CashBoxTransaction
            {
                CashBoxId = box.Id,
                Direction = original.Direction == "In" ? "Out" : "In",
                Amount = original.Amount,
                Currency = original.Currency ?? box.Currency,
                SourceCurrency = original.SourceCurrency,
                SourceAmount = original.SourceAmount,
                ExchangeRate = original.ExchangeRate,
                SettlementRate = original.SettlementRate,
                BaseAmount = original.BaseAmount,
                ReversesTransactionId = original.Id,
                BalanceAfter = box.Balance,
                AccountId = original.AccountId,
                ReferenceType = original.ReferenceType,
                ReferenceId = original.ReferenceId,
                Date = DateTime.Now,
                Notes = $"عكس — {reason}",
                CreatedBy = userId,
                CreatedAt = DateTime.Now
            };
            _context.CashBoxTransactions.Add(reversal);

            var originalReference = $"AUTO-CBT-{original.Id}";
            var foreignRows = await _context.CashBoxEntries
                .Where(e => e.Reference == originalReference)
                .ToListAsync();
            foreach (var foreign in foreignRows)
            {
                _context.CashBoxEntries.Add(new CashBoxEntry
                {
                    AccountCode = foreign.AccountCode,
                    Currency = foreign.Currency,
                    ForeignAmount = foreign.ForeignAmount,
                    ExchangeRate = foreign.ExchangeRate,
                    SypAmount = foreign.SypAmount,
                    Direction = foreign.Direction == "In" ? "Out" : "In",
                    Source = $"{foreign.Source}-reverse",
                    Reference = $"AUTO-REV-{originalReference}",
                    Notes = $"عكس — {reason}",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();
            if (!await _context.JournalEntries.AnyAsync(e => e.ReferenceNumber == originalReference))
            {
                if (!await TryMirrorToLedgerAsync(original, box))
                    throw new InvalidOperationException("لا يمكن عكس الحركة قبل إصلاح قيدِها الأصلي");
            }
            await _accounting.ReverseEntryAsync(originalReference,
                $"عكس تسوية صندوق — {reason}", "auto:cashbox-reverse");
        }

        /// <summary>
        /// عكس الأثر النقدي لوثيقة عند إلغائها: حركة معاكسة بقدر صافي حركاتها، والدفتر
        /// يُرحَّل من مرآة الحركة نفسها. الحذف الصامت كان يترك الصندوق أعلى من الحقيقة —
        /// قياساً على قاعدة التجربة: «صندوق المبيعات» حمل 2,143,949.96 وقاعدة لا تحتوي
        /// فاتورة واحدة. الطلب الثاني لاغٍ لأن الصافي يعود صفراً بعد العكس.
        /// </summary>
        public async Task<bool> ReverseReferenceAsync(string referenceType, int referenceId, int? userId, string reason)
        {
            // البصمةُ أولاً بلا قفلٍ: إن لم تكنِ الوثيقةُ حرَّكتْ ليرةً قطُّ فلا صندوقَ
            // يُقفلُ ولا معاملةَ تُفتَحُ، ويخرجُ المستدعي كما دخلَ.
            var boxIds = await _context.CashBoxTransactions.AsNoTracking()
                .Where(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId
                            && t.SourceCurrency == null)
                .Select(t => t.CashBoxId)
                .Distinct()
                .OrderBy(id => id)
                .ToListAsync();
            if (boxIds.Count == 0) return false;

            var ownsTransaction = _context.Database.CurrentTransaction == null;
            using var tx = ownsTransaction
                ? await _context.Database.BeginTransactionAsync()
                : null;
            try
            {
                var boxes = new Dictionary<int, CashBox>();
                foreach (var id in boxIds)
                {
                    var box = await LockBoxAsync(id);
                    if (box == null) continue;
                    boxes[id] = box;
                }
                await EnsureMoneyPathsAsync(boxes.Values, userId, "أثرُ وثيقةٍ يُعكَسُ");

                // الحركاتُ تُقرأُ بعدَ القفلِ لا قبلَهُ: يدانِ تُلغيانِ الوثيقةَ نفسَها
                // قرأتا صافياً واحداً ثم دفعتا عكسينِ، والرصيدُ ينقصُ مرتينِ بقدرِ ما خرجَ
                // مرةً. والقفلُ على الصفِّ يجعلُ الثانيةَ تنتظرُ ثم ترى الصفرَ فتكفُّ.
                var rows = await _context.CashBoxTransactions
                    .Where(t => t.ReferenceType == referenceType && t.ReferenceId == referenceId
                                && t.SourceCurrency == null)
                    .ToListAsync();

                var reversed = false;
                foreach (var group in rows.GroupBy(t => t.CashBoxId))
                {
                    if (!boxes.TryGetValue(group.Key, out var box)) continue;

                    var net = Math.Round(group.Sum(t => t.Direction == "In" ? t.Amount : -t.Amount), 2);
                    if (net == 0) continue;

                    // الاتجاه معاكس للصافي، وبلا حاجر «الرصيد غير كافٍ»: الإلغاء يجب أن يمرّ
                    // ولو كان الصندوق قد فرّغ بعد الفاتورة، وإلا بقي الانحراف.
                    await AddTransactionInternal(box, net > 0 ? "Out" : "In", Math.Abs(net),
                        await CounterAccountOfAsync(group.ToList(), net > 0 ? "In" : "Out"),
                        referenceType, referenceId, $"عكس — {reason}", userId, unified: false);
                    reversed = true;
                }

                if (ownsTransaction) await tx.CommitAsync();
                return reversed;
            }
            catch
            {
                if (ownsTransaction) await tx.RollbackAsync();
                throw;
            }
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
            string notes, int? userId, bool unified = true)
        {
            var currency = InvoiceCurrency.Normalize(box.Currency);
            var rate = currency == InvoiceCurrency.Base
                ? 1m
                : await _accounting.LatestRateAsync(currency);
            if (rate <= 0m)
                throw new Exception($"لا سعر صرف مسجَّل لـ {currency}");

            var moment = DateTime.Now;
            var baseAmount = InvoiceCurrency.Round(amount * rate);
            box.Balance = Math.Round(box.Balance + (direction == "In" ? amount : -amount), 2);

            var trx = new CashBoxTransaction
            {
                CashBoxId = box.Id,
                Direction = direction,
                Amount = amount,
                Currency = currency,
                SourceCurrency = unified ? currency : null,
                SourceAmount = unified ? amount : (decimal?)null,
                ExchangeRate = rate,
                SettlementRate = rate,
                BaseAmount = baseAmount,
                BalanceAfter = box.Balance,
                AccountId = accountId,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Date = moment,
                Notes = notes,
                CreatedBy = userId,
                CreatedAt = moment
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

                var counterFallback = CounterFallback(trx.Direction, trx.ReferenceType);
                var currency = InvoiceCurrency.Normalize(trx.Currency ?? box.Currency);
                var (boxCode, counterCode) = await ResolveAccountCodesAsync(
                    box.AccountId,
                    InvoiceCurrency.LedgerAccountFor(currency, InvoiceCurrency.Cash),
                    trx.AccountId, counterFallback);
                var ledgerAmount = trx.BaseAmount != 0m ? trx.BaseAmount : trx.Amount;

                var debits = new Dictionary<string, decimal>();
                var credits = new Dictionary<string, decimal>();
                if (trx.Direction == "In")
                {
                    debits[boxCode] = ledgerAmount;
                    credits[counterCode] = ledgerAmount;
                }
                else
                {
                    debits[counterCode] = ledgerAmount;
                    credits[boxCode] = ledgerAmount;
                }

                await _accounting.PostJournalEntryAsync(
                    $"[{box.Code}] {trx.Direction} {trx.Amount:N2} {currency} — {trx.Notes}",
                    debits, credits, trx.Date, "auto:cashbox", reference);
                return true;
            }
            catch (Exception ex)
            {
                // الحركة النقدية هي الحقيقة التشغيلية ولا تُرفض لأن الدفتر فشل؛
                // الفجوة تُسجَّل في سجل التدقيق ويُعاد ترحيلها يدوياً أو بإعادة الاحتساب.
                _logger.LogError(ex, "فشل ترحيل حركة الصندوق {TrxId} إلى دفتر القيد المزدوج", trx.Id);
                // السطرُ من بابِ التدقيقِ لا بإدخالٍ يدويٍّ: فاليدويُّ لا يسمّي سبباً ولا
                // حالةً، فيبقى «فشلَ الترحيلُ» بلا سببٍ في شاشةٍ تعدُّ الفشلَ بالحالةِ،
                // ولو أخطأَ لكانَ خطأهُ سبباً في إسقاطِ الحركةِ النقديةِ (#279).
                await _audit.Log("JournalMirrorFailed", "CashBoxTransaction", trx.Id,
                    $"حركةُ الصندوقِ لم تُرحَّلْ إلى دفترِ القيدِ المزدوجِ: {ex.Message}", "Failed");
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

        /// <summary>صفُّ تدقيقِ رصيدٍ: المحفوظُ في الصندوقِ مقابلَ مجموعِ حركاتِهِ.</summary>
        private sealed class CashBoxBalanceRow
        {
            public int BoxId { get; set; }
            public string Code { get; set; }
            public string Name { get; set; }
            public string Currency { get; set; }
            public decimal Stored { get; set; }
            public decimal? Computed { get; set; }
            public decimal? Delta { get; set; }
            public int Movements { get; set; }
            public string State { get; set; }
            public string Note { get; set; }
        }

        /// <summary>حاصلُ قراءةِ حركاتِ صندوقٍ واحدٍ: مجموعٌ إن لم يختلط، وسببٌ إن اختلط.</summary>
        private sealed class BalanceReading
        {
            public decimal? Computed { get; set; }
            public int Movements { get; set; }
            public string Blocker { get; set; }
        }

        /// <summary>
        /// الرصيدُ المحفوظُ عددٌ متراكمٌ: كلُّ حركةٍ تزيدُهُ أو تُنقصُهُ لحظةَ كتابتِها، ولا سائلَ
        /// بعدَها يسألُ الحركاتِ. فحركةٌ حُذِفَت من مسارٍ جانبيٍّ، أو مالٌ خرجَ من الصندوقِ وبقيَ
        /// سطرُهُ، يتركانِ الشاشةَ تعرضُ رقماً لا يشهدُ عليهِ سطرٌ — والفرقُ صامتٌ لا جرسَ لهُ.
        /// هنا يُقرأُ الرصيدُ من الحركاتِ نفسِها: واردٌ ناقصُ صادرٍ.
        /// ولا يجمعُ هذا ما اختلطتْ عملتُهُ: الليرةُ والدولارُ في عددٍ واحدٍ كذبٌ مُنسَّقٌ،
        /// فيُقالُ «لم تُحسَبْ» معَ سببِها ويُترَكُ القرارُ لمشغّلٍ لا لجمعٍ خفيّ.
        /// الطلبُ قراءةٌ فقط افتراضياً، والتصحيحُ قرارُ إدارةٍ يتركُ في السجلِّ سطراً لكلِّ صندوقٍ.
        /// </summary>
        public async Task<object> AuditBalancesAsync(bool apply = false)
        {
            var boxes = await _context.CashBoxes.AsNoTracking()
                .OrderBy(b => b.Id)
                .Select(b => new { b.Id, b.Code, b.Name, b.Currency, b.Balance })
                .ToListAsync();

            var grouped = (await _context.CashBoxTransactions.AsNoTracking()
                    .GroupBy(t => new { t.CashBoxId, t.Currency })
                    .Select(g => new
                    {
                        g.Key.CashBoxId,
                        g.Key.Currency,
                        Signed = g.Sum(t => t.Direction == "In" ? t.Amount : -t.Amount),
                        Count = g.Count()
                    })
                    .ToListAsync())
                .GroupBy(x => x.CashBoxId)
                .ToDictionary(g => g.Key,
                    g => g.Select(x => (x.Currency, x.Signed, x.Count)).ToList());

            var rows = new List<CashBoxBalanceRow>();
            foreach (var box in boxes)
            {
                var parts = grouped.GetValueOrDefault(box.Id);
                var reading = Summarize(box.Currency, parts);
                var row = new CashBoxBalanceRow
                {
                    BoxId = box.Id,
                    Code = box.Code,
                    Name = box.Name,
                    Currency = CurrencyOf(box.Currency),
                    Stored = Math.Round(box.Balance, 2),
                    Computed = reading.Computed,
                    Movements = reading.Movements,
                    State = reading.Blocker != null ? "لم تُحسَبْ"
                          : reading.Computed.Value == Math.Round(box.Balance, 2) ? "سليم" : "منحرف"
                };
                if (row.State == "منحرف") row.Delta = Math.Round(row.Stored - row.Computed.Value, 2);
                row.Note = reading.Blocker;
                rows.Add(row);
            }

            var drifting = rows.Where(r => r.State == "منحرف").ToList();
            var repaired = 0;

            if (apply && drifting.Count > 0)
            {
                using var tx = await _context.Database.BeginTransactionAsync();
                foreach (var row in drifting)
                {
                    // القفلُ ثمَّ إعادةُ القراءةِ: ما رآهُ المعاينةُ قد يكونُ مالاً دخلَ في
                    // لمحِ البصرِ بينَ الطلبِ والتصحيحِ، فكتابةُ رقمٍ قديمٍ تُصلِحُ كذباً بكذبٍ.
                    var box = await LockBoxAsync(row.BoxId);
                    if (box == null) continue;

                    var parts = await BucketsOfAsync(box.Id);
                    var reading = Summarize(box.Currency, parts);
                    if (reading.Blocker != null)
                    {
                        row.State = "لم تُحسَبْ";
                        row.Note = reading.Blocker;
                        continue;
                    }

                    var computed = Math.Round(reading.Computed.Value, 2);
                    if (computed == Math.Round(box.Balance, 2)) continue;

                    await _audit.Log("RecomputeCashBoxBalance", "CashBox", box.Id,
                        $"محفوظ: {box.Balance:0.##} ← محسوب من {reading.Movements} حركة: {computed:0.##} " +
                        $"({box.Currency})");
                    box.Balance = computed;
                    row.Stored = computed;
                    row.Delta = 0m;
                    row.State = "سليم";
                    repaired++;
                }
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }

            var unresolved = rows.Count(r => r.State == "لم تُحسَبْ");
            return new
            {
                boxes = rows.Count,
                drifting = rows.Count(r => r.State == "منحرف"),
                unresolved,
                repaired,
                applied = apply,
                rows,
                message = apply
                    ? (repaired > 0
                        ? $"صُحِّحَ رصيدُ {repaired} من الصناديقِ إلى مجموعِ حركاتِها"
                        : "لم يُصحَّحْ شيءٌ — الأرصدةُ توازيُ الحركاتِ أو لا يُجمعُ ما اختلطتْ عملتُهُ")
                    : drifting.Count > 0
                        ? $"{drifting.Count} من الصناديقِ رصيدُها المحفوظُ لا يساوي مجموعَ حركاتِها — " +
                          "أعدِ الطلبَ بـ apply=true للتصحيح"
                        : unresolved > 0
                            ? "الأرصدةُ تطابقُ حركاتِها فيما قُدِّرَ جمعُهُ، وبقيَ " + unresolved +
                              " من الصناديقِ لا يُجمعُ ما فيها من عملاتٍ"
                            : "رصيدُ كلِّ صندوقٍ يساوي مجموعَ حركاتِهِ"
            };
        }

        /// <summary>دلاءُ الحركاتِ لصندوقٍ واحدٍ — نفسُ سؤالِ المعاينةِ ولكنْ بسطرِ القفلِ لا بكلِّ الصندوقِ.</summary>
        private async Task<List<(string Currency, decimal Signed, int Count)>> BucketsOfAsync(int boxId)
            => (await _context.CashBoxTransactions.AsNoTracking()
                    .Where(t => t.CashBoxId == boxId)
                    .GroupBy(t => t.Currency)
                    .Select(g => new
                    {
                        g.Key,
                        Signed = g.Sum(t => t.Direction == "In" ? t.Amount : -t.Amount),
                        Count = g.Count()
                    })
                    .ToListAsync())
                .Select(x => (x.Key, x.Signed, x.Count))
                .ToList();

        /// <summary>
        /// قاعدةُ الجمعِ الواحدةُ: لا يجمعُ المقيسُ مرتينِ بقاعدتينِ — فأيُّ تصحيحٍ في إحداها
        /// يتركُ المعاينةَ تعدُ بشيءٍ والتصحيحَ يفي بغيرِهِ.
        /// </summary>
        private static BalanceReading Summarize(string boxCurrency,
            IEnumerable<(string Currency, decimal Signed, int Count)> parts)
        {
            var reading = new BalanceReading();
            if (parts == null)
            {
                reading.Computed = 0m;
                return reading;
            }

            string currency = null;
            var sum = 0m;
            foreach (var part in parts)
            {
                reading.Movements += part.Count;
                var cur = CurrencyOf(part.Currency);
                if (cur == null)
                {
                    reading.Blocker = $"عملةٌ غيرُ معروفةٍ في الحركاتِ: «{part.Currency}»";
                    return reading;
                }
                if (currency == null) currency = cur;
                else if (currency != cur)
                {
                    reading.Blocker = $"حركاتُ الصندوقِ بينَ {currency} و{cur} — لا يجمعُهما عددٌ واحدٌ";
                    return reading;
                }
                sum += part.Signed;
            }

            var declared = CurrencyOf(boxCurrency);
            if (currency != null && declared != null && currency != declared)
            {
                reading.Blocker = $"حركاتٌ بـ{currency} في صندوقٍ عملتُهُ {declared}";
                return reading;
            }

            reading.Computed = Math.Round(sum, 2);
            return reading;
        }

        /// <summary>العملةُ إن كانَ اسمُها معروفاً، وإلا لا شيءَ — فالجهلُ هنا حالٌ لا صفرٌ.</summary>
        private static string CurrencyOf(string currency)
        {
            try
            {
                return InvoiceCurrency.Normalize(currency);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }
}
