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
    /// إيصاليةُ التحصيل — الأسماء نفسها التي كانت تخرج من النوع المجهول، فلا تقرأ
    /// الواجهة خانةً اختفت. المُعرَّف هنا لأن مَن يُوسِم الدفعةَ بطلب سدادٍ يحتاجها.
    /// </summary>
    public class PaymentReceipt
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string Status { get; set; }
        public int? CashBoxId { get; set; }
        public string CashBoxName { get; set; }
        public string CashBoxCode { get; set; }

        /// <summary>كم دخل الصندوقَ فعلياً: عملتُه عددُها وسعرُ يومِ القبض.</summary>
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }
        public int? InvoiceId { get; set; }
        public string InvoiceNumber { get; set; }
        public int? SubscriptionId { get; set; }
        public DateTime? NewEndDate { get; set; }

        /// <summary>
        /// ما لم يصلْ إلى الشبكةِ بعدَ القبضِ: قائمةٌ فارغةٌ تعني أنَّ البطاقةَ طابقتِ
        /// اللوحةَ، وكلُّ جملةٍ فيها سطرٌ في RADIUS أو على الراوترِ لم يُكتبْ — فالمالُ
        /// في الجيبِ والدخولُ موصدٌ، ولا يجوزُ أن يغطّيَ هذا إيصالٌ يقولُ «تمّ».
        /// </summary>
        public List<string> RadiusWarnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// قبضٌ في محفظةٍ إلكترونية لا في صندوقٍ بيد موظف: القيمةُ تُقيَّد في حساب
    /// المحفظة مباشرةً، فلا حركةَ صندوقٍ تُضاف إليها. عدُّ ما في التطبيق ليراتٍ في
    /// رصيدِ صندوقٍ يُقرِّئ الميزان كذباً، لأن المالَ لم يدخل يداً قطّ.
    /// </summary>
    public sealed class WalletCollection
    {
        public WalletCollection(string accountCode, MoneyInBase money)
        {
            AccountCode = accountCode;
            Money = money;
        }

        /// <summary>حساب المحفظة الذي يُمسك القيمة: 1104 بالليرة، 1105 بالدولار.</summary>
        public string AccountCode { get; }

        /// <summary>المبلغ بوحداتِ عملته وقيمته بالليرة — وهي ما يرحَّل للدفتر.</summary>
        public MoneyInBase Money { get; }
    }

    public class PaymentService
    {
        private readonly AppDbContext _context;
        private readonly CashBoxService _cashBoxes;
        private readonly BranchScopeService _branches;
        private readonly ActorScopeService _actors;
        private readonly MessagingService _messaging;
        private readonly SubscriptionProvisioningService _provisioning;

        public PaymentService(AppDbContext context, CashBoxService cashBoxes, BranchScopeService branches,
            ActorScopeService actors, MessagingService messaging, SubscriptionProvisioningService provisioning)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _branches = branches;
            _actors = actors;
            _messaging = messaging;
            _provisioning = provisioning;
        }

        /// <summary>
        /// طريقة الدفع كما يسمّيها المحاسب (نقد / زين كاش / مجانية…): كانت الدفعة تُكتب
        /// "Cash" دائماً مهما أُرسل، فتظهر دفعة مجانية في تقرير الصندوق نقداً. العمود نص
        /// حرّ بلا طول أقصى، والفراغ يُفهم نقداً؛ أما تحييد الصيغ فيُعالَج عند التصدير.
        /// </summary>
        private static string NormalizeMethod(string method)
        {
            var text = (method ?? string.Empty).Trim();
            return text.Length == 0 ? "Cash" : text;
        }

        /// <summary>
        /// تحصيل اشتراك / دفعة عميل → صندوق التفعيلات (ACT) ما لم يُحدد صندوقٌ أو عملةُ دفع.
        /// يربط الفاتورة إن وُجدت، ويمدّد الاشتراك حتى الساعة 12 ظهراً.
        /// </summary>
        /// <param name="wallet">
        /// لا شيءَ حين يمرّ المالُ في صندوق. وحين يكون القبض في محفظة شام كاش تُمرَّر
        /// الحسابُ والمبلغُ بعملتِه وسعرُه، فتُكتب قيمتُه بالليرة في الدفتر من طبقة
        /// العملة بلا حركةِ صندوقٍ لا يملكها أحد.
        /// </param>
        /// <param name="settlementCurrency">
        /// المبلغُ ليرةٌ دائماً لأن الباقات ليرة، لكن اليدَ قد تحمل دولاراً: تُسجَّل
        /// الدفعةُ في صندوقِ عملةِ الدفع بسعرِ يومِها. الفراغُ يعني جيبَ التفعيلات
        /// كما كان، وصندوقٌ صريحٌ يُكرَّم وإن خالف تلك العملة.
        /// </param>
        public async Task<PaymentReceipt> Pay(
            int clientId,
            decimal amount,
            int? cashBoxId = null,
            string notes = null,
            int? userId = null,
            int? invoiceId = null,
            bool extendSubscription = true,
            string paymentMethod = null,
            WalletCollection wallet = null,
            string referenceNumber = null,
            string settlementCurrency = null,
            decimal? settlementRate = null,
            bool actorIsSupervisor = false)
        {
            var client = await _context.Clients.FindAsync(clientId);
            if (client == null)
                throw new Exception("العميل غير موجود");

            if (amount <= 0)
                throw new Exception("المبلغ يجب أن يكون أكبر من صفر");

            // التحصيل يمسح مالَ مركز: العميل خارج مراكز الموظّف مُرفوض قبل أن تبدأ
            // المعاملة — لا بعد تمديد الاشتراك وحفظ الدفعة. المركز يُقرأ من الكيان
            // المحمَّل لا من الطلب، فلا يُصدَّق رقمُ فرعٍ في جسم الرسالة.
            var scope = await _branches.CurrentAsync();
            _branches.EnsureVisible(scope, client.BranchId, "العميل");

            // يدُ السطورِ الماليةِ في هذه المعاملة: التوكنُ إن كانَ وراءَ الطلبِ موظفٌ،
            // وإلا مَن سمّاهُ المُستدعي صراحةً — عاملُ شام كاش يسمّي مَن تولّى الطلبِ.
            // لا يُترَكُ سطرُ مالٍ بلا يدٍ وهو معروفٌ.
            var actor = _actors.ActorId ?? userId;

            // التحصيل يكتب خمس جهات: تمديد الاشتراك، الفاتورة، الدفعة، حالة العميل،
            // ثم حركة الصندوق وقيدها. كانت تُحفظ على ثلاث SaveChanges متتالية بلا
            // معاملة، فأي انقطاع في الوسط يترك مالاً بلا قيد أو فاتورة مغلقة بلا دفعة.
            using var tx = await _context.Database.BeginTransactionAsync();

            // قفلُ صفّ العميل أوّلَ ما تبدأ المعاملة: نقرةٌ مزدوجةٌ كانت تقرأ «لا دفعة»
            // في الطلبين ثم يكتب دفعتين ويمدّد دورةً كاملة. الترتيبُ ثابتٌ في النظام
            // كلّه — عميلٌ ثم فاتورة — لئلا يتقاطع قفلُ التحصيل مع قفلِ رفعِ السرعة.
            // بعد القفل تُؤخَذُ لقطةُ القراءة، فترى المعاملةُ ما كتبَهُ صاحبُها قبلها.
            await _context.Clients
                .FromSqlInterpolated($"SELECT * FROM `Clients` WHERE `Id` = {clientId} LIMIT 1 FOR UPDATE")
                .FirstOrDefaultAsync();

            // نقرة مزدوجة على زر التحصيل كانت تسجّل دفعتين وتمدّد الاشتراك دورة كاملة إضافية.
            // بلا فاتورة ممرّرة لا يعني بلا ربط: هذا المسار يخترع فاتورة «INV-PAY» ويلصقها
            // بالدفعة، فالحارس الذي كان يسأل عن InvoiceId == null لم يرَ نقرة العميل المشترك
            // إطلاقاً — أي أن الحارس كان يعمل على الشريحة التي لا يريدها أحد.
            var since = DateTime.Now.AddSeconds(-30);
            var recent = _context.Payments.Where(p => p.ClientId == clientId && p.Amount == amount && p.Date >= since);
            var isDuplicate = invoiceId.HasValue && invoiceId.Value > 0
                ? await recent.AnyAsync(p => p.InvoiceId == invoiceId)
                : await recent.AnyAsync(p => p.InvoiceId == null
                    || p.Invoice.InvoiceNumber.StartsWith("INV-PAY"));
            if (isDuplicate)
                throw new Exception("سبقتك دفعة مطابقة خلال آخر 30 ثانية — تحقق من سجل التحصيل قبل الإعادة");

            var activeSubscription = await _context.Subscriptions
                .Include(s => s.Plan)
                .Where(x => x.ClientId == clientId)
                .OrderByDescending(x => x.EndDate)
                .FirstOrDefaultAsync();

            Invoice invoice = null;
            if (invoiceId.HasValue && invoiceId.Value > 0)
            {
                invoice = await _context.Invoices.FindAsync(invoiceId.Value);
                if (invoice == null)
                    throw new Exception("الفاتورة غير موجودة");
                if (invoice.ClientId != clientId)
                    throw new Exception("الفاتورة لا تتبع لهذا العميل");
                if (invoice.IsPaid)
                    throw new Exception("الفاتورة مدفوعة مسبقاً");
                // بلا هذه المقارنة كان تحصيل 100 ل.س على فاتورة 3700 يُغلقها ويمنح
                // دورة كاملة: الإيراد ينقص والديون تختفي بلا أثر.
                if (amount < invoice.Total)
                    throw new Exception($"المبلغ {amount:N0} أقل من إجمالي الفاتورة {invoice.Total:N0} — لا تُغلق فاتورة بتحصيل ناقص");
            }

            // تمديد الاشتراك (تحصيل اشتراك) — نفسُ حسابِ التجديد: أيامُ «تفعيل 24
            // ساعة» المعلَّقةُ تُخصَمُ من المدّةِ ثم يُصفَّرُ العدّادُ، وإلا صار التحصيلُ
            // من شاشةِ المالِ باباً خلفياً يُهدي الأيامَ المجانيةَ ولا يقصُّها أبداً.
            // استثناءٌ مسمّى سببُهُ، لا فجوةٌ: التحصيلُ قبضُ مالٍ مستحقٍّ على بطاقةٍ قد
            // لا تراهُ يدُ الجابِي في دفترِها، فحاجزُ المُفعِّلِ هنا يردُّ قبضاً صحيحاً
            // ويُبقِي الدَّينَ مفتوحاً — وهو قرارُ خدمةِ مشتركٍ لا قرارُ صلاحياتٍ، ولا
            // يقطعُ دورةً ولا يبدّلُ باقةً، إنما يمدُّ بالمدّةِ المدفوعةِ وحدَها.
            // المحروسُ في هذا المسارِ: المركزُ قبلَ المعاملةِ، ويدُ القابضِ على الفاتورةِ
            // والدفعةِ، وصندوقُ المركزِ؛ وبابا تعديلِ البطاقةِ التامّانِ — التجديدُ
            // وإعادةُ كتابةِ الدورةِ — يبقيانِ محجوبينِ بيدِ مَن فعّلَها.
            if (extendSubscription && activeSubscription != null)
            {
                var planDays = activeSubscription.Plan?.DurationDays ?? 30;
                if (planDays < 1) planDays = 30;
                var duration = SubscriptionService.RenewalDays(planDays, activeSubscription.TempDaysGranted);
                activeSubscription.EndDate = SubscriptionService.ExtendEndAtNoon(activeSubscription.EndDate, duration);
                activeSubscription.IsActive = true;
                activeSubscription.Status = "Active";
                activeSubscription.PaidAmount += amount;
                activeSubscription.RenewedAt = DateTime.Now;
                activeSubscription.TempDaysGranted = 0;
            }

            // صندوقُ القبض: محفظةٌ إلكترونيةٌ لا جيبَ لها — المالُ لم يدخل يداً، وعدُّه
            // ليراتٍ في رصيد صندوقٍ يُقرِّئ الميزان كذباً. وإلا يُنتقى الجيبُ من الطلب:
            // صندوقٌ صريحٌ، أو عملةُ الدفع، أو التفعيلات كما كان.
            CashBox box = null;
            if (wallet != null)
            {
                if (cashBoxId.HasValue && cashBoxId.Value > 0)
                {
                    box = await _context.CashBoxes.FirstOrDefaultAsync(c => c.Id == cashBoxId.Value && c.IsActive);
                    if (box == null)
                        throw new Exception("الصندوق غير موجود أو غير نشط");
                    InvoiceCurrency.EnsureWalletBoxMatches(box.Code, wallet.Money.Currency);
                    // محفظةٌ في عهدةِ موظّفٍ آخر ليست «جيباً مرناً»: من أرسل معرّفَها
                    // بيده لا يودِع فيها ولو كانت نشطة.
                    _cashBoxes.EnsureCustody(box, userId, actorIsSupervisor);
                }
            }
            else
                box = await _cashBoxes.PickReceiptBoxAsync(
                    cashBoxId, client.BranchId, settlementCurrency, null, "ACT",
                    actorUserId: userId, actorIsSupervisor: actorIsSupervisor);

            // قبضُ مركزٍ في صندوق مركزٍ آخر يُجوّف رفّ هذا وتُنفّخ رفّ ذاك. الصندوق
            // المركزي (بلا فرع) يبقى مشروعاً للمُقيَّد إلى أن تُفتح صناديق المراكز.
            if (box != null && box.BranchId.HasValue)
                _branches.EnsureVisible(scope, box.BranchId, "الصندوق");

            var revenueAccount = await _context.Accounts
                .FirstOrDefaultAsync(a => a.Code == "4103" && a.IsActive);

            // إنشاء فاتورة إن لم تُمرَّر (فاتورة اشتراك مدفوعة)
            var invoiceCreated = false;
            if (invoice == null && activeSubscription != null)
            {
                invoiceCreated = true;
                invoice = new Invoice
                {
                    InvoiceNumber = await InvoiceService.NextNumber(_context, "INV-PAY", clientId),
                    ClientId = clientId,
                    SubscriptionId = activeSubscription.Id,
                    SubTotal = amount,
                    Tax = 0,
                    Discount = 0,
                    Total = amount,
                    Date = DateTime.Now,
                    DueDate = DateTime.Now,
                    IsPaid = true,
                    PaidAt = DateTime.Now,
                    Status = "Paid",
                    Notes = notes ?? "تحصيل اشتراك",
                    CreatedByUserId = actor
                };
                _context.Invoices.Add(invoice);
                await _context.SaveChangesAsync();
            }
            else if (invoice != null)
            {
                invoice.IsPaid = true;
                invoice.PaidAt = DateTime.Now;
                invoice.Status = "Paid";
            }

            var payment = new Payment
            {
                ClientId = clientId,
                SubscriptionId = activeSubscription?.Id ?? invoice?.SubscriptionId,
                InvoiceId = invoice?.Id,
                Amount = amount,
                Date = DateTime.Now,
                Status = "Completed",
                PaymentMethod = NormalizeMethod(paymentMethod),
                Notes = notes ?? $"تحصيل اشتراك — {client.FullName ?? client.Username}",
                // المرجعُ البنكيّ أو رقمُ العملية: العمودُ والقائمةُ في «المشترك 360»
                // وعمودُ «الرقم المرجعي» في دفتر المحاسبة كلُّهم يقرؤونه، فكان يضيع
                // عند الحفظ فيبقى السطرُ بلا سندٍ عند المطالبة.
                ReferenceNumber = string.IsNullOrWhiteSpace(referenceNumber) ? null : referenceNumber.Trim(),
                CashBoxId = box?.Id,
                CreatedByUserId = actor
            };

            _context.Payments.Add(payment);
            client.PaymentStatus = "Paid";
            if (client.Status == "Expired" || client.Status == "Suspended")
                client.Status = "Active";

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException dup) when (IsDuplicateInvoicePayment(dup))
            {
                // الفهرسُ الفريدُ هو الحاجزُ الأخير: بعد القفلِ لا يبقى مجالٌ لدفعتين،
                // لكن إن سبقَ طلبٌ آخرُ بلحظةٍ فقد يرفضهُ المفتاح. النصُّ الخامُ يحملُ
                // اسمَ الجدولِ والمفتاح، فلا يصل إلى شاشة.
                throw new Exception("سبقتك دفعةٌ على هذه الفاتورة في اللحظةِ نفسها — الثانيةُ لم تُسجَّل");
            }

            if (wallet != null)
                await _cashBoxes.PostForeignAsync(
                    wallet.AccountCode, wallet.Money.Currency, wallet.Money.Amount,
                    wallet.Money.Rate, "In", "Payment", payment.Id,
                    revenueAccount?.Code ?? "4103", payment.Notes, payment.Date);
            else
            {
                // الليرةُ هي السطرُ والجيبُ قد يكون بالدولار: ما يُضاف لصندوق الدولار
                // عددُ ما دُفع منه لا عددُ ما كُتب على الفاتورة.
                var settled = await _cashBoxes.PostLiraReceiptAsync(
                    box.Id, amount, revenueAccount?.Id ?? box.AccountId,
                    "Payment", payment.Id, payment.Notes, userId, payment.Date, settlementRate,
                    actorIsSupervisor);
                payment.SettlementCurrency = settled.Currency;
                payment.SettlementRate = settled.SettlementRate;
                payment.SettlementAmount = settled.Amount;
                await _context.SaveChangesAsync();
            }

            tx.Commit();

            // الفاتورةُ التي وُلدت هنا وحدَها تُعلَن؛ فاتورةٌ جاءت جاهزةً من مستدعٍ
            // عرف صاحبُها طريقَها سلفاً، وإعلانُها مرةً ثانيةٍ تكرارٌ لا خبر.
            if (invoiceCreated && invoice != null)
                await _messaging.EnqueueInvoiceAsync(invoice.Id, userId);

            var receiptWarnings = new List<string>();

            // الذرّيةُ أولاً ثمَ الشبكةُ: لا يُكتَبُ سطرُ RADIUS على مالٍ لم يُقبَض،
            // ولا يُعلَنُ نجاحٌ كاملٌ على شبكةٍ لم تصلْها الأسطر. التحصيلُ كانَ يمدّدُ
            // التاريخَ ويرفعُ حالةَ العميلِ ولا يلمسُ البطاقةَ — فيخرجُ الدافعُ من
            // الشاشةِ «نشطاً» ويدخلُ RADIUS مرفوضاً، إلى أن يفتحَ موظفٌ التفعيلَ يدوياً.
            if (activeSubscription != null && extendSubscription)
            {
                receiptWarnings = await _provisioning.ApplyActiveAsync(
                    client, activeSubscription.Plan, activeSubscription.EndDate, "تحصيل");

                // بعد الإغلاق لا قبله: رسالةُ «تمّ التجديد» التي تسبق القيدَ المزدوج
                // قد تعدُ بمالٍ لم يُقبَض. الطبقةُ لا ترمي، ففشلُ الرسالةِ لا يردّ الدفعة.
                await _messaging.EnqueueRenewalAsync(activeSubscription.Id, userId);
            }

            return new PaymentReceipt
            {
                Id = payment.Id,
                ClientId = payment.ClientId,
                Amount = payment.Amount,
                Date = payment.Date,
                Status = payment.Status,
                CashBoxId = payment.CashBoxId,
                CashBoxName = box?.Name,
                CashBoxCode = box?.Code,
                SettlementCurrency = payment.SettlementCurrency,
                SettlementRate = payment.SettlementRate,
                SettlementAmount = payment.SettlementAmount,
                InvoiceId = invoice?.Id,
                InvoiceNumber = invoice?.InvoiceNumber,
                SubscriptionId = activeSubscription?.Id,
                NewEndDate = activeSubscription?.EndDate,
                RadiusWarnings = receiptWarnings
            };
        }

        /// <summary>
        /// هل رفضَ(MySQL) إدراجَ الدفعةِ هو تكرارُ فاتورةٍ مدفوعة؟ الاستثناءُ المُغلَّفُ
        /// لا يُقرَأ منه إلا السطرُ الداخلي، والعلامةُ اسمُ الفهرسِ الفريد نفسه.
        /// </summary>
        internal static bool IsDuplicateInvoicePayment(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                var m = e.Message;
                if (m != null && (m.Contains("UX_Payments_InvoiceId") ||
                                  m.Contains("Duplicate entry") && m.Contains("InvoiceId")))
                    return true;
            }
            return false;
        }

        public async Task<object> Create(CreatePaymentDto dto, int? userId = null)
        {
            return await Pay(
                dto.ClientId,
                dto.Amount,
                dto.CashBoxId,
                dto.Notes,
                userId,
                dto.InvoiceId,
                extendSubscription: true,
                referenceNumber: dto.ReferenceNumber,
                settlementCurrency: dto.SettlementCurrency,
                settlementRate: dto.SettlementRate);
        }

        public async Task<IEnumerable<object>> GetAll(int? branchId = null)
        {
            // مركز الدفعة = مركز عميلها (لا فرع في جدول الدفعات).
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");
            var query = _branches.FilterByClient(_context.Payments, scope,
                p => p.ClientId, branchId);

            // والمركزُ وحدَهُ لا يفصلُ بين زميلينِ في المكتبِ نفسِه: الدفترُ ماليٌّ،
            // فسطرُ القيبانِ يعرفُ يدَ مَن قبضَ. من لا يملكُ «payments.view.all» يقرَأُ
            // قبوضَ نفسِه والسطورَ القديمةَ بلا يدٍ (NULL ظاهرٌ، وإلا صارَ الدفترُ فارغاً
            // في يدِ من لا ذنبَ لهُ في الترحيلِ).
            query = await _actors.NarrowByActorAsync(query, scope,
                ActorScopeService.PaymentsAll, p => p.CreatedByUserId);

            return await query
                .Include(p => p.Client)
                .Include(p => p.CashBox)
                .Include(p => p.Invoice)
                .OrderByDescending(p => p.Date)
                .Select(p => new
                {
                    p.Id,
                    p.ClientId,
                    ClientName = p.Client != null ? p.Client.FullName : null,
                    ClientUsername = p.Client != null ? p.Client.Username : null,
                    BranchId = p.Client != null ? p.Client.BranchId : null,
                    p.Amount,
                    p.Date,
                    p.Status,
                    p.PaymentMethod,
                    p.Notes,
                    p.CashBoxId,
                    CashBoxName = p.CashBox != null ? p.CashBox.Name : null,
                    CashBoxCode = p.CashBox != null ? p.CashBox.Code : null,
                    // الجيبُ الذي نزل فيه المال: الدفعةُ ليرِيّةُ السطر وقد دُفعت دولاراً.
                    p.SettlementCurrency,
                    p.SettlementRate,
                    p.SettlementAmount,
                    p.InvoiceId,
                    InvoiceNumber = p.Invoice != null ? p.Invoice.InvoiceNumber : null,
                    p.SubscriptionId
                })
                .ToListAsync();
        }
    }
}
