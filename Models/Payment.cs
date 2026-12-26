using System;

namespace ISPSystem.Models
{
    public class Payment
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public int? SubscriptionId { get; set; }
        public int? InvoiceId { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string PaymentMethod { get; set; } = "Cash";
        public string ReferenceNumber { get; set; }
        public string Notes { get; set; }
        public string Status { get; set; } = "Completed";

        /// <summary>صندوق التحصيل — افتراضي صندوق التفعيلات ACT</summary>
        public int? CashBoxId { get; set; }
        public CashBox CashBox { get; set; }

        // يدُ التي قبَضَت لا يدُ من أصدرَ الفاتورةَ: الدفعةُ قد تدخلُ الصندوقَ بموظفٍ
        // غيرِ البائعِ، فاشتقاقُها من Invoice.CreatedByUserId ينسبُ مالاً ليدٍ لم تلمسْهُ.
        // nullable كسابقِها في Invoices: السطرُ الموروثُ بلا يدٍ معروفَةٍ يبقى ظاهراً
        // لصاحبِ المركزِ، والعمودُ بلا مفتاحٍ أجنبيٍّ لأنَّ الموظفَ قد يُحذفُ والسجلُّ يبقى.
        public int? CreatedByUserId { get; set; }

        /// <summary>
        /// لقطةُ التسوية: الباقةُ ليرِيّةُ الثمن دائماً، لكن يدَ الدافع قد تحمل دولاراً.
        /// Amount يبقى ليرتَه — بها تُقرأ الديون والإيرادات — وما هنا هو ما دخل الصندوق
        /// فعلاً وعددُ عمله وسعرُ يومها. بلا هذه اللقطة يُعكَس السندُ عند الحذف بسعر
        /// السوق الغد فيترك في الصندوق فجوةً لا يشرحها سطرٌ في الدفتر.
        /// </summary>
        public string SettlementCurrency { get; set; }
        public decimal? SettlementRate { get; set; }
        public decimal? SettlementAmount { get; set; }

        public Client Client { get; set; }
        public Subscription Subscription { get; set; }
        public Invoice Invoice { get; set; }
    }
}
