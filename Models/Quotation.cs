using System;
using System.Collections.Generic;

namespace ISPSystem.Models
{
    /// <summary>
    /// عرض سعر يصدره الموظف: أسطر بمواد وأسعار ثابتة لحظة الإصدار، وصلاحيّة بمدة.
    /// منفصل عن فاتورة البيع لأنه لا يمسّ المخزون ولا الدفاتر، ولأن العميل قد يأخذ
    /// ثلاثة عروض قبل أن يوافق على واحد.
    ///
    /// السعر يُخزَّن لا يُحسب من قائمة الأسعار وقت التحويل: لو حُسب لاحقاً لكان العميل
    /// وافق على رقم ودُفع على رقم آخر.
    /// </summary>
    public class Quotation
    {
        public int Id { get; set; }
        public string Number { get; set; }

        /// <summary>nullable: عرض لزبون نقدي لا سجلّ له بعد.</summary>
        public int? ClientId { get; set; }
        public Client Client { get; set; }

        /// <summary>نسخة اللحظة: تبقى بعد تعديل اسم العميل أو حذفه.</summary>
        public string ClientName { get; set; }

        public DateTime Date { get; set; } = DateTime.Now;
        public DateTime? ValidUntil { get; set; }

        public decimal SubTotal { get; set; }
        public decimal Tax { get; set; }
        public decimal Discount { get; set; }
        public decimal Total { get; set; }

        /// <summary>null = عرض تاريخي بالليرة؛ العرض الجديد ينسخ أسعار المواد بالدولار.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(8)]
        public string Currency { get; set; }

        /// <summary>Draft | Sent | Accepted | Rejected | Converted</summary>
        public string Status { get; set; } = "Draft";

        /// <summary>
        /// فاتورة البيع الناتجة. حذفها محاسبة لاحقة فلا يمحو العرض (SetNull)؛
        /// الشاشة تعرض «الفاتورة حُذفت» حين يكون مُحوَّلاً وبلا رقم.
        /// </summary>
        public int? SalesInvoiceId { get; set; }
        public SalesInvoice SalesInvoice { get; set; }

        /// <summary>مصدر العرض إن وُلد من طلب شراء في بوابة العميل.</summary>
        public int? SourceOrderId { get; set; }

        /// <summary>
        /// المركز الذي صدر منه العرض، يُوسَم لحظة الإنشاء (عميلُه أو مركزُه) كما في
        /// فاتورة البيع: عرضٌ لزبون نقدي بلا سجلّ لو بقي بلا فرع لأخفته تصفيةُ صاحبه.
        /// </summary>
        public int? BranchId { get; set; }
        public Branch Branch { get; set; }

        public string Notes { get; set; }
        public int? CreatedBy { get; set; }
        public User CreatedUser { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? HandledAt { get; set; }

        public ICollection<QuotationItem> Items { get; set; }
    }

    public class QuotationItem
    {
        public int Id { get; set; }
        public int QuotationId { get; set; }
        public Quotation Quotation { get; set; }

        /// <summary>nullable + SetNull: حذف المادة من «بطاقة المادة» لا يمسح عرض سعر سابق.</summary>
        public int? ProductId { get; set; }
        public Product Product { get; set; }

        public string ProductName { get; set; }
        public string ProductCode { get; set; }

        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
    }
}
