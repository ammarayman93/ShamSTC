using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Helpers;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace ISPSystem.Services
{
    /// <summary>
    /// سداد شام كاش من بوابة العميل. السطر وعدٌ من المشترك لا قبضٌ من المتجر: رقمُ
    /// العملية نصٌّ يكتبه صاحبه، فلو كفَى أن يكتب «دفعت» ليحصل على الخدمة لباع كلُّ
    /// مشتركٍ هواءً وشُطبت فواتيرُ غيره. لذلك يُحسب المستحقُّ هنا لا هناك، ولا يُمسَّ
    /// الاشتراكُ ولا المخزونُ ولا الدفترُ حتى يرى موظّفٌ الإيصال في التطبيق ويؤكّده.
    ///
    /// لا محرّك مالٍ ثانياً: التأكيد يستدعي PaymentService.Pay للتجديد و
    /// ClientOrderService.ConvertToInvoice للمتجر، وهما المسارَين اللذَين
    /// تعرفهما الدفاتر أصلاً — فلا قيدٌ من هنا وقيدٌ من هناك.
    /// </summary>
    public class ShamCashPaymentService
    {
        public const string SubscriptionTarget = "Subscription";
        public const string OrderTarget = "ClientOrder";

        // قيمة Payment.PaymentMethod حين يكون القبض في المحفظة: رمزٌ لا نصٌّ مقروء،
        // لأن التقارير تفلتر به والواجهة تُسمّيه بالعربية.
        private const string WalletMethod = InvoiceCurrency.ShamCash;

        // رقمُ العملية رقمٌ لا نصّ: حروفٌ وأرقامٌ وشرطة، ولا أقلّ من ستّ خانات، وإلا
        // صار «1» دليلاً على مليون ليرة. الوسومُ والمقتبسات تُرفض فلا تُطبع في فاتورة.
        private static readonly Regex RefShape = new Regex("^[0-9A-Za-z-]{6,80}$", RegexOptions.Compiled);

        private const int MaxRefLength = 80;
        private const int MaxNoteLength = 500;

        // القرشُ لا الليرة: قيمةُ الدولار تُقسم ثم تُضرب بسعرٍ واحد، ففرقُ تقريبٍ دون
        // الليرة متوقَّع. ما فوقَها مبلغٌ ناقص لا يُسامَح فيه.
        private const decimal LiraTolerance = 1m;

        // التسامحُ بحجمِ العملةِ المدفوعة: الليرةُ بقرشٍ، والأجنبيةُ بنصفِ أصغرِ فئةٍ
        // فيها. المستحقُّ بالدولار يُعرض على شاشةِ المشتركِ قسمةً مقرونةً بتقريبٍ إلى
        // خانتين، فلو بقي القبولُ على ليرةٍ واحدةٍ لَرُفضَ المبلغُ المعروضُ نفسُه كلما
        // لم يكن المستحقُّ من مضاعفاتِ السعر — أي وعدٌ لا يُرسَل، لا وعدٌ لا يُوفى.
        private static decimal ToleranceFor(ShamCashQuoteDto quote)
            => quote.Currency == InvoiceCurrency.Base
                ? LiraTolerance
                : InvoiceCurrency.Round(quote.ExchangeRate * 0.005m);

        // بوابةٌ تجعل من شاشة الموظّف صالةَ انتظار: الحدُّ يُبقي المعلَّق مقروءاً بلا
        // منعِ طلبٍ مشروع، والإلغاءُ متاحٌ ما دام الوعدُ معلّقاً.
        private const int MaxPendingPerClient = 5;

        private static readonly string[] StaffStatuses = { "Pending", "Confirmed", "Rejected", "Cancelled" };
        private static readonly string[] OpenOrderStatuses = { "New", "Accepted" };

        private readonly AppDbContext _context;
        private readonly AuditService _audit;
        private readonly BranchScopeService _branches;
        private readonly AccountingService _accounting;
        private readonly PaymentService _payments;
        private readonly ClientOrderService _orders;
        private readonly SalesInvoiceService _invoices;

        public ShamCashPaymentService(AppDbContext context, AuditService audit,
            BranchScopeService branches, AccountingService accounting, PaymentService payments,
            ClientOrderService orders, SalesInvoiceService invoices)
        {
            _context = context;
            _audit = audit;
            _branches = branches;
            _accounting = accounting;
            _payments = payments;
            _orders = orders;
            _invoices = invoices;
        }

        /// <summary>الهدف الذي يُسَدَّد ثمنه: ما عليه فعلاً اليوم، لا ما كتبه العميل.</summary>
        private sealed class Target
        {
            public string Type;
            public string Label;
            public decimal DueBase;
            public int? ClientOrderId;
            public int? SubscriptionId;
            public int? PlanId;
        }

        // ── ما يراه العميل قبل أن يفتح التطبيق ────────────────────────────────────

        public async Task<ShamCashQuoteDto> QuoteAsync(int clientId, string targetType,
            int? targetId, int? planId, string currency)
        {
            var target = await ResolveTargetAsync(clientId, targetType, targetId, planId);
            return await BuildQuoteAsync(target, currency);
        }

        private async Task<ShamCashQuoteDto> BuildQuoteAsync(Target target, string currency)
        {
            var cur = InvoiceCurrency.Normalize(currency);
            var quote = new ShamCashQuoteDto
            {
                TargetType = target.Type,
                TargetId = target.ClientOrderId,
                TargetLabel = target.Label,
                DueBase = target.DueBase,
                Currency = cur
            };

            if (cur == InvoiceCurrency.Base)
            {
                quote.ExchangeRate = 1m;
                quote.DueForeign = target.DueBase;
                quote.RateAvailable = true;
                return quote;
            }

            // سعرُ اليوم من سجلّ الأسعار لا من الهواء: بلا سجلٍّ لا يُطلب من أحدٍ أن
            // يدفع بالدولار، لأن التقييمَ المجهول يبيع مالاً بقيمةٍ لا يعرفها أحد.
            var rate = await _accounting.LatestRateAsync(cur);
            if (rate <= 0m)
            {
                quote.RateAvailable = false;
                quote.Note = $"لا سعر صرفٍ مسجَّل لـ{InvoiceCurrency.Label(cur)} — ادفع بالليرة أو راجع الإدارة";
                return quote;
            }

            quote.ExchangeRate = rate;
            quote.DueForeign = InvoiceCurrency.Round(target.DueBase / rate);
            quote.RateAvailable = true;
            return quote;
        }

        public static string NormalizeTarget(string targetType)
        {
            var t = (targetType ?? "").Trim();
            if (t.Length == 0 || t.Equals(SubscriptionTarget, StringComparison.OrdinalIgnoreCase)
                || t.Equals("Renewal", StringComparison.OrdinalIgnoreCase))
                return SubscriptionTarget;
            if (t.Equals(OrderTarget, StringComparison.OrdinalIgnoreCase)
                || t.Equals("Order", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Shop", StringComparison.OrdinalIgnoreCase))
                return OrderTarget;
            throw new ArgumentException(
                $"هدفٌ غير معروف للسداد: {targetType} — المطلوب «{SubscriptionTarget}» تجديدًا أو «{OrderTarget}» شراءً");
        }

        private async Task<Target> ResolveTargetAsync(int clientId, string targetType,
            int? targetId, int? planId)
        {
            var type = NormalizeTarget(targetType);
            return type == OrderTarget
                ? await ResolveOrderAsync(clientId, targetId)
                : await ResolveSubscriptionAsync(clientId, planId);
        }

        private async Task<Target> ResolveSubscriptionAsync(int clientId, int? planId)
        {
            var sub = await _context.Subscriptions.AsNoTracking()
                .Where(s => s.ClientId == clientId)
                .OrderByDescending(s => s.EndDate)
                .Select(s => new { s.Id, s.PlanId })
                .FirstOrDefaultAsync();
            if (sub == null)
                throw new Exception("لا اشتراك مسجَّل لحسابك بعد — راجع الإدارة لتسجيل باقتك");

            var wanted = planId ?? sub.PlanId;
            var plan = await _context.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == wanted);
            if (plan == null) throw new Exception("الباقة المطلوبة غير موجودة");
            if (!plan.IsActive) throw new Exception($"باقة «{plan.Name}» لم تعد متاحة — اختر غيرها");
            if (plan.Price <= 0m) throw new Exception($"باقة «{plan.Name}» بلا سعر محدد — راجع الإدارة لتعبئة سعرها");

            var days = plan.DurationDays > 0 ? plan.DurationDays : 30;
            var speed = string.IsNullOrWhiteSpace(plan.Speed) ? "" : $" ({plan.Speed})";

            return new Target
            {
                Type = SubscriptionTarget,
                SubscriptionId = sub.Id,
                PlanId = plan.Id,
                DueBase = Math.Round(plan.Price, 2),
                Label = $"تجديد باقة «{plan.Name}»{speed} — {days} يوماً"
            };
        }

        private async Task<Target> ResolveOrderAsync(int clientId, int? targetId)
        {
            if (!targetId.HasValue || targetId.Value <= 0)
                throw new Exception("حدّد طلب الشراء الذي تسدّده");

            // المعرّفُ يُفلتَر بصاحبه لا به وحده: طلبُ الجار ليس معلومةً تُعرض هنا.
            var order = await _context.ClientOrders.AsNoTracking()
                .Where(o => o.Id == targetId.Value && o.ClientId == clientId)
                .Select(o => new { o.Id, o.OrderNumber, o.Status, o.Total, ItemsCount = o.Items.Count })
                .FirstOrDefaultAsync();
            if (order == null) throw new Exception("طلب الشراء غير موجود أو لا يخصّك");
            if (order.Status == "Converted")
                throw new Exception($"الطلب {order.OrderNumber} تحوّل فاتورة — لا يُسَدَّد مرتين");
            if (!OpenOrderStatuses.Contains(order.Status))
                throw new Exception($"الطلب {order.OrderNumber} {(order.Status == "Rejected" ? "مرفوض" : "ملغى")} — اطلب شراءً جديداً إن كنت تريده");
            if (order.Total <= 0m) throw new Exception($"الطلب {order.OrderNumber} بلا مبلغ يُسَدَّد");

            return new Target
            {
                Type = OrderTarget,
                ClientOrderId = order.Id,
                DueBase = Math.Round(order.Total, 2),
                Label = $"شراء {order.ItemsCount} مادة من الطلب {order.OrderNumber}"
            };
        }

        // ── المسار من بوابة العميل ────────────────────────────────────────────────

        /// <summary>
        /// إقرارُ العميل بالدفع. لا شيءَ هنا يُفعِّل خدمةً ولا يُنقص مخزوناً: السطرُ
        /// يُكتب معلَّقاً بعد أن يطابق المبلغُ المستحقَّ ويطابق رقمُ العملية ما لم يُستخدم.
        /// </summary>
        public async Task<ShamCashPaymentDetailDto> CreateByClientAsync(int clientId, CreateShamCashPaymentDto dto)
        {
            if (dto == null) throw new Exception("بيانات الطلب غير صالحة");

            var target = await ResolveTargetAsync(clientId, dto.TargetType, dto.TargetId, dto.PlanId);
            var quote = await BuildQuoteAsync(target, dto.Currency);

            if (dto.Amount <= 0m) throw new Exception("اكتب المبلغ الذي دفعه التطبيق فعلاً");
            if (!quote.RateAvailable) throw new Exception(quote.Note);

            var money = CurrencyConverter.ToBase(dto.Amount, quote.Currency, quote.ExchangeRate);
            if (Math.Abs(money.BaseAmount - target.DueBase) > ToleranceFor(quote))
                throw new Exception(MismatchMessage(target, quote));

            var reference = (dto.TransactionRef ?? "").Trim();
            if (reference.Length == 0)
                throw new Exception("اكتب رقم عملية شام كاش كما ظهر في تطبيقك — هو ما يطابقه الموظّف");
            if (!RefShape.IsMatch(reference))
                throw new Exception("رقم العملية: من 6 إلى 80 خانةً من الأرقام والحروف والشرطة، كما يظهر في التطبيق");
            if (await _context.ShamCashPayments.AnyAsync(p => p.TransactionRef == reference && p.Status != "Rejected"))
                throw new Exception("رقم العملية هذا مستخدمٌ في طلب سدادٍ آخر — راجع ما نسخته من التطبيق");

            var pending = _context.ShamCashPayments
                .Where(p => p.ClientId == clientId && p.Status == "Pending" && p.TargetType == target.Type);
            pending = target.ClientOrderId.HasValue
                ? pending.Where(p => p.TargetId == target.ClientOrderId.Value)
                : pending.Where(p => p.SubscriptionId == target.SubscriptionId.Value);
            if (await pending.AnyAsync())
                throw new Exception(target.ClientOrderId.HasValue
                    ? "لديك طلب سدادٍ معلّق لهذا الطلب — انتظر رده أو ألغِه من «سداداتي»"
                    : "لديك طلب سدادٍ معلّق لتجديد باقتك — انتظر رده أو ألغِه من «سداداتي»");

            var openCount = await _context.ShamCashPayments
                .CountAsync(p => p.ClientId == clientId && p.Status == "Pending");
            if (openCount >= MaxPendingPerClient)
                throw new Exception($"لديك {openCount} طلبات سدادٍ معلّقة — انتظر ردها أو ألغِ ما لا تريده");

            var row = new ShamCashPayment
            {
                Number = await GenerateNumberAsync(),
                ClientId = clientId,
                TargetType = target.Type,
                TargetId = target.ClientOrderId,
                SubscriptionId = target.SubscriptionId,
                PlanId = target.PlanId,
                Amount = money.Amount,
                Currency = money.Currency,
                ExchangeRate = money.Rate,
                AmountBase = money.BaseAmount,
                DueAmount = target.DueBase,
                TransactionRef = reference,
                Status = "Pending",
                ClientNotes = Trim(dto.Notes, MaxNoteLength),
                CreatedAt = DateTime.Now
            };

            _context.ShamCashPayments.Add(row);
            await _context.SaveChangesAsync();

            await _audit.Log("ShamCashPromise", "ShamCashPayment", row.Id,
                $"{row.Number}: {target.Label} — {row.Amount:N2} {row.Currency} (ref {row.TransactionRef})");

            return await DetailForClientAsync(row.Id, clientId);
        }

        private static string MismatchMessage(Target target, ShamCashQuoteDto quote)
        {
            var want = quote.Currency == InvoiceCurrency.Base
                ? $"{target.DueBase:N0} ل.س"
                : $"{quote.DueForeign:N2} {quote.Currency} (= {target.DueBase:N0} ل.س بسعر {quote.ExchangeRate:N0})";
            return $"المبلغ لا يطابق المستحق — ادفع {want} ثم أرسل الطلب";
        }

        public async Task<List<ShamCashPaymentListDto>> ListForClientAsync(int clientId)
        {
            var rows = await _context.ShamCashPayments.AsNoTracking()
                .Where(p => p.ClientId == clientId)
                .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
                .Take(50)
                .Include(p => p.Client)
                .Include(p => p.Plan)
                .Include(p => p.SalesInvoice)
                .Include(p => p.HandledUser)
                .ToListAsync();

            // الأسماءُ تُقرَأ بعد التحميل: لا تعرف الرحلةُ ما داخل Project، فلو أُسقطت
            // هناك لرجعت أسماءُ العملاء والباقات فارغة بلا خطأ.
            var dtos = rows.Select(Project).ToList();
            await DecorateAsync(dtos);
            return dtos;
        }

        public async Task<ShamCashPaymentDetailDto> DetailForClientAsync(int id, int clientId)
        {
            var owned = await _context.ShamCashPayments.AsNoTracking()
                .AnyAsync(p => p.Id == id && p.ClientId == clientId);
            // 404 لا 403: وجودُ سدادٍ لغيرك ليس معلومةً تُمنح لصاحب المعرّف.
            return owned ? await DetailAsync(id) : null;
        }

        /// <summary>
        /// إلغاءُ العميل وعده ما دام معلَّقاً. بعد التأكيد صار للسطر أثرٌ محاسبي،
        /// فإلغاؤه من البوابة كان يمحو قبضاً مُثبتاً بزرٍّ في هاتف.
        /// </summary>
        public async Task<ShamCashPaymentDetailDto> CancelByClientAsync(int id, int clientId, string reason)
        {
            var row = await _context.ShamCashPayments
                .FirstOrDefaultAsync(p => p.Id == id && p.ClientId == clientId);
            if (row == null) return null;

            if (row.Status != "Pending")
                throw new Exception(row.Status == "Confirmed"
                    ? "السداد أُكِّد وصار له وثيقة — راجع الإدارة"
                    : "الطلب مُعالَج بالفعل ولا يمكن إلغاؤه");

            row.Status = "Cancelled";
            row.HandledAt = DateTime.Now;
            row.StaffNotes = string.IsNullOrWhiteSpace(reason)
                ? "ألغاه العميل من بوابته"
                : Trim($"إلغاء من البوابة — {reason.Trim()}", MaxNoteLength);
            await _context.SaveChangesAsync();

            await _audit.Log("ShamCashCancel", "ShamCashPayment", row.Id,
                $"{row.Number}: إلغاء من بوابة العميل");
            return await DetailAsync(row.Id);
        }

        // ── شاشة الموظّف ──────────────────────────────────────────────────────────

        public async Task<object> ListForStaffAsync(string status, string search, int page, int pageSize)
        {
            var scope = await _branches.CurrentAsync();
            var q = _branches.FilterByClient(_context.ShamCashPayments.AsNoTracking(), scope, p => p.ClientId);

            if (!string.IsNullOrWhiteSpace(status) && StaffStatuses.Contains(status))
                q = q.Where(p => p.Status == status);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim();
                q = q.Where(p => p.Number.Contains(s) || p.TransactionRef.Contains(s)
                    || (p.Client != null && (p.Client.FullName.Contains(s) || p.Client.Username.Contains(s)
                        || p.Client.Phone.Contains(s))));
            }

            var total = await q.CountAsync();

            // المعلَّقُ أولاً: سطرٌ ينتظر موظّفاً هو عملٌ ناقص، وتاريخُه الأقدم يُدار
            // قبل سطرٍ وصل بعدَه بثوانٍ.
            var rows = await q
                .OrderBy(p => p.Status == "Pending" ? 0 : 1)
                .ThenByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
                .Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize)
                .Include(p => p.Client)
                .Include(p => p.Plan)
                .Include(p => p.SalesInvoice)
                .Include(p => p.HandledUser)
                .ToListAsync();

            // الخريطةُ بعد التحميل: لا ترى الرحلةُ ما داخل Project، فلو أُسقطت هناك
            // لرجعت الأسماءُ أرقاماً بلا معانٍ.
            var dtos = rows.Select(Project).ToList();
            await DecorateAsync(dtos);

            var counts = await _branches
                .FilterByClient(_context.ShamCashPayments.AsNoTracking(), scope, p => p.ClientId)
                .GroupBy(p => p.Status)
                .Select(g => new { status = g.Key, count = g.Count() })
                .ToListAsync();

            return new { data = dtos, total, page, pageSize, counts };
        }

        public async Task<ShamCashPaymentDetailDto> DetailForStaffAsync(int id)
        {
            var clientId = await _context.ShamCashPayments.AsNoTracking()
                .Where(p => p.Id == id).Select(p => (int?)p.ClientId).FirstOrDefaultAsync();
            if (clientId == null) return null;

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), clientId.Value, "طلب السداد");
            return await DetailAsync(id);
        }

        /// <summary>
        /// تأكيدُ الموظّف أنه رأى السداد في التطبيق. هنا — وليس في أي نقطة أخرى —
        /// يُمسَّ الاشتراكُ أو يُصرَف المخزون، ويكتب الدفترُ قيدَه.
        /// </summary>
        public async Task<ShamCashPaymentDetailDto> ConfirmAsync(int id, HandleShamCashPaymentDto dto, int? userId)
        {
            var row = await _context.ShamCashPayments.FirstOrDefaultAsync(p => p.Id == id);
            if (row == null) return null;

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), row.ClientId, "طلب السداد");
            EnsurePending(row);

            var target = await ResolveTargetAsync(row.ClientId, row.TargetType, row.TargetId, row.PlanId);

            // المستحقُّ يُعاد حسابه لحظة الوفاء: سعرُ باقةٍ عُدِّل أو طلبٌ صُرف بعد
            // الوعد، والوفاءُ بوعدٍ قديمٍ على مالٍ جديدٍ فرقٌ لا يقرّ به أحد.
            if (Math.Abs(target.DueBase - row.DueAmount) > LiraTolerance)
                throw new Exception($"أصبح المستحق {target.DueBase:N0} ل.س وكان {row.DueAmount:N0} ل.س لحظة الوعد " +
                    "— ألغِ هذا الطلب واطلب من المشترك سداداً جديداً بالمبلغ الجديد");

            // السعرُ من السطر لا من السوق الجاري: دولارٌ وُعد بألفٍ وخمسمئة ليرة يومَها
            // لا يُقوَّم بألفٍ وأربعمئة لأن السعر تحرّك بعدها.
            var money = CurrencyConverter.ToBase(row.Amount, row.Currency, row.ExchangeRate);
            var accountCode = InvoiceCurrency.ShamCashAccountFor(row.Currency);

            int? pickedBox = dto?.CashBoxId.HasValue == true && dto.CashBoxId.Value > 0 ? dto.CashBoxId : null;
            if (pickedBox.HasValue)
                InvoiceCurrency.EnsureWalletBoxMatches(await BoxCodeAsync(pickedBox.Value), row.Currency);

            // الليرةُ المختارُ صندوقُها تدخل ذلك الصندوق حركةً مرئية؛ والأجنبيةُ لا تدخل
            // صندوقاً أصلاً لأن أرصدةَ الصناديق ليرات، فتُقيَّم في طبقة العملة على
            // حساب المحفظة — وهو مسارُ الفاتورة الأجنبية نفسه الذي تعرفه الدفاتر.
            int? boxId = pickedBox.HasValue && !money.IsForeign ? pickedBox : null;
            var wallet = boxId.HasValue ? null : new WalletCollection(accountCode, money);

            // الوعدُ يُقفل قبل أن يُمسَّ المال: موظّفان يفتحان الشاشة نفسها في الثانية
            // نفسها، والثاني لو مرّ لَكرّر القبض. UPDATE بشرط الحالة هو الختم.
            var claimed = await _context.ShamCashPayments
                .Where(p => p.Id == id && p.Status == "Pending")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Status, "Confirmed")
                    .SetProperty(p => p.HandledAt, DateTime.Now)
                    .SetProperty(p => p.HandledBy, userId));
            if (claimed == 0)
                throw new Exception("سبقك موظّفٌ آخر إلى هذا الطلب — لم تُكتب ثانية");
            await _context.Entry(row).ReloadAsync();

            string document;
            // السدادُ الذي يمدّدُ الاشتراكَ يتركُ أسطرَ الشبكةِ إلى محرّكِها الواحد؛
            // وما لم يصلْ منَها يجب أن يُقرَأَ على الشاشةِ لا أن يُمحى في الدفترِ.
            var networkWarnings = new List<string>();
            try
            {
                if (target.Type == OrderTarget)
                {
                    var invoice = await _orders.ConvertToInvoice(target.ClientOrderId.Value, new ConvertOrderDto
                    {
                        PaymentStatus = "Paid",
                        Currency = money.Currency,
                        ExchangeRate = money.Rate,
                        PaymentChannel = InvoiceCurrency.ShamCash,
                        PaymentReference = row.TransactionRef,
                        CashBoxId = boxId,
                        Notes = $"سداد شام كاش {row.Number}"
                    }, userId, _invoices);
                    if (invoice == null) throw new Exception("طلب الشراء لم يعد موجوداً — لم تُكتب فاتورة");

                    row.SalesInvoiceId = invoice.Id;
                    document = invoice.InvoiceNumber;
                }
                else
                {
                    var receipt = await _payments.Pay(
                        row.ClientId, money.BaseAmount, boxId,
                        $"سداد شام كاش {row.Number} — {row.TransactionRef}", userId, null,
                        extendSubscription: true, paymentMethod: WalletMethod, wallet: wallet,
                        referenceNumber: row.TransactionRef);

                    row.PaymentId = receipt.Id;
                    document = receipt.InvoiceNumber ?? $"دفعة #{receipt.Id}";
                    networkWarnings = receipt.RadiusWarnings ?? new List<string>();
                }
            }
            catch (Exception ex)
            {
                // الختمُ أُغلق والمالُ لم يتحرّك: يُعاد السطرُ معلَّقاً كي لا يبقى
                // «مؤكَّداً» بلا وثيقة. المسارّاتُ غير المحفوظة في السياق تُلغى أولاً،
                // وإلا أعاد أيُّ حفظٍ لاحقٍ ما رفضه الدفتر.
                _context.ChangeTracker.Clear();
                var stale = await _context.ShamCashPayments.FirstOrDefaultAsync(p => p.Id == id);
                if (stale != null)
                {
                    stale.Status = "Pending";
                    stale.HandledAt = null;
                    stale.HandledBy = null;
                    await _context.SaveChangesAsync();
                }
                await _audit.Log("ShamCashConfirmFailed", "ShamCashPayment", id,
                    $"{row.Number}: {ex.Message}", "Failed");
                throw;
            }

            var confirmationNote = dto?.Notes ?? $"أُكِّد مقابل {document}";
            if (networkWarnings.Count > 0)
            {
                confirmationNote += " — الشبكةُ لم تكتمل: " + string.Join("؛ ", networkWarnings);
                await _audit.Log("ShamCashConfirmRadius", "ShamCashPayment", id,
                    string.Join("؛ ", networkWarnings), "Warning");
            }
            row.StaffNotes = Trim(confirmationNote, MaxNoteLength);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                await _audit.Log("ShamCashConfirmUnlinked", "ShamCashPayment", id,
                    $"{row.Number}: كُتبت {document} ولم يُوسَم السطر — أكّد الوسم من شاشة الفواتير ({ex.Message})", "Failed");
                throw new Exception($"كُتبت الوثيقة {document} ولم يُوسَم طلبُ السداد بها — راجعها من شاشة الفواتير");
            }

            await _audit.Log("ShamCashConfirm", "ShamCashPayment", id,
                $"{row.Number} → {document}: {row.Amount:N2} {row.Currency} = {row.AmountBase:N0} ل.س في {InvoiceCurrency.AccountName(accountCode)}");

            return await DetailAsync(id);
        }

        public async Task<ShamCashPaymentDetailDto> RejectAsync(int id, HandleShamCashPaymentDto dto, int? userId)
        {
            var row = await _context.ShamCashPayments.FirstOrDefaultAsync(p => p.Id == id);
            if (row == null) return null;

            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), row.ClientId, "طلب السداد");
            EnsurePending(row);

            // الرفضُ بلا سببٍ لا يُقرأ: العميل الذي رُفض وعده يحتاج أن يعرف ماذا يعدّل،
            // وإلا أعاد إرسال الرقم نفسه عشر مرات.
            var note = Trim(dto?.Notes, MaxNoteLength);
            if (string.IsNullOrWhiteSpace(note))
                throw new Exception("اكتب سبب الرفض — يظهر للمشترك في بوابته");

            row.Status = "Rejected";
            row.HandledAt = DateTime.Now;
            row.HandledBy = userId;
            row.StaffNotes = note;
            await _context.SaveChangesAsync();

            await _audit.Log("ShamCashReject", "ShamCashPayment", row.Id, $"{row.Number}: {note}");
            return await DetailAsync(row.Id);
        }

        private void EnsurePending(ShamCashPayment row)
        {
            if (row.Status == "Pending") return;
            throw new Exception(row.Status switch
            {
                "Confirmed" => "هذا السداد مُؤكَّد سابقاً — وثيقتُه مكتوبة، عالج الوثيقة نفسها",
                "Rejected" => "هذا السداد مرفوض — اطلب من المشترك سداداً جديداً بالرقم الصحيح",
                _ => "الطلب ملغى ولا يُؤكَّد"
            });
        }

        private async Task<string> BoxCodeAsync(int cashBoxId)
        {
            var code = await _context.CashBoxes.Where(b => b.Id == cashBoxId)
                .Select(b => b.Code).FirstOrDefaultAsync();
            if (code == null) throw new Exception("الصندوق المختار غير موجود");
            return code;
        }

        // ── القراءة ───────────────────────────────────────────────────────────────

        private async Task<ShamCashPaymentDetailDto> DetailAsync(int id)
        {
            var row = await _context.ShamCashPayments.AsNoTracking()
                .Include(p => p.Client)
                .Include(p => p.Plan)
                .Include(p => p.SalesInvoice)
                .Include(p => p.HandledUser)
                .FirstOrDefaultAsync(p => p.Id == id);
            if (row == null) return null;

            var dto = Map(row);
            await DecorateAsync(new List<ShamCashPaymentListDto> { dto });
            return dto;
        }

        /// <summary>
        /// إسقاطٌ يترجَم إلى SQL: لا Format ولا IsNullOrWhiteSpace داخل الرحلة — الاسم
        /// الفارغ يُقارَن بنصّه ويُردّ إلى اسم الدخول، والمبالغ تُجمع بلا ملفاتٍ كاملة.
        /// </summary>
        private static ShamCashPaymentListDto Project(ShamCashPayment p) => new ShamCashPaymentListDto
        {
            Id = p.Id,
            Number = p.Number,
            ClientId = p.ClientId,
            ClientName = p.Client != null
                ? (p.Client.FullName != null && p.Client.FullName != "" ? p.Client.FullName : p.Client.Username)
                : null,
            TargetType = p.TargetType,
            TargetId = p.TargetId,
            TargetLabel = p.Plan != null ? "تجديد باقة «" + p.Plan.Name + "»"
                : (p.TargetType == SubscriptionTarget ? "تجديد اشتراك" : null),
            Amount = p.Amount,
            Currency = p.Currency,
            ExchangeRate = p.ExchangeRate,
            AmountBase = p.AmountBase,
            DueAmount = p.DueAmount,
            Difference = Math.Round(p.AmountBase - p.DueAmount, 2),
            Status = p.Status,
            TransactionRef = p.TransactionRef,
            CreatedAt = p.CreatedAt,
            HandledAt = p.HandledAt,
            HandledByName = p.HandledUser != null
                ? (p.HandledUser.FullName != null && p.HandledUser.FullName != "" ? p.HandledUser.FullName : p.HandledUser.Username)
                : null,
            InvoiceNumber = p.SalesInvoice != null ? p.SalesInvoice.InvoiceNumber : null,
            SalesInvoiceId = p.SalesInvoiceId,
            PaymentId = p.PaymentId
        };

        private static ShamCashPaymentDetailDto Map(ShamCashPayment p)
        {
            var dto = new ShamCashPaymentDetailDto
            {
                SubscriptionId = p.SubscriptionId,
                ClientPhone = p.Client?.Phone,
                ClientNotes = p.ClientNotes,
                StaffNotes = p.StaffNotes,
                PlanName = p.Plan?.Name,
                LinkedDocumentDeleted = p.Status == "Confirmed" && !p.SalesInvoiceId.HasValue && !p.PaymentId.HasValue
            };
            Copy(Project(p), dto);
            return dto;
        }

        private static void Copy(ShamCashPaymentListDto from, ShamCashPaymentDetailDto to)
        {
            to.Id = from.Id;
            to.Number = from.Number;
            to.ClientId = from.ClientId;
            to.ClientName = from.ClientName;
            to.TargetType = from.TargetType;
            to.TargetId = from.TargetId;
            to.TargetLabel = from.TargetLabel;
            to.Amount = from.Amount;
            to.Currency = from.Currency;
            to.CurrencyLabel = from.CurrencyLabel;
            to.ExchangeRate = from.ExchangeRate;
            to.AmountBase = from.AmountBase;
            to.DueAmount = from.DueAmount;
            to.Difference = from.Difference;
            to.Status = from.Status;
            to.TransactionRef = from.TransactionRef;
            to.CreatedAt = from.CreatedAt;
            to.HandledAt = from.HandledAt;
            to.HandledByName = from.HandledByName;
            to.InvoiceNumber = from.InvoiceNumber;
            to.SalesInvoiceId = from.SalesInvoiceId;
            to.PaymentId = from.PaymentId;
        }

        /// <summary>
        /// تسميةُ المحفظة بالعربية وأرقامُ طلبات المتجر في رحلتين لا في رحلةٍ لكل سطر:
        /// TargetId مؤشّرٌ بلا رابطٍ أجنبي (قد يكون اشتراكاً أو طلباً)، فاسم الطلب
        /// يُجْمَع دفعةً واحدة.
        /// </summary>
        private async Task DecorateAsync(List<ShamCashPaymentListDto> rows)
        {
            if (rows.Count == 0) return;

            foreach (var r in rows)
            {
                r.CurrencyLabel = InvoiceCurrency.Label(r.Currency);
                if (r.Status == "Confirmed" && r.TargetType == OrderTarget && !r.SalesInvoiceId.HasValue)
                    r.TargetLabel = "طلبٌ حُذفت فاتورته";
            }

            var orderIds = rows.Where(r => r.TargetType == OrderTarget && r.TargetId > 0)
                .Select(r => r.TargetId.Value).Distinct().ToList();
            if (orderIds.Count == 0) return;

            var numbers = (await _context.ClientOrders.AsNoTracking()
                    .Where(o => orderIds.Contains(o.Id))
                    .Select(o => new { o.Id, o.OrderNumber }).ToListAsync())
                .ToDictionary(o => o.Id, o => o.OrderNumber);

            foreach (var r in rows.Where(r => r.TargetType == OrderTarget && r.TargetId.HasValue))
            {
                var label = numbers.TryGetValue(r.TargetId.Value, out var n)
                    ? $"شراء من الطلب {n}"
                    : "طلبٌ حُذف من سجلّ الطلبات";
                if (r.Status != "Confirmed" || r.SalesInvoiceId.HasValue) r.TargetLabel = label;
            }
        }

        /// <summary>
        /// ترقيم SC-2026-00001 على هيئة CO/SI. القراءة بأحدث رقمٍ نصيّ تكفي: العمود
        /// فريدٌ في المخطط، فالتصادمُ نادرٌ ويظهر برقمٍ موجود فيُعاد الطلب.
        /// </summary>
        private async Task<string> GenerateNumberAsync()
        {
            var prefix = $"SC-{DateTime.Now.Year}-";
            var last = await _context.ShamCashPayments
                .Where(p => p.Number.StartsWith(prefix))
                .OrderByDescending(p => p.Number)
                .Select(p => p.Number).FirstOrDefaultAsync();

            int seq = 1;
            if (last != null && int.TryParse(last.Substring(prefix.Length), out var n)) seq = n + 1;
            return $"{prefix}{seq:D5}";
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
