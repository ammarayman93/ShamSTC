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
        public int? InvoiceId { get; set; }
        public string InvoiceNumber { get; set; }
        public int? SubscriptionId { get; set; }
        public DateTime? NewEndDate { get; set; }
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
        private readonly MessagingService _messaging;

        public PaymentService(AppDbContext context, CashBoxService cashBoxes, BranchScopeService branches,
            MessagingService messaging)
        {
            _context = context;
            _cashBoxes = cashBoxes;
            _branches = branches;
            _messaging = messaging;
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
        /// تحصيل اشتراك / دفعة عميل → صندوق التفعيلات (ACT) دائماً ما لم يُحدد صندوق آخر.
        /// يربط الفاتورة إن وُجدت، ويمدّد الاشتراك حتى الساعة 12 ظهراً.
        /// </summary>
        /// <param name="wallet">
        /// لا شيءَ حين يمرّ المالُ في صندوق. وحين يكون القبض في محفظة شام كاش تُمرَّر
        /// الحسابُ والمبلغُ بعملتِه وسعرُه، فتُكتب قيمتُه بالليرة في الدفتر من طبقة
        /// العملة بلا حركةِ صندوقٍ لا يملكها أحد.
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
            string referenceNumber = null)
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

            // التحصيل يكتب خمس جهات: تمديد الاشتراك، الفاتورة، الدفعة، حالة العميل،
            // ثم حركة الصندوق وقيدها. كانت تُحفظ على ثلاث SaveChanges متتالية بلا
            // معاملة، فأي انقطاع في الوسط يترك مالاً بلا قيد أو فاتورة مغلقة بلا دفعة.
            using var tx = await _context.Database.BeginTransactionAsync();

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

            // تمديد الاشتراك (تحصيل اشتراك)
            if (extendSubscription && activeSubscription != null)
            {
                var duration = activeSubscription.Plan?.DurationDays ?? 30;
                if (duration < 1) duration = 30;
                activeSubscription.EndDate = SubscriptionService.ExtendEndAtNoon(activeSubscription.EndDate, duration);
                activeSubscription.IsActive = true;
                activeSubscription.Status = "Active";
                activeSubscription.PaidAmount += amount;
                activeSubscription.RenewedAt = DateTime.Now;
            }

            // صندوق التفعيلات افتراضي — ما عدا القبض في محفظةٍ إلكترونية فلا صندوقَ له:
            // المالُ لم يدخل يداً، وعدُّه ليراتٍ في رصيد صندوقٍ يُقرِّئ الميزان كذباً.
            // يُسأل الصندوقُ المُنتقى عن عملته قبل أي شيء.
            CashBox box = null;
            if (cashBoxId.HasValue && cashBoxId.Value > 0)
                box = await _context.CashBoxes.FirstOrDefaultAsync(c => c.Id == cashBoxId.Value && c.IsActive);

            if (wallet == null)
            {
                if (box == null)
                    box = await _context.CashBoxes.FirstOrDefaultAsync(c => c.Code == "ACT" && c.IsActive);
                if (box == null)
                    throw new Exception("صندوق التفعيلات (ACT) غير موجود — أعد تهيئة المحاسبة");
            }
            else if (box != null)
                InvoiceCurrency.EnsureWalletBoxMatches(box.Code, wallet.Money.Currency);

            // قبضُ مركزٍ في صندوق مركزٍ آخر يُجوّف رفّ هذا وتُنفّخ رفّ ذاك. الصندوق
            // المركزي (بلا فرع) يبقى مشروعاً للمُقيَّد إلى أن تُفتح صناديق المراكز.
            if (box != null && box.BranchId.HasValue)
                _branches.EnsureVisible(scope, box.BranchId, "الصندوق");

            var revenueAccount = await _context.Accounts
                .FirstOrDefaultAsync(a => a.Code == "4103" && a.IsActive);

            // إنشاء فاتورة إن لم تُمرَّر (فاتورة اشتراك مدفوعة)
            if (invoice == null && activeSubscription != null)
            {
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
                    Notes = notes ?? "تحصيل اشتراك"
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
                CashBoxId = box?.Id
            };

            _context.Payments.Add(payment);
            client.PaymentStatus = "Paid";
            if (client.Status == "Expired" || client.Status == "Suspended")
                client.Status = "Active";

            await _context.SaveChangesAsync();

            if (wallet != null)
                await _cashBoxes.PostForeignAsync(
                    wallet.AccountCode, wallet.Money.Currency, wallet.Money.Amount,
                    wallet.Money.Rate, "In", "Payment", payment.Id,
                    revenueAccount?.Code ?? "4103", payment.Notes, payment.Date);
            else
                await _cashBoxes.PostReference(
                    box.Id,
                    "In",
                    amount,
                    revenueAccount?.Id ?? box.AccountId,
                    "Payment",
                    payment.Id,
                    payment.Notes,
                    userId);

            tx.Commit();

            // بعد الإغلاق لا قبله: رسالةُ «تم تفعيل اشتراكك» التي تسبق القيدَ المزدوج
            // قد تعدُ بمالٍ لم يُقبَض. الطبقةُ لا ترمي، ففشلُ الرسالةِ لا يردّ الدفعة.
            if (activeSubscription != null && extendSubscription)
                await _messaging.EnqueueActivationAsync(activeSubscription.Id, userId);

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
                InvoiceId = invoice?.Id,
                InvoiceNumber = invoice?.InvoiceNumber,
                SubscriptionId = activeSubscription?.Id,
                NewEndDate = activeSubscription?.EndDate
            };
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
                referenceNumber: dto.ReferenceNumber);
        }

        public async Task<IEnumerable<object>> GetAll(int? branchId = null)
        {
            // مركز الدفعة = مركز عميلها (لا فرع في جدول الدفعات).
            var scope = await _branches.CurrentAsync();
            _branches.EnsureFilter(scope, branchId, "الفرع المطلوب");
            var query = _branches.FilterByClient(_context.Payments, scope,
                p => p.ClientId, branchId);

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
                    p.InvoiceId,
                    InvoiceNumber = p.Invoice != null ? p.Invoice.InvoiceNumber : null,
                    p.SubscriptionId
                })
                .ToListAsync();
        }
    }
}
