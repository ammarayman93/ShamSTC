using System;

namespace ISPSystem.Models
{
    /// <summary>
    /// حركة على صندوق (وارد / صادر)
    /// </summary>
    public class CashBoxTransaction
    {
        public int Id { get; set; }

        public int CashBoxId { get; set; }
        public CashBox CashBox { get; set; }

        /// <summary>In = وارد | Out = صادر</summary>
        public string Direction { get; set; }

        /// <summary>المبلغ بعملة الصندوق.</summary>
        public decimal Amount { get; set; }

        /// <summary>عملة الصندوق الذي تغيّر رصيده.</summary>
        public string Currency { get; set; } = "SYP";

        /// <summary>عملة المستند الأصلي؛ null للحركات القديمة قبل توحيد التسوية.</summary>
        public string SourceCurrency { get; set; }

        public decimal? SourceAmount { get; set; }

        /// <summary>سعر الليرة لوحدة عملة المستند وقت الحركة.</summary>
        public decimal ExchangeRate { get; set; } = 1;

        /// <summary>سعر الليرة لوحدة عملة الصندوق وقت الحركة.</summary>
        public decimal SettlementRate { get; set; } = 1;

        /// <summary>قيمة الحركة بالليرة في دفتر الأستاذ.</summary>
        public decimal BaseAmount { get; set; }

        /// <summary>الحركة الأصلية التي عكسها هذا السطر.</summary>
        public int? ReversesTransactionId { get; set; }

        /// <summary>رصيد الصندوق بعد الحركة</summary>
        public decimal BalanceAfter { get; set; }

        public int? AccountId { get; set; }
        public Account Account { get; set; }

        /// <summary>PurchaseInvoice, SalesInvoice, Expense, Payment, Manual...</summary>
        public string ReferenceType { get; set; }

        public int? ReferenceId { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;

        public string Notes { get; set; }

        public int? CreatedBy { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
