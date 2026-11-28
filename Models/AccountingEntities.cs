using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ISPSystem.Models
{
    /// <summary>
    /// قيد يومية في دفتر القيد المزدوج — مُدمج من محرك ShamTechPOS 1.4.4.
    /// كل قيد يجب أن يتوازن: مجموع المدين = مجموع الدائن (± 0.01).
    /// القيود غير قابلة للتعديل أو الحذف بعد الترحيل (Immutable Ledger).
    /// </summary>
    public class JournalEntry
    {
        public int Id { get; set; }

        [MaxLength(40)]
        public string ReferenceNumber { get; set; } = $"JE-{DateTime.Now:yyyyMMddHHmmssfff}";

        public DateTime Date { get; set; } = DateTime.Now;

        [MaxLength(300)]
        public string Description { get; set; } = string.Empty;

        /// <summary>اسم مستخدم النظام الذي رحّل القيد</summary>
        [MaxLength(80)]
        public string CreatedBy { get; set; }

        public List<JournalEntryLine> Lines { get; set; } = new();
    }

    public class JournalEntryLine
    {
        public int Id { get; set; }

        public int JournalEntryId { get; set; }
        public JournalEntry JournalEntry { get; set; }

        public int AccountId { get; set; }
        public Account Account { get; set; }

        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }

    /// <summary>أصل ثابت قابل للإهلاك الدوري (قسط مستقيم شهري).</summary>
    public class FixedAsset
    {
        public int Id { get; set; }

        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        public decimal PurchaseCost { get; set; }
        public DateTime PurchaseDate { get; set; } = DateTime.Now;
        public decimal CurrentBookValue { get; set; }

        /// <summary>نسبة الإهلاك السنوية (مثلاً 20 تعني 20%)</summary>
        public decimal DepreciationRate { get; set; }

        public DateTime? LastDepreciationDate { get; set; }
    }

    /// <summary>مورد (ذمم دائنة) — حسابه في دليل الحسابات هو 2101.</summary>
    public class Supplier
    {
        public int Id { get; set; }

        [MaxLength(150)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(30)]
        public string Phone { get; set; }

        public decimal Balance { get; set; } = 0;
    }

    /// <summary>
    /// طبقة العملة الأجنبية: حركة بوحدات العملة داخل صندوق الدولار (1103).
    /// الدفاتر تُمسك بالليرة، وهذا الجدول يحفظ عدد الدولارات ومعدل الصرف لحظة الحركة.
    /// </summary>
    public class CashBoxEntry
    {
        public int Id { get; set; }

        /// <summary>الحساب المرتبط بالصندوق: 1101 نقدية، 1102 بنك، 1103 صندوق الدولار</summary>
        [MaxLength(10)]
        public string AccountCode { get; set; } = "1103";

        [MaxLength(5)]
        public string Currency { get; set; } = "USD";

        /// <summary>المبلغ بعملة الصندوق (دولار)</summary>
        public decimal ForeignAmount { get; set; }

        public decimal ExchangeRate { get; set; } = 1;
        public decimal SypAmount { get; set; }

        /// <summary>In / Out</summary>
        [MaxLength(5)]
        public string Direction { get; set; } = "In";

        /// <summary>Sale / SubscriptionRenewal / Collection / Transfer / Manual</summary>
        [MaxLength(30)]
        public string Source { get; set; } = "Manual";

        [MaxLength(80)]
        public string Reference { get; set; }

        [MaxLength(300)]
        public string Notes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// سجل أسعار الصرف: كل صف سعر عملة في لحظة، لا رقم وحيد يُستبدل. السعر القديم
    /// هو ما قيّمت به حركةٌ سابقة، فالحفظ بالتاريخ وحده يبقي الحركة مقروءة بما كانت
    /// عليه يوم وقعتها، وإعادة التقييم لا تعيد كتابة الماضي.
    /// </summary>
    public class ExchangeRate
    {
        public int Id { get; set; }

        [MaxLength(5)]
        public string Currency { get; set; } = "USD";

        /// <summary>كم تبلغ الليرة وحدةُ العملة الواحدة</summary>
        public decimal Rate { get; set; }

        public DateTime EffectiveDate { get; set; } = DateTime.Now;

        /// <summary>من أين جاء الرقم: يدوي / مصرف / صراف — للتثبت لاحقاً</summary>
        [MaxLength(30)]
        public string Source { get; set; } = "Manual";

        [MaxLength(300)]
        public string Notes { get; set; }

        [MaxLength(60)]
        public string CreatedBy { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
