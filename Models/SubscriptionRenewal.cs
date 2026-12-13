using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// لقطةٌ واحدةٌ لتجديد اشتراك: ما كانت عليه البطاقة قبلَ اللمسِ، وما كتبتْهُ يدُ
    /// الموظفِ، وأين وقعَ المال. التجديدُ يمسّ تسعةَ أشياءَ في خمسةِ مواضع، فبلا هذه
    /// اللقطةِ لا يعرفُ أحدٌ بعدَ ساعةٍ أيَّ تاريخٍ كان قبلَ الثلاثين يوماً المضافةَ
    /// وأيَّ فاتورةٍ وُضِعَت في أيِّ صندوق — والتراجعُ يخمّنُ فيخرب.
    ///
    /// الأرقامُ هنا مراجعُ لا تنقّلاتٍ عمديّة: حذفُ الاشتراك أو الفاتورة لاحقاً يجبُ
    /// ألا يُمنع بشاهدٍ قديمٍ ولا أن يُبطِلَ الشاهدَ بصمت، فيبقى الصفُّ مقروءاً ويُرفضُ
    /// التراجعُ بحجةٍ مسموعةِ حين يغيبُ ما يشيرُ إليهِ.
    /// </summary>
    public class SubscriptionRenewal
    {
        public int Id { get; set; }

        public int SubscriptionId { get; set; }
        public int ClientId { get; set; }

        /// <summary>اسم المستخدم وقتَ القرار: العميلُ قد يُحذف لاحقاً والسجلُّ يبقى.</summary>
        public string Username { get; set; }

        // ===== قبلَ التجديدِ — خريطةُ الرجوعِ =====
        //NULL يعني أنَّ البطاقةَ كانت بلا قيمةٍ أصلاً، لا أنَّ اللقطةَ نُسِيَت.
        public DateTime? OldEndDate { get; set; }
        public int? OldPlanId { get; set; }
        public decimal OldPaidAmount { get; set; }
        public bool? OldIsActive { get; set; }
        public string OldStatus { get; set; }
        public DateTime? OldRenewedAt { get; set; }

        /// <summary>ثلاثيةُ الحصةِ: التجديدُ يمسحُها لتبدأَ الدورةُ من الصفرِ، فالتراجعُ يعيدها.</summary>
        public long? OldQuotaUsedBytes { get; set; }
        public DateTime? OldQuotaCutAt { get; set; }
        public DateTime? OldQuotaCheckedAt { get; set; }

        /// <summary>أيامُ التفعيلِ المجانيِّ المعلَّقةُ قبلَ التجديدِ: التراجعُ يعيدُها ديناً.</summary>
        public int OldTempDaysGranted { get; set; }

        public string OldClientStatus { get; set; }
        public string OldClientPaymentStatus { get; set; }

        // ===== بعدَ التجديدِ — البصمةُ التي تُقارَن قبلَ أيِّ تراجعٍ =====
        // إن تحرّكتِ البطاقةُ بعدَ هذهِ اللحظةِ (تجديدٌ آخرُ أو يدٌ في شاشةِ التواريخِ)
        // فصفٌّ لاحقٌ يملكُ الحالةَ، والرجوعُ إلى هنا يمحو عملَ غيرِهِ.
        public DateTime NewEndDate { get; set; }
        public int? NewPlanId { get; set; }
        public decimal NewPaidAmount { get; set; }
        public bool NewIsActive { get; set; }
        public string NewStatus { get; set; }

        /// <summary>اسم الباقةِ كما قُرِئَ وقتَ البيعِ: الباقاتُ تُعدَّلُ وتُحذفُ والسجلُّ يبقى.</summary>
        public string NewPlanName { get; set; }

        // ===== المالُ الذي دخلَ بسببِ هذا التجديدِ وحدَه =====
        // معرّفاتٌ لا مبالغَ وحدها: عكسُ التجديدِ يجبُ أن يمسَّ فاتورةَ هذهِ اللحظةِ
        // ودفعَتَها وحركتَها، لا كلَّ ما وُسمَ «Renewal» باسمِ الاشتراك.
        public int? InvoiceId { get; set; }
        public int? PaymentId { get; set; }
        public int? CashTransactionId { get; set; }
        public int? CashBoxId { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; }

        /// <summary>اسمُ الموظفِ منفّذِ التجديدِ (نصٌّ لا مفتاحٌ أجنبي: السجلُّ يبقى بعدَ حذفِهِ).</summary>
        public string PerformedBy { get; set; }

        /// <summary>Applied | Undone</summary>
        public string Status { get; set; } = "Applied";

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UndoneAt { get; set; }
        public string UndoneBy { get; set; }

        /// <summary>ما لم يتمّ عندَ التراجعِ: فصلٌ على الشبكةِ تعذّرَ أو قيدٌ لم يُعكس.</summary>
        public string UndoNotes { get; set; }
    }
}
