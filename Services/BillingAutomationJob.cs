using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ISPSystem.Services
{
    /// <summary>إعدادات الفوترة الآلية — تُربط من قسم Billing في appsettings</summary>
    public class BillingOptions
    {
        public bool Enabled { get; set; } = true;

        /// <summary>ساعة التشغيل اليومي بالتوقيت المحلي</summary>
        public int RunHour { get; set; } = 1;

        public int RunMinute { get; set; } = 30;

        /// <summary>كم يوم قبل انتهاء الاشتراك تُنشأ فاتورة التجديد المسبقة</summary>
        public int RenewalInvoiceDaysAhead { get; set; } = 7;
    }

    /// <summary>
    /// الفوترة الآلية — تعمل مرة يومياً:
    /// 1) ترقيم الفواتير غير المدفوعة المتأخرة إلى Overdue.
    /// 2) توليد فواتير تجديد مسبقة للاشتراكات القريبة من الانتهاء
    ///    (بحماية من التكرار: فاتورة معلّقة واحدة لكل اشتراك).
    /// لا تنشئ مدفوعات ولا تفصل أحداً — الفصل شغل ExpirationService،
    /// والتحصيل بقي يدوياً عبر شاشة الفواتير (حتى المرحلة 5).
    /// </summary>
    public class BillingAutomationJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<BillingAutomationJob> _logger;
        private readonly BillingOptions _options;

        public BillingAutomationJob(IServiceScopeFactory scopeFactory,
            IOptions<BillingOptions> options, ILogger<BillingAutomationJob> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("BillingAutomationJob معطّل من الإعدادات (Billing:Enabled=false)");
                return;
            }

            _logger.LogInformation("BillingAutomationJob بدأ — التشغيل اليومي الساعة {Hour:D2}:{Minute:D2}",
                _options.RunHour, _options.RunMinute);

            while (!stoppingToken.IsCancellationRequested)
            {
                var now = DateTime.Now;
                var nextRun = now.Date.AddHours(_options.RunHour).AddMinutes(_options.RunMinute);
                if (nextRun <= now)
                    nextRun = nextRun.AddDays(1);

                var delay = nextRun - now;
                _logger.LogInformation("أقرب تشغيل للفوترة الآلية: {Next} (بعد {Hours:F1} ساعة)",
                    nextRun, delay.TotalHours);

                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (TaskCanceledException) { break; }

                try
                {
                    await RunOnceAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "خطأ في دورة الفوترة الآلية");
                }
            }
        }

        /// <summary>دورة واحدة — public للاختبار والتشغيل اليدوي لاحقاً</summary>
        public async Task<(int overdueMarked, int renewalInvoices)> RunOnceAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditService>();

            var now = DateTime.Now;

            // ---- 1) ترقيم الفواتير المتأخرة ----
            var overdue = await db.Invoices
                .Where(i => !i.IsPaid && i.Status == "Pending" && i.DueDate < now)
                .ToListAsync();

            foreach (var invoice in overdue)
                invoice.Status = "Overdue";

            if (overdue.Count > 0)
                _logger.LogWarning("تم ترقيم {Count} فاتورة إلى Overdue", overdue.Count);

            // ---- 2) فواتير تجديد مسبقة ----
            var horizon = now.AddDays(Math.Max(1, _options.RenewalInvoiceDaysAhead));
            var expiring = await db.Subscriptions
                .Include(s => s.Plan)
                .Include(s => s.Client)
                .Where(s => s.IsActive
                    && s.EndDate > now
                    && s.EndDate <= horizon
                    && s.PlanId != 0)
                .ToListAsync();

            var pendingInvoiceSubIds = await db.Invoices
                .Where(i => !i.IsPaid && (i.Status == "Pending" || i.Status == "Overdue") && i.SubscriptionId != null)
                .Select(i => i.SubscriptionId.Value)
                .ToListAsync();

            var existing = pendingInvoiceSubIds.ToHashSet();
            int created = 0;
            var createdInvoices = new List<Invoice>();

            foreach (var sub in expiring)
            {
                if (existing.Contains(sub.Id)) continue;
                if (sub.Plan == null) continue;
                if (sub.Client == null || sub.Client.Status == "Cancelled") continue;

                var invoice = new Invoice
                {
                    InvoiceNumber = await InvoiceService.NextNumber(db, "INV-REN", sub.ClientId),
                    ClientId = sub.ClientId,
                    SubscriptionId = sub.Id,
                    SubTotal = sub.Plan.Price,
                    Tax = 0,
                    Discount = 0,
                    Total = sub.Plan.Price,
                    Date = now,
                    DueDate = sub.EndDate,
                    IsPaid = false,
                    Status = "Pending",
                    // CreatedByUserId تُترَكُ NULL عمداً: لا إصبعَ إنسانٍ خلفَ هذا السطرِ،
                    // ونسبتُهُ إلى المديرِ أو إلى صاحبِ المركزِ كذبٌ في السجلِّ المالي.
                    // الفاتورةُ بلا صاحبٍ تُعرَضُ لكلِّ مَن في مركزِها، فهي مستحقّةٌ عليه.
                    Notes = $"فاتورة تجديد آلية — خطة {sub.Plan.Name}، تنتهي {sub.EndDate:yyyy-MM-dd}"
                };

                db.Invoices.Add(invoice);
                createdInvoices.Add(invoice);
                existing.Add(sub.Id);
                created++;

                _logger.LogInformation("فاتورة تجديد آلية للعميل {Username} — خطة {Plan} بمبلغ {Total}",
                    sub.Client.Username, sub.Plan.Name, sub.Plan.Price);
            }

            await db.SaveChangesAsync();

            // القيدُ بعدَ الحفظِ لا قبلَه: قبلَه يبقى Id صفراً فتُنسَبُ كلُّ الفواتيرِ إلى
            // سجلٍّ واحدٍ لا يفتحُ شيئاً في الشاشة، وكان Write يحفظُ الجدولَ في منتصف الحلقة.
            foreach (var invoice in createdInvoices)
                await audit.Log("BillingAutomation", "Invoice", invoice.Id);

            // فاتورةُ التجديد الآلي تُشعِر صاحبَها كما تُشعِر اليدويةُ — بعد الحفظ
            // لأن الرابط يحمل رقم الفاتورة، والدالّةُ تحرس نفسها فلا تُسقط الدورة.
            var messages = scope.ServiceProvider.GetService<MessagingService>();
            if (messages != null)
                foreach (var invoice in createdInvoices)
                    await messages.EnqueueInvoiceAsync(invoice.Id, null);

            _logger.LogInformation("دورة الفوترة: {Overdue} متأخرة، {Created} فاتورة تجديد جديدة",
                overdue.Count, created);

            return (overdue.Count, created);
        }
    }
}
