using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Helpers;

namespace ISPSystem.Services
{
    public class InvoiceService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;

        public InvoiceService(AppDbContext context, CashBoxService cashBoxes, BranchScopeService branches,
            ActorScopeService actors)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _branches = branches;
            _actors = actors;
        }

        /// <summary>
        /// هل يرى الطالبُ دفترَ الفواتيرِ كلَّهُ أم فواتيرَ يدِهِ فقط؟ العقدُ كلُّهُ في
        /// <see cref="ActorScopeService"/> — ثلاثُ حالاتٍ تُفتحُ للدفترِ كلِّه: المشرفُ
        /// (المديرُ والمحاسبُ)، وصاحبُ القدحِ المخوَّلِ «invoices.view.all»، وسياقٌ
        /// نظاميٌّ بلا طلبٍ أصلاً (المؤقّتُ، ترقيةُ قاعدةٍ، سكريبتٌ). الباقيُّ — الموظفُ
        /// العاديُّ والمقيّدُ — يقرَأُ ما فعّلَهُ هو، أمّا توكنُ عميلٍ أو طلبٌ بلا هويّةٍ
        /// فيُرفَضُ على هذا المحورِ لا يُفتَحُ لهُ، فالنافذةُ التي لا موظفَ خلفَها لا
        /// يقرّرُ أحدٌ لها ما يُرى.
        /// </summary>
        private Task<bool> SeesAllInvoicesAsync(BranchScope scope) =>
            _actors.SeesAllAsync(scope, ActorScopeService.InvoicesAll);

        /// <summary>
        /// شرطُ الفاعلِ على استعلامِ الفواتيرِ — يُطبَّقُ مرّةً واحدةً فيقرأُ القائمةَ
        /// والخلاصةَ معاً، فلا تقولُ «إجماليُّ المدفوعِ» مالاً لا ترى صفّاً منهُ.
        /// </summary>
        private Task<IQueryable<Invoice>> NarrowByActorAsync(IQueryable<Invoice> query, BranchScope scope) =>
            _actors.NarrowByActorAsync(query, scope, ActorScopeService.InvoicesAll,
                i => i.CreatedByUserId);

        /// <summary>
        /// الحارسُ على السطرِ الواحدِ كما على القائمةِ: منفذٌ بمعرّفٍ مباشر لا يفتحُ ما
        /// حجبتهُ القائمةُ، وإلا صارَ رقمُ الفاتورةِ في شريطِ العنوانِ تذكرةَ مرورٍ لكلِّ
        /// فواتيرِ الشركة. رفضٌ (٤٠٣) لا فارغٌ: «لا وجودَ» و«لا إذنَ» جوابان مختلفان.
        /// </summary>
        private Task EnsureActorVisible(BranchScope scope, Invoice invoice) =>
            _actors.EnsureActorVisibleAsync(scope, invoice?.CreatedByUserId,
                ActorScopeService.InvoicesAll, "الفاتورة");

        /// <summary>
        /// للمساراتِ التي تقرأُ الفاتورةَ بلا المرورِ بـGetById (تصديرُ pdf مثلاً):
        /// شرطٌ واحدٌ للحارسين، فلا تُحجَبُ صفٌّ في القائمةِ ويُستخرَجُ ورقاً من عنوانٍ
        /// مباشرٍ يحملُ اسمَ العميلِ وهاتفَه وعنوانَه ومبلغَه.
        /// </summary>
        public async Task EnsureVisibleAsync(Invoice invoice)
        {
            if (invoice == null) return;
            await EnsureActorVisible(await _branches.CurrentAsync(), invoice);
        }

        /// <summary>
        /// رقم فاتورة مضمون عدم تكراره. بصيغة الوقت بالثواني + العميل كان فاتورتان
        /// لنفس العميل في نفس الثانية تخرجان بنفس الرقم (قياساً: INV-20261122093350-11
        /// مرتين)، ولا فهرس فريد في قاعدة البيانات يوقف ذلك — فيصبح مستندان مختلفان
        /// بمرجع واحد ولا يميّزهما المحاسب. تُفحص المحفوظ في القاعدة والمضاف في نفس
        /// الدورة ولم يُحفظ بعد، لأن دورة الفوترة الآلية تحفظ كلها دفعة واحدة في النهاية.
        /// </summary>
        public static async Task<string> NextNumber(AppDbContext context, string prefix, int clientId)
        {
            var stem = $"{prefix}-{DateTime.Now:yyyyMMddHHmmss}-{clientId}";

            var used = (await context.Invoices
                    .Where(i => i.InvoiceNumber.StartsWith(stem))
                    .Select(i => i.InvoiceNumber)
                    .ToListAsync())
                .ToHashSet();

            foreach (var local in context.ChangeTracker.Entries<Invoice>()
                         .Where(e => e.State == EntityState.Added)
                         .Select(e => e.Entity.InvoiceNumber))
                used.Add(local);

            if (!used.Contains(stem))
                return stem;

            // اللاحقة لا تُعدّ من واحد داخل كل نداء: طلبان متزامنان لنفس العميل في
            // نفس الثانية يقرآن المجموعة المحفوظة نفسها — فصفّ الأول لم يكن التُزم
            // بعد حين سأل الثاني — وكان كلاهما يقترح «-1». عدّاد العملية لا يتكرر،
            // وبقي فحص القاعدة حاجزاً بعد إعادة التشغيل.
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var candidate = $"{stem}-{Interlocked.Increment(ref _numberTail)}";
                if (!used.Contains(candidate))
                    return candidate;
            }

            throw new Exception("تعذّر توليد رقم فاتورة فريد — أعد المحاولة");
        }

        private static long _numberTail;

        public async Task<Invoice> Create(CreateInvoiceDto dto)
        {
            // للفاتورة فرعٌ في الجدول: مركزها مركز عميلها، فالحارس على العميل هو
            // حارسها. بلا هذا الحارس يُنشئ موظّف مركزٍ فاتورةً على عميل جاره.
            await _branches.EnsureClientVisible(await _branches.CurrentAsync(), dto.ClientId, "الفاتورة");

            var invoice = new Invoice
            {
                InvoiceNumber = await NextNumber(_context, "INV", dto.ClientId),
                ClientId = dto.ClientId,
                SubscriptionId = dto.SubscriptionId,
                Total = dto.Total,
                SubTotal = dto.Total,
                Tax = 0,
                Discount = 0,
                Date = DateTime.Now,
                DueDate = dto.DueDate,
                IsPaid = false,
                Status = "Pending",
                // الوسمُ هنا لا في الكنترولر: كلُّ من يصدرُ فاتورةً يدوياً يمرُّ بهذه
                // البوابة، فلا تُترَكُ صفٌّ بلا فاعلٍ لأن استُدعِيَ من مسارٍ آخر.
                CreatedByUserId = _branches.CurrentUserId()
            };

            _context.Invoices.Add(invoice);
            await _context.SaveChangesAsync();
            return invoice;
        }

        /// <summary>
        /// صفحة واحدة من فواتير الاشتراك + خلاصتها.
        ///
        /// كان المسار يحمّل كل الفواتير مع عملائها واشتراكاتها وخططها، ثم كل دفعات
        /// كل الفواتير، ثم يجمعها في الذاكرة — والواجهة ترسل page/pageSize يُتجاهلان.
        /// كل تفعيل أو تجديد يضيف فاتورة، فالحجم ينمو بلا سقف مع الزمن.
        ///
        /// الخلاصة (المدفوع/الغير مدفوع/المتأخر) تُحسب في SQL لا من الصفحة: لو حُسبت
        /// مما يُعرض لأظهر «إجمالي الفواتير = 25» في دفتر فيه آلاف، وهذا خطأ في مال.
        /// وهي تُحسب من الاستعلام المرشَّح لا من الجدول: خلاصةٌ على كل الدفتر مع
        /// صفوف مركز واحد تجمع مالَ مراكزٍ لا يراها الموظّف في شاشته — خطأٌ في المال
        /// ونزيفُ بيانات في آن.
        /// </summary>
        public async Task<InvoicePage> GetPagedDetailed(int page, int pageSize, int? branchId = null)
        {
            if (page < 1) page = 1;
            // سقف صريح بدل التجاهل: من يطلب 1000 صفّاً يأخذ 200، لا 25 على حين غِرّة
            if (pageSize < 1) pageSize = DefaultPageSize;
            if (pageSize > MaxPageSize) pageSize = MaxPageSize;

            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");

            var now = DateTime.Now;
            // مركز الفاتورة = مركز عميلها (لا فرع في جدول الفواتير).
            var query = _branches.FilterByClient(_context.Invoices.AsNoTracking(), scope,
                i => i.ClientId, branchId);
            // المركزُ وحدهُ لا يكفي: في المركزِ الواحدِ مَن فعّلَ ومَن لم يفعّل. الشرطُ
            // على نفسِ الاستعلامِ يبقي الخلاصةَ العدديةَ على ما يراهُ صاحبُ الشاشة.
            query = await NarrowByActorAsync(query, scope);

            var byPaid = await query
                .GroupBy(i => i.IsPaid)
                .Select(g => new { Paid = g.Key, Count = g.Count(), Sum = g.Sum(i => i.Total) })
                .ToListAsync();
            var overdueCount = await query.CountAsync(i => !i.IsPaid && i.DueDate < now);

            var pageRows = await query
                .OrderByDescending(i => i.Date)
                .ThenByDescending(i => i.Id)
                .Skip(Paging.Offset(page, pageSize))
                .Take(pageSize)
                .Select(i => new
                {
                    i.Id,
                    i.InvoiceNumber,
                    i.ClientId,
                    ClientName = i.Client.FullName,
                    ClientUsername = i.Client.Username,
                    BranchId = i.Client.BranchId,
                    i.SubscriptionId,
                    PlanName = i.Subscription.Plan.Name,
                    PlanSpeed = i.Subscription.Plan.Speed,
                    i.SubTotal,
                    i.Tax,
                    i.Discount,
                    i.Total,
                    i.Date,
                    i.DueDate,
                    i.IsPaid,
                    i.PaidAt,
                    i.Status,
                    i.Notes,
                    IsOverdue = !i.IsPaid && i.DueDate < now
                })
                .ToListAsync();

            // دفعات هذه الصفحة فقط، بالحقول التي تُعرض: كانت الدفعة كلها تُحمَّل
            // بكيانها وصندوقها لكل الفواتير.
            var invoiceIds = pageRows.Select(r => r.Id).ToList();
            var pays = await _context.Payments
                .AsNoTracking()
                .Where(p => p.InvoiceId.HasValue && invoiceIds.Contains(p.InvoiceId.Value))
                .OrderByDescending(p => p.Date)
                .Select(p => new
                {
                    p.Id,
                    p.InvoiceId,
                    p.Amount,
                    p.CashBoxId,
                    CashBoxName = p.CashBox.Name,
                    CashBoxCode = p.CashBox.Code
                })
                .ToListAsync();

            // الترتيب المنحدر محفوظ داخل كل مجموعة، فأول عنصر هو الأحدث كما كان
            var payByInvoice = pays
                .GroupBy(p => p.InvoiceId.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var rows = pageRows.Select(i =>
            {
                payByInvoice.TryGetValue(i.Id, out var list);
                var primaryPay = list?.FirstOrDefault();
                return (object)new
                {
                    i.Id,
                    i.InvoiceNumber,
                    i.ClientId,
                    i.ClientName,
                    i.ClientUsername,
                    i.BranchId,
                    i.SubscriptionId,
                    i.PlanName,
                    i.PlanSpeed,
                    i.SubTotal,
                    i.Tax,
                    i.Discount,
                    i.Total,
                    i.Date,
                    i.DueDate,
                    i.IsPaid,
                    i.PaidAt,
                    i.Status,
                    i.Notes,
                    i.IsOverdue,
                    // ربط صندوق التفعيلات عبر الدفعة
                    CashBoxId = primaryPay?.CashBoxId,
                    CashBoxName = primaryPay?.CashBoxName ?? (i.IsPaid ? null : "صندوق التفعيلات (عند السداد)"),
                    CashBoxCode = primaryPay?.CashBoxCode,
                    PaymentId = primaryPay?.Id,
                    PaymentsCount = list?.Count ?? 0,
                    PaidAmount = list?.Sum(p => p.Amount) ?? 0
                };
            }).ToList();

            return new InvoicePage
            {
                Page = page,
                PageSize = pageSize,
                Total = byPaid.Sum(g => g.Count),
                PaidAmount = byPaid.Where(g => g.Paid).Sum(g => g.Sum),
                UnpaidAmount = byPaid.Where(g => !g.Paid).Sum(g => g.Sum),
                OverdueCount = overdueCount,
                Rows = rows
            };
        }

        public const int DefaultPageSize = 25;
        public const int MaxPageSize = 200;

        public async Task<List<Invoice>> GetAll()
        {
            return await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Subscription)
                    .ThenInclude(s => s.Plan)
                .OrderByDescending(i => i.Date)
                .ToListAsync();
        }

        public async Task<Invoice> GetById(int id)
        {
            var invoice = await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Subscription)
                    .ThenInclude(s => s.Plan)
                .FirstOrDefaultAsync(i => i.Id == id);

            var scope = await _branches.CurrentAsync();

            // الحارس هنا لا في الكنترولر: القائمة المرشَّحة تمنح نظرةً، والمنفذ
            // بمعرّفٍ مباشر كان يمنح تعديلاً وسداداً — وحارسٌ واحد يسدّ الاثنين.
            // وبوابةُ العميلِ لا تدخلُ من هنا: لها GetOwnedById، فمحاورُ الموظفينَ
            // تُرفَضُ عندَها لا تُطوى، والدخولُ من هذا البابِ يعني موظفاً.
            if (invoice != null)
            {
                await _branches.EnsureClientVisible(scope, invoice.ClientId, "الفاتورة");
                await EnsureActorVisible(scope, invoice);
            }

            return invoice;
        }

        /// <summary>
        /// فاتورةٌ يقرؤها صاحبُها من بوابةِ العميلِ لا من دفترِ الموظفين: المِلكيّةُ
        /// تُفتَّشُ في الاستعلامِ نفسِهِ لا بعدَهُ، فسطرُ جارِهِ يُجابُ عنه «غيرُ موجودة»
        /// ولا يُرى ثم يُدفَن. ولا حارسَ هنا على المركزِ ولا على الفاعلِ — محورانِ
        /// وُضِعا لموظفٍ، ومَن لا موظفَ خلفَ طلبِهِ لا يُسألانِ بل لا يَمسّانِهِ.
        /// </summary>
        public async Task<Invoice> GetOwnedById(int id, int clientId)
        {
            return await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Subscription)
                    .ThenInclude(s => s.Plan)
                .FirstOrDefaultAsync(i => i.Id == id && i.ClientId == clientId);
        }

        /// <summary>
        /// سداد فاتورة اشتراك → إنشاء دفعة + قيد وارد. الصندوقُ ما لم يُحدَّد هو صندوقُ
        /// التفعيلات (ACT)، وإن طُولبت عملةُ دفعٍ نزل المالُ في جيبِها بسعرِ يومِها.
        /// </summary>
        public async Task<object> MarkAsPaid(
            int id, int? userId = null, int? cashBoxId = null,
            string settlementCurrency = null, decimal? settlementRate = null,
            bool actorIsSupervisor = false)
        {
            var scope = await _branches.CurrentAsync();

            var invoice = await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Subscription)
                    .ThenInclude(s => s.Plan)
                .FirstOrDefaultAsync(i => i.Id == id);

            if (invoice == null)
                throw new Exception("الفاتورة غير موجودة");

            // السداد مالٌ داخل صندوق: الفاتورة خارج مراكز الموظّف تُرفض قبل أن يهتزّ
            // أي رصيد، لا تُقْبَض ثم تُخفى عن قائمته فتبدو الدفعُ كأنها لم تسجَل.
            await _branches.EnsureClientVisible(scope, invoice.ClientId, "الفاتورة");
            // والفاعلُ كالمركز: ما لا يظهرُ في قائمتِهِ لا يُسدَّدُ بمعرّفٍ يعرفُهُ غيرُه،
            // وإلا كان السدادُ نافذةً تقرأُ ما حجبتَهُ القائمةُ وتُثبِتُ مالاً عليهِ.
            await EnsureActorVisible(scope, invoice);

            if (invoice.IsPaid)
                throw new Exception("الفاتورة مدفوعة مسبقاً");

            // صندوقُ القبض: التفعيلاتُ افتراضياً لفواتير الاشتراك، وصندوقُ العملة
            // المطلوبة إن كانت، والصندوقُ الصريحُ يُكرَّم وإن خالف تلك العملة.
            var box = await _cashBoxes.PickReceiptBoxAsync(
                cashBoxId, invoice.Client?.BranchId, settlementCurrency, null, "ACT",
                actorUserId: userId, actorIsSupervisor: actorIsSupervisor);

            // صندوقٌ بمركزٍ خارج نطاقه مرفوض: المال الذي يدخل رفّاً لا يُجبر صاحبه على
            // جرده. أما الصندوق المركزي (بلا فرع) فيبقى متاحاً للمُقيَّد — صناديق
            // المراكز تأتي في «صناديق المراكز/العُهد»، وحجب المركزي اليوم يُعطّل
            // التحصيل ولا يُضيف حماية.
            if (box.BranchId.HasValue)
                _branches.EnsureVisible(scope, box.BranchId, "الصندوق");

            // حساب إيرادات الاشتراكات إن وُجد
            var revenueAccount = await _context.Accounts
                .FirstOrDefaultAsync(a => a.Code == "4103" && a.IsActive);

            // سداد الفاتورة يكتب حالة الفاتورة والدفعة وحالة العميل في حفظ واحد، ثم
            // حركة الصندوق وقيدها في حفظ ثانٍ: فشل الثاني كان يترك فاتورة «مدفوعة»
            // بلا قبض في الصندوق وبلا قيد في الدفتر.
            using var tx = await _context.Database.BeginTransactionAsync();

            // القراءةُ تمت قبلَ المعاملة: سدادان متزامنان على الفاتورةِ نفسِها كانا
            // يقرآن «غير مدفوعة» ويكتبان دفعتين ويُدخلان قيدين على صندوق. القفلُ
            // يُعيدُ القراءةَ على ما كتبَهُ صاحبُ المعاملةِ السابقة، والفهرسُ الفريدُ
            // على InvoiceId هو حاجزُ اللحظةِ الأخيرة.
            await _context.Invoices
                .FromSqlInterpolated($"SELECT * FROM `Invoices` WHERE `Id` = {id} LIMIT 1 FOR UPDATE")
                .FirstOrDefaultAsync();
            await _context.Entry(invoice).ReloadAsync();
            if (invoice.IsPaid)
                throw new Exception("الفاتورة مدفوعة مسبقاً");

            invoice.IsPaid = true;
            invoice.PaidAt = DateTime.Now;
            invoice.Status = "Paid";

            var payment = new Payment
            {
                ClientId = invoice.ClientId,
                SubscriptionId = invoice.SubscriptionId,
                InvoiceId = invoice.Id,
                Amount = invoice.Total,
                Date = DateTime.Now,
                PaymentMethod = "Cash",
                Status = "Completed",
                Notes = $"سداد فاتورة اشتراك {invoice.InvoiceNumber}",
                CashBoxId = box.Id,
                // الدفعةُ مالٌ في يد، فسطرُها يعرفُ صاحبَ اليدِ كما يعرفُهُ سطرُ
                // الفاتورةِ: تُقرأُ من التوكنِ أولاً، لأنَّ ما ترسلُهُ الشاشةُ عن
                // «مستخدمِها» ليس شهادةً على مَن ضغطَ الزرّ.
                CreatedByUserId = _actors.ActorId ?? userId
            };
            _context.Payments.Add(payment);

            // تحديث حالة دفع العميل
            var client = invoice.Client ?? await _context.Clients.FindAsync(invoice.ClientId);
            if (client != null)
                client.PaymentStatus = "Paid";

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException dup) when (PaymentService.IsDuplicateInvoicePayment(dup))
            {
                throw new Exception("سبقتك دفعةٌ على هذه الفاتورة في اللحظةِ نفسها — الثانيةُ لم تُسجَّل");
            }

            if (invoice.Total > 0)
            {
                // الفاتورةُ ليرةٌ والجيبُ قد يكون بدولار: ما يدخل صندوقَ الدولار عددُ
                // ما دُفع منه لا عددُ ما كُتب على الفاتورة.
                var settled = await _cashBoxes.PostLiraReceiptAsync(
                    box.Id,
                    invoice.Total,
                    revenueAccount?.Id ?? box.AccountId,
                    "Invoice",
                    invoice.Id,
                    $"فاتورة اشتراك {invoice.InvoiceNumber} — {client?.FullName ?? client?.Username}",
                    userId,
                    payment.Date,
                    settlementRate,
                    actorIsSupervisor);
                payment.SettlementCurrency = settled.Currency;
                payment.SettlementRate = settled.SettlementRate;
                payment.SettlementAmount = settled.Amount;
                await _context.SaveChangesAsync();
            }

            tx.Commit();

            return new
            {
                invoice.Id,
                invoice.InvoiceNumber,
                invoice.Total,
                invoice.IsPaid,
                invoice.PaidAt,
                invoice.Status,
                PaymentId = payment.Id,
                CashBoxId = box.Id,
                CashBoxName = box.Name,
                CashBoxCode = box.Code,
                SettlementCurrency = payment.SettlementCurrency,
                SettlementRate = payment.SettlementRate,
                SettlementAmount = payment.SettlementAmount,
                message = $"تم سداد الفاتورة وقُبِض المبلغ في {box.Name}"
            };
        }
    }

    /// <summary>صفحة الفواتير مع أرقامها الكلية: Total والحسابات لكل السجل، لا للصفحة.</summary>
    public class InvoicePage
    {
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int Total { get; set; }
        public decimal PaidAmount { get; set; }
        public decimal UnpaidAmount { get; set; }
        public int OverdueCount { get; set; }
        public List<object> Rows { get; set; } = new List<object>();
    }
}
