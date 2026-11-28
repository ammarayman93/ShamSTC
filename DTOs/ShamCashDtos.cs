using System;
using System.Collections.Generic;

namespace ISPSystem.DTOs
{
    /// <summary>
    /// ما يُعرض على العميل قبل أن يفتح تطبيقه: المستحقُّ بالليرة، وما يعادله بعملة
    /// المحفظة المختارة بسعر اليوم. لا يُطلب من أحدٍ أن يدفع بالدولار بلا سعرٍ
    /// مسجَّل، فتحولُ الليرة إلى دولار تخمينٌ والمخمَّنُ مال.
    /// </summary>
    public class ShamCashQuoteDto
    {
        public string TargetType { get; set; }
        public int? TargetId { get; set; }
        public string TargetLabel { get; set; }

        /// <summary>المستحق على هذا الهدف بالليرة — وهو المرجع الذي يُقاس عليه كل مبلغ.</summary>
        public decimal DueBase { get; set; }

        public string Currency { get; set; }
        public decimal ExchangeRate { get; set; }

        /// <summary>ما يُدفع في التطبيق بعملة المحفظة. صفرٌ حين لا سعر.</summary>
        public decimal DueForeign { get; set; }

        public bool RateAvailable { get; set; }

        /// <summary>تحذير يُعرض كما هو حين لا يمكن الدفع بهذه العملة الآن.</summary>
        public string Note { get; set; }
    }

    /// <summary>
    /// إقرار العميل بأنه دفع. المبلغُ والعملة ورقمُ العملية ما يراه في تطبيقه،
    /// والمستحقُّ لا يُؤخذ منه: تُحسبه الخدمة من الباقة أو الطلب وترفض ما خالفه.
    /// </summary>
    public class CreateShamCashPaymentDto
    {
        /// <summary>Subscription | ClientOrder</summary>
        public string TargetType { get; set; } = "Subscription";

        /// <summary>معرّف طلب المتجر حين يكون الهدف شراءَ مادة.</summary>
        public int? TargetId { get; set; }

        /// <summary>الباقة المطلوب تجديدها؛ null = باقة اشتراكه الحالي.</summary>
        public int? PlanId { get; set; }

        public string Currency { get; set; } = "SYP";

        /// <summary>المبلغ كما دفعه في التطبيق — بعملة Currency لا بالليرة.</summary>
        public decimal Amount { get; set; }

        public string TransactionRef { get; set; }

        public string Notes { get; set; }
    }

    public class ShamCashPaymentListDto
    {
        public int Id { get; set; }
        public string Number { get; set; }
        public int ClientId { get; set; }
        public string ClientName { get; set; }
        public string TargetType { get; set; }

        /// <summary>معرّف الهدف: طلب المتجر حين يكون الهدف شراءً، ووهمٌ في التجديد.</summary>
        public int? TargetId { get; set; }

        public string TargetLabel { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; }
        public string CurrencyLabel { get; set; }
        public decimal ExchangeRate { get; set; }

        /// <summary>قيمة الوعد بالليرة — ما يقرؤه الدفتر حين يؤكَّد.</summary>
        public decimal AmountBase { get; set; }

        public decimal DueAmount { get; set; }

        /// <summary>فرقُ الليرة بين ما وُعد به وما استُحقّ لحظة الطلب — صفرٌ في الطلب الصحيح.</summary>
        public decimal Difference { get; set; }

        public string Status { get; set; }
        public string TransactionRef { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? HandledAt { get; set; }
        public string HandledByName { get; set; }
        public string InvoiceNumber { get; set; }
        public int? SalesInvoiceId { get; set; }
        public int? PaymentId { get; set; }
    }

    public class ShamCashPaymentDetailDto : ShamCashPaymentListDto
    {
        public string ClientPhone { get; set; }
        public string ClientNotes { get; set; }
        public string StaffNotes { get; set; }
        public int? SubscriptionId { get; set; }
        public string PlanName { get; set; }

        /// <summary>true = الأثر المالي حُذف بعد التأكيد: السطر يبقى شاهداً بلا وثيقة.</summary>
        public bool LinkedDocumentDeleted { get; set; }
    }

    /// <summary>
    /// قرار الموظّف. الملاحظات إلزامية عند الرفض من النقطة نفسها، أمّا الصندوق فله
    /// قرارٌ واحد: يُترك فارغاً فتختار الخدمة محفظةَ العملة نفسها.
    /// </summary>
    public class HandleShamCashPaymentDto
    {
        public string Notes { get; set; }
        public int? CashBoxId { get; set; }
    }

    /// <summary>إلغاء العميل لوعده ما دام معلّقاً — بعد التحويل لا يُلغى وعدٌ صار مالاً.</summary>
    public class CancelShamCashPaymentDto
    {
        public string Reason { get; set; }
    }
}
