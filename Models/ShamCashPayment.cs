using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// طلب سدادٍ بشام كاش من بوابة العميل: المشترك يدفع في تطبيقه ثم يرفع رقم
    /// العملية هنا، فلا تُمنح باقةٌ ولا تُصرف مادة قبل أن يرى الموظّف الإيصال.
    ///
    /// لماذا لا يُفعَّل مباشرة؟ لأن رقم شام كاش نصٌّ يكتبه صاحبه: لو كفى أن يكتب
    /// «تم الدفع» ليحصل على الخدمة لباع كلُّ مشتركٍ هواءً وشُطبت الفواتير. السطر
    /// إذن وعدٌ من العميل لا قبضٌ من المتجر، والحالة تقول أيَّهما صار.
    /// </summary>
    public class ShamCashPayment
    {
        public int Id { get; set; }

        public string Number { get; set; }

        public int ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>Subscription | ClientOrder — ما الذي يُسدد ثمنه.</summary>
        public string TargetType { get; set; } = "Subscription";

        /// <summary>معرّف الطلب حين يكون الهدف متجرًا؛ للاشتراك يُحفظ الاشتراك نفسه.</summary>
        public int? TargetId { get; set; }

        /// <summary>الاشتراك المستهدف لحظة الطلب. يبقى بعد تمديده أو حذفه، فهو ما وعد به الموظّف.</summary>
        public int? SubscriptionId { get; set; }
        public Subscription Subscription { get; set; }

        /// <summary>الباقة المطلوبة عند تجديدٍ بغير باقة الاشتراك الحالية؛ null = باقته.</summary>
        public int? PlanId { get; set; }
        public Plan Plan { get; set; }

        /// <summary>المبلغ كما يدفعه في التطبيق — بعملة السطر لا بالليرة.</summary>
        public decimal Amount { get; set; }

        public string Currency { get; set; } = "SYP";

        /// <summary>سعرُ يوم الوعد: يُحفظ ولا يُستعاد، فالسوق يتغيّر والوعد لا.</summary>
        public decimal ExchangeRate { get; set; } = 1;

        /// <summary>قيمته بالليرة — ما يقرؤه الدفتر حين يؤكَّد السداد.</summary>
        public decimal AmountBase { get; set; }

        /// <summary>ما يجب دفعه فعلياً (المستحق) لحظة الإنشاء، للرفض المسموع عند الفرق.</summary>
        public decimal DueAmount { get; set; }

        /// <summary>رقم عملية شام كاش كما ظهر في تطبيق العميل.</summary>
        public string TransactionRef { get; set; }

        /// <summary>Pending | Confirmed | Rejected | Cancelled</summary>
        public string Status { get; set; } = "Pending";

        public string ClientNotes { get; set; }
        public string StaffNotes { get; set; }

        /// <summary>الدفعات التي نتجت عن التأكيد: الفاتورة للمتجر، والدفعة للاشتراك.</summary>
        public int? SalesInvoiceId { get; set; }
        public SalesInvoice SalesInvoice { get; set; }
        public int? PaymentId { get; set; }
        public Payment Payment { get; set; }

        /// <summary>مَن أنشأ السطر: null حين أنشأه العميل من بوابته.</summary>
        public int? CreatedByUserId { get; set; }

        public int? HandledBy { get; set; }
        public User HandledUser { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? HandledAt { get; set; }
    }
}
